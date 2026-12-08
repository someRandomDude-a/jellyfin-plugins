using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Discord;
using Discord.Net;
using Discord.Net.Rest;
using Discord.Rest;
using Jellyfin.Plugin.DiscordBridge;
using Xunit;

namespace DiscordBridge.Tests;

public sealed class OutboundMessageTests
{
    public class MessageChannelProbe : DispatchProxy
    {
        public MethodInfo? Called { get; private set; }
        public object?[]? Arguments { get; private set; }
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method?.Name is not ("SendMessageAsync" or "SendFileAsync"))throw new InvalidOperationException("Unexpected channel call");
            if (args?.FirstOrDefault() is Stream stream)
            {
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                Attachment = copy.ToArray();
            }
            Called=method;Arguments=args;return Task.FromResult<IUserMessage>(null!);
        }
        public object? Argument(string name)=>Arguments![Array.FindIndex(Called!.GetParameters(),parameter=>parameter.Name==name)];
        public byte[]? Attachment { get; private set; }
    }
    [Theory]
    [InlineData(false, "@everyone <@123456789> synthetic notice")]
    [InlineData(false, null)]
    [InlineData(true, null)]
    public async Task ActualChannelSendDisablesMentionsAndPreservesReviewedPayloadAndCancellation(bool attach, string? text)
    {
        var channel=DispatchProxy.Create<IMessageChannel,MessageChannelProbe>();var probe=(MessageChannelProbe)(object)channel;
        using var cancellation=new CancellationTokenSource();
        var card=new EmbedBuilder().WithTitle("Approved media").Build();
        var artwork = attach ? new byte[] { 255, 216, 255, 217 } : null;
        await BridgeRuntime.SendToChannelAsync(channel,text,card,cancellation.Token, artwork);
        Assert.Equal(text,probe.Argument("text"));Assert.Same(card,probe.Argument("embed"));
        Assert.Equal(attach ? "SendFileAsync" : "SendMessageAsync", probe.Called!.Name);
        Assert.Equal(artwork, probe.Attachment);
        if (attach) Assert.Equal("artwork.jpg", probe.Argument("filename"));
        var options=Assert.IsType<RequestOptions>(probe.Argument("options"));
        Assert.Equal(cancellation.Token,options.CancelToken);
        Assert.Equal(RetryMode.AlwaysFail,options.RetryMode);
        var mentions=Assert.IsType<AllowedMentions>(probe.Argument("allowedMentions"));
        Assert.Equal(JsonSerializer.Serialize(AllowedMentions.None),JsonSerializer.Serialize(mentions));
    }

    public class DiscordRestProbe : DispatchProxy
    {
        public int MessagePosts { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name is "SetHeader" or "SetCancelToken" or "Dispose") return null;
            if (method?.Name != "SendAsync" || args is not [string verb, string endpoint, ..])
                throw new InvalidOperationException("Unexpected Discord REST call.");
            if (verb == "GET" && endpoint.EndsWith("users/@me", StringComparison.Ordinal))
                return Reply(HttpStatusCode.OK, """{"id":"123456789","username":"fixture","discriminator":"0000","bot":true}""");
            if (verb == "GET" && endpoint.EndsWith("channels/987654321", StringComparison.Ordinal))
                return Reply(HttpStatusCode.OK, """{"id":"987654321","type":0,"name":"fixture","guild_id":"123456789","position":0,"permission_overwrites":[]}""");
            if (verb == "POST" && endpoint.EndsWith("channels/987654321/messages", StringComparison.Ordinal))
                return Reply(++MessagePosts == 1 ? HttpStatusCode.BadGateway : HttpStatusCode.Forbidden, "{}");
            throw new InvalidOperationException("Unexpected Discord REST resource.");
        }

        private static Task<RestResponse> Reply(HttpStatusCode status, string json) =>
            Task.FromResult(new RestResponse(status, [], new MemoryStream(Encoding.UTF8.GetBytes(json))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiscordNetDoesNotReplayMessageAfterAmbiguousBadGateway(bool attach)
    {
        var transport = DispatchProxy.Create<IRestClient, DiscordRestProbe>();
        var probe = (DiscordRestProbe)(object)transport;
        using var client = new DiscordRestClient(new DiscordRestConfig { RestClientProvider = _ => transport });
        await client.LoginAsync(TokenType.Bearer, "synthetic", validateToken: false);
        var channel = Assert.IsAssignableFrom<IMessageChannel>(await client.GetChannelAsync(987654321));

        var artwork = attach ? new byte[] { 255, 216, 255, 217 } : null;
        var failure = await Assert.ThrowsAsync<HttpException>(() => BridgeRuntime.SendToChannelAsync(channel, "Synthetic notice", null, default, artwork));

        Assert.Equal(HttpStatusCode.BadGateway, failure.HttpCode);
        Assert.Equal(1, probe.MessagePosts);
    }
}
