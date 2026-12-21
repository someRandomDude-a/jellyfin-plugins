using System.Net;
using System.Net.Mail;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using AccountHub.Core;
using AccountHub.Notifications;

namespace AccountHub;

// Mandatory TLS, advertised AUTH mechanisms and one ASCII envelope.
public interface ISecuritySmtp
{
    Task SubmitAsync(SecurityMailRecord config, string? recipient, string subject, string body, CancellationToken ct);
}

public sealed class SecuritySmtp : ISecuritySmtp
{
    private readonly SemaphoreSlim slots = new(4);

    public static bool Address(string? text) =>
        text is { Length: > 3 and <= 254 } && text.All(c => c is > ' ' and < (char)127)
        && !text.Any("<>,;:\"\\[]()".Contains) && MailAddress.TryCreate(text, out var parsed)
        && parsed.Address == text && parsed.User.Length <= 64 && !parsed.User.StartsWith('.')
        && !parsed.User.EndsWith('.') && !text.Contains("..") && parsed.Host.Contains('.')
        && Uri.CheckHostName(parsed.Host) == UriHostNameType.Dns;

    public async Task SubmitAsync(SecurityMailRecord config, string? recipient, string subject, string body, CancellationToken ct)
    {
        if (config.Port is not (465 or 587) || !Address(config.Sender) || recipient != null && !Address(recipient) ||
            config.Host.Length > 253 || !config.Host.Contains('.') || Uri.CheckHostName(config.Host) != UriHostNameType.Dns ||
            config.Login.Length is < 1 or > 254 || config.Password.Length is < 1 or > 512 ||
            config.Login.Any(char.IsControl) || config.Password.Any(char.IsControl)) throw new ArgumentException();
        if (!slots.Wait(0, ct)) throw new IOException();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var token = timeout.Token;
            var addresses = await Dns.GetHostAddressesAsync(config.Host, token);
            if (addresses.Length == 0 || addresses.Any(ip => !WebhookSender.AllowedAddress(ip, false))) throw new IOException();
            using var socket = new TcpClient(addresses[0].AddressFamily);
            await socket.ConnectAsync(addresses[0], config.Port, token);
            if (config.Port == 587) await RequireStartTls(socket.GetStream(), token);
            using var stream = new SslStream(socket.GetStream());
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = config.Host }, token);
            await SubmitAuthenticatedStream(stream, config, recipient, subject, body, token);
        }
        finally { slots.Release(); }
    }

    internal static async Task RequireStartTls(Stream stream, CancellationToken token)
    {
        var dialogue = new Dialogue(stream, token);
        await dialogue.Exchange(null, 220);
        var hello = await dialogue.Exchange("EHLO manager.invalid", 250);
        if (!hello.Split("\r\n").Contains("STARTTLS", StringComparer.OrdinalIgnoreCase)) throw new IOException();
        await dialogue.Exchange("STARTTLS", 220);
    }

    private sealed class Dialogue(Stream stream, CancellationToken token)
    {
            private readonly byte[] buffer = new byte[1024];
            private int index, length;
            internal async Task<string> Exchange(string? command, int expected)
            {
                if (command != null) await stream.WriteAsync(Encoding.ASCII.GetBytes(command + "\r\n"), token);
                var reply = new StringBuilder();
                for (var count = 0; count < 32; count++)
                {
                    var line = new StringBuilder();
                    while (line.Length < 512)
                    {
                        if (index == length)
                        {
                            index = 0;
                            length = await stream.ReadAsync(buffer, token);
                            if (length == 0) throw new IOException();
                        }
                        var c = (char)buffer[index++];
                        line.Append(c);
                        if (c == '\n') break;
                    }
                    var text = line.ToString();
                    if (!text.EndsWith("\r\n", StringComparison.Ordinal) || !text.StartsWith(expected.ToString(), StringComparison.Ordinal) || text.Length < 6)
                        throw new IOException();
                    reply.Append(text[4..]);
                    if (text[3] == ' ') return reply.ToString();
                    if (text[3] != '-') throw new IOException();
                }
                throw new IOException();
            }
    }

    internal static async Task SubmitAuthenticatedStream(Stream stream, SecurityMailRecord config,
        string? recipient, string subject, string body, CancellationToken token)
    {
            var dialogue = new Dialogue(stream, token);
            Task<string> Exchange(string? command, int expected) => dialogue.Exchange(command, expected);
            if (config.Port == 465) await Exchange(null, 220);
            var hello = await Exchange("EHLO manager.invalid", 250);
            var mechanisms = hello.Split("\r\n").Skip(1)
                .Where(line => line.StartsWith("AUTH ", StringComparison.OrdinalIgnoreCase))
                .SelectMany(line => line[5..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
            if (mechanisms.Contains("PLAIN"))
            {
                var response = Encode("\0" + config.Login + "\0" + config.Password);
                if (response.Length + "AUTH PLAIN \r\n".Length <= 512)
                    await Exchange("AUTH PLAIN " + response, 235);
                else
                {
                    if (await Exchange("AUTH PLAIN", 334) != "\r\n") throw new IOException();
                    await Exchange(response, 235);
                }
            }
            else if (mechanisms.Contains("LOGIN"))
            {
                await Exchange("AUTH LOGIN", 334);
                await Exchange(Encode(config.Login), 334);
                await Exchange(Encode(config.Password), 235);
            }
            else throw new IOException();
            await Exchange("MAIL FROM:<" + config.Sender + ">", 250);
            if (recipient == null) return;
            await Exchange("RCPT TO:<" + recipient + ">", 250);
            await Exchange("DATA", 354);
            var content = Convert.ToBase64String(Encoding.UTF8.GetBytes(body), Base64FormattingOptions.InsertLineBreaks);
            await Exchange($"From: {config.Sender}\r\nTo: {recipient}\r\nDate: {DateTimeOffset.UtcNow:R}\r\nSubject: {subject}\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n{content}\r\n.", 250);
    }
}
