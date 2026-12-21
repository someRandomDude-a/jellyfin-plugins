using System.Text.Json;
using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using DiscordBridge.Api;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DiscordBridge;

public sealed class BridgeRuntime(IServiceProvider services, ILogger<BridgeRuntime> logger) : BackgroundService
{
    public string InstanceCode { get; }=Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3));
    public string Failure(string code,string message,string? errorId=null)=>AccountHub.Api.UserErrors.Message(code)+"\nError ID: "+(Guid.TryParseExact(errorId,"D",out _)?errorId:Jellyfin.PluginSupport.SuiteDiagnostics.Record(services,"discord-bridge",code,"Discord command"));
    private sealed record GatewaySession(DiscordSocketClient Socket, long Revision, Task SettingsChanged)
    {
        public bool Connected => !SettingsChanged.IsCompleted && Socket.ConnectionState == ConnectionState.Connected;
    }

    private volatile GatewaySession? gateway;
    private volatile string state = "starting";
    private DateTimeOffset nextAlert;
    internal async Task ReportAlertAsync(string type, long revision, CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow < nextAlert) return;
        nextAlert = DateTimeOffset.UtcNow.AddMinutes(5);
        try {
            var notice=type switch {
                "transport.token_missing" => ("Discord bot token required","Discord Bridge is enabled but has no saved bot token. Add the bot token in Discord settings, then test the connection."),
                "transport.commands_failed" => ("Discord commands unavailable","The bot connected, but slash-command registration failed. Review the configured guild and bot application permissions in Discord settings."),
                _ => ("Discord connection unavailable","Discord Bridge could not complete its work. Review the connection status and saved bot settings, then test the connection. Uncertain message deliveries are not automatically resent.")
            };
            await services.GetRequiredService<AccountHub.Api.NotificationsClient>().AlertAdministratorsAsync("discord-bridge", type, notice.Item1,
                notice.Item2, link: "#/configurationpage?name=DiscordBridge",
                actions: [new("Open Discord settings", "#/configurationpage?name=DiscordBridge")],
                dedupeKey: $"discord-alert:{type}:{revision}:{DateTimeOffset.UtcNow:yyyy-MM-dd}", ct: ct);
        } catch { /* Optional reporting must not disrupt transport recovery. */ }
    }
    public string? ApplicationId => gateway is { Connected: true } session ? session.Socket.CurrentUser?.Id.ToString() : null;
    public string? BotUsername => gateway is { Connected: true } session ? session.Socket.CurrentUser?.Username : null;
    public async Task TestConnectionAsync(CancellationToken ct)
    {
        var session = gateway;
        if (session is not { Connected: true } || !Store.Read().Settings.Enabled)
            throw new InvalidOperationException("Discord unavailable");
        // Authenticated read only: never create DMs, send messages or register commands.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        await session.Socket.Rest.GetCurrentBotInfoAsync(SingleAttempt(deadline.Token)).WaitAsync(deadline.Token);
        if (!ReferenceEquals(gateway, session) || !session.Connected)
            throw new InvalidOperationException("Discord connection changed");
    }
    public InteractionHealth Interactions { get; } = new();
    public bool Connected => gateway is { Connected: true };
    public string State => gateway is { Connected: false } && state is ("connected" or "command_registration_failed")
        ? "connecting" : state;
    private BridgeStore Store => services.GetRequiredService<BridgeStore>();
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        long? lastRevision = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            long revision = 0;
            Task? settingsChange = null;
            try
            {
                var (snapshot, changed) = Store.ReadForRuntime();
                settingsChange = changed;
                revision = snapshot.Revision;
                if (lastRevision != revision) { failures = 0; lastRevision = revision; }
                if (!snapshot.Settings.Enabled) { state = "disabled"; await changed.WaitAsync(stoppingToken); continue; }
                if (string.IsNullOrEmpty(snapshot.Token)) {
                    state = "token_required"; await ReportAlertAsync("transport.token_missing", snapshot.Revision, stoppingToken);
                    try { await changed.WaitAsync(TimeSpan.FromMinutes(5), stoppingToken); }
                    catch (TimeoutException) { /* Retry optional alert delivery without polling settings. */ }
                    continue;
                }
                using var socket = new DiscordSocketClient(new DiscordSocketConfig { GatewayIntents = GatewayIntents.Guilds, AlwaysDownloadUsers = false, MessageCacheSize = 0 });
                using var interactions = new InteractionService(socket.Rest);
                var session = new GatewaySession(socket, revision, changed);
                state = "connecting";
                gateway = session;
                await interactions.AddModulesAsync(typeof(SlashCommands).Assembly, services);
                socket.Ready += async () =>
                {
                    if (changed.IsCompleted || stoppingToken.IsCancellationRequested || !ReferenceEquals(gateway, session)) return;
                    try
                    {
                        var commands = interactions.SlashCommands
                            .Where(command => BridgePermissions.Advertise(snapshot.Settings, command.Name))
                            .Cast<ICommandInfo>().ToArray();
                        await interactions.AddCommandsToGuildAsync(ulong.Parse(snapshot.Settings.GuildId), deleteMissing: true, commands);
                        if (!changed.IsCompleted && ReferenceEquals(gateway, session)) state = "connected";
                    }
                    catch
                    {
                        if (changed.IsCompleted || stoppingToken.IsCancellationRequested || !ReferenceEquals(gateway, session)) return;
                        state = "command_registration_failed";
                        await ReportAlertAsync("transport.commands_failed", snapshot.Revision, stoppingToken);
                    }
                };
                socket.InteractionCreated += async interaction =>
                {
                    if (changed.IsCompleted || stoppingToken.IsCancellationRequested || !ReferenceEquals(gateway, session)) return;
                    try
                    {
                        await new InteractionGate(Store).HandleAsync(interaction.Id.ToString(),interaction.GuildId?.ToString(),async()=>{
                            if (changed.IsCompleted || stoppingToken.IsCancellationRequested || !ReferenceEquals(gateway, session)) return;
                            var result = await interactions.ExecuteCommandAsync(new SocketInteractionContext(socket, interaction), services);
                            if(!result.IsSuccess){logger.LogWarning("Discord command dispatch was rejected ({Failure}); no interaction payload is logged.",result.Error);
                                if(!interaction.HasResponded)await interaction.RespondAsync(Failure("command_unavailable","Unable to complete this command."),ephemeral:true,allowedMentions:AllowedMentions.None,options:SingleAttempt(stoppingToken));}
                        },denial=>interaction.RespondAsync(Failure(denial.Code,denial.Message),ephemeral:true,allowedMentions:AllowedMentions.None,options:SingleAttempt(stoppingToken)));
                    }
                    catch { if (!interaction.HasResponded) { try { await interaction.RespondAsync(Failure("gateway_unavailable","Discord is unavailable. Contact an administrator."), ephemeral: true, allowedMentions: AllowedMentions.None, options: SingleAttempt(stoppingToken)); } catch { } } }
                };
                await socket.LoginAsync(TokenType.Bot, snapshot.Token).WaitAsync(TimeSpan.FromSeconds(30), stoppingToken);
                await socket.StartAsync().WaitAsync(TimeSpan.FromSeconds(30), stoppingToken);
                failures = 0;
                try { await changed.WaitAsync(stoppingToken); }
                finally { await socket.StopAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
                continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch { state = "unavailable"; if (failures == 0 || failures >= 6) logger.LogWarning("Discord Bridge work deferred. Check configuration and key health."); await ReportAlertAsync("transport.unavailable", revision, stoppingToken); }
            finally { gateway = null; }
            // The SDK handles gateway liveness after startup. Pace failed starts;
            // a settings commit should take effect without waiting for the backoff.
            var seconds = Math.Min(300, 5 * (1 << Math.Min(failures++, 6)) * (1 + Random.Shared.NextDouble() / 4));
            failures = Math.Min(failures, 6);
            var delay = TimeSpan.FromSeconds(seconds);
            try
            {
                if (settingsChange is null) await Task.Delay(delay, stoppingToken);
                else await settingsChange.WaitAsync(delay, stoppingToken);
            }
            catch (TimeoutException) { }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
        state = "stopped";
    }

    public async Task<JsonElement> IdentityAsync(string operation, ulong discordId, CancellationToken ct,string? discordUsername=null, object? options=null)
    {
        if (operation != "identity")
        {
            var initial = Store.Read().Settings;
            if (!initial.EnableSelfServiceCommands) throw new AccountCommandException("Account commands are disabled. Ask your administrator to enable account self-service in Discord settings.","account_commands_disabled");
            Guid? user = null;
            if (operation is not ("link.prepare" or "signup.verify")) user = (await InvokeIdentityAsync("identity", discordId, ct)).GetProperty("userId").GetGuid();
            try {
                var config = user.HasValue ? Store.Read().Settings : initial;
                if (!config.EnableSelfServiceCommands) throw new UnauthorizedAccessException();
                // Unlinked Discord users have no native ID yet. A challenge is not
                // a grant: confirmation must check the actual signed-in account.
                if (operation == "link.prepare") {
                    if (!BridgePermissions.Allowed(config, "link") && !config.Permissions.Users.Keys.Any(id => BridgePermissions.Allowed(config, "link", id))) throw new UnauthorizedAccessException();
                } else BridgePermissions.Require(config, operation, user);
            }
            catch (UnauthorizedAccessException) { throw new AccountCommandException("This command is disabled for your account. Ask the Jellyfin administrator to review Discord permissions.", "permission_denied"); }
        }
        return await InvokeIdentityAsync(operation, discordId, ct, discordUsername, options);
    }
    private async Task<JsonElement> InvokeIdentityAsync(string operation, ulong discordId, CancellationToken ct, string? discordUsername = null, object? options = null)
    {
        var handler = services.GetKeyedService<Func<string, CancellationToken, Task<string>>>(DiscordBridgeClient.IdentityKey)
            ?? throw new AccountCommandException("Account commands need Account Hub. Ask your administrator to install/enable it and restart Jellyfin, then use /link.","account_provider_missing");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var reply = await handler(JsonSerializer.Serialize(new { apiVersion = "1", operation, discordId = discordId.ToString(),discordUsername=DiscordIdentityLabel.Username(discordUsername),options }), deadline.Token).WaitAsync(deadline.Token);
        if (reply.Length > 65536) throw new InvalidDataException();
        using var doc = JsonDocument.Parse(reply);
        if (doc.RootElement.GetProperty("apiVersion").GetString() != "1") throw new InvalidOperationException("Unsupported account response.");
        if (!doc.RootElement.GetProperty("ok").GetBoolean()) {
            var error=doc.RootElement.TryGetProperty("error",out var failure)&&failure.ValueKind==JsonValueKind.Object?failure:default;
            throw AccountCommandException.FromCode(error.ValueKind==JsonValueKind.Object&&error.TryGetProperty("code",out var code)?code.GetString():null,error.ValueKind==JsonValueKind.Object&&error.TryGetProperty("errorId",out var id)?id.GetString():null);
        }
        return doc.RootElement.GetProperty("data").Clone();
    }

    internal async Task SendAsync(string destination, bool directMessage, string? text, long revision,
        CancellationToken ct, Embed? mediaCard = null, Func<bool>? disclosureAllowed = null, DateTimeOffset? expiresAt = null,
        byte[]? artwork = null, Func<bool>? beginSend = null, MessageComponent? buttons = null, ulong? mention = null)
    {
        if (!BridgeStore.Snowflake(destination) || text is { Length: > 2000 } ||
            (string.IsNullOrEmpty(text) && mediaCard is null)) throw new ArgumentException("Invalid delivery.");
        if (mention.HasValue && (!directMessage || mention.Value.ToString() != destination || buttons is null))
            throw new UnauthorizedAccessException("Invitation recipient mismatch.");
        var (current, changed) = Store.ReadForRuntime();
        var session = gateway;
        if (!current.Settings.Enabled || current.Revision != revision ||
            session is not { Connected: true } || session.Revision != revision)
            throw new InvalidOperationException("Discord unavailable.");
        var socket = session.Socket;
        var id = ulong.Parse(destination);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var options = SingleAttempt(deadline.Token);
        IMessageChannel target;
        if (directMessage)
        {
            var recipient = await socket.Rest.GetUserAsync(id, options).WaitAsync(deadline.Token);
            if (recipient?.Id != id) throw new UnauthorizedAccessException("Wrong DM recipient.");
            VerifySession();
            var dm = await recipient.CreateDMChannelAsync(options).WaitAsync(deadline.Token);
            if (dm?.Recipient.Id != id) throw new UnauthorizedAccessException("Wrong DM recipient.");
            target = dm;
        }
        else
        {
            if (!current.Settings.AllowedChannelIds.Contains(destination)) throw new UnauthorizedAccessException("Channel not approved.");
            var channel = await socket.Rest.GetChannelAsync(id, options).WaitAsync(deadline.Token);
            if (channel is not IMessageChannel messageChannel || channel.Id != id || channel is not IGuildChannel guildChannel || guildChannel.GuildId.ToString() != current.Settings.GuildId)
                throw new UnauthorizedAccessException("Wrong guild or channel type.");
            target = messageChannel;
        }
        if (disclosureAllowed is not null && !disclosureAllowed())
            throw new UnauthorizedAccessException("Library disclosure no longer approved.");
        VerifySession();
        if (beginSend is not null && !beginSend()) return;
        VerifySession();
        await SendToChannelAsync(target, text, mediaCard, deadline.Token, artwork, buttons, mention).WaitAsync(deadline.Token);

        void VerifySession()
        {
            deadline.Token.ThrowIfCancellationRequested();
            if (changed.IsCompleted || !ReferenceEquals(gateway, session) || !session.Connected)
                throw new InvalidOperationException("Discord connection changed.");
            if (expiresAt <= DateTimeOffset.UtcNow)
                throw new UnauthorizedAccessException("Discord delivery expired.");
        }
    }
    // Discord.Net otherwise retries timeouts and HTTP 502 inside a single durable claim.
    internal static RequestOptions SingleAttempt(CancellationToken ct = default) => new() { CancelToken = ct, RetryMode = RetryMode.AlwaysFail };
    internal static async Task<IUserMessage> SendToChannelAsync(IMessageChannel target, string? text, Embed? mediaCard, CancellationToken ct,
        byte[]? artwork = null, MessageComponent? buttons = null, ulong? mention = null)
    {
        var options = SingleAttempt(ct);
        if (artwork is null)
            return await target.SendMessageAsync(text, embed: mediaCard, components: buttons, options: options,
                allowedMentions: mention is { } user ? new AllowedMentions(AllowedMentionTypes.None) { UserIds = [user] } : AllowedMentions.None);
        using var stream = new MemoryStream(artwork, writable: false);
        return await target.SendFileAsync(stream, LibraryDiscordCard.ArtworkName, text, embed: mediaCard,
            allowedMentions: AllowedMentions.None, options: options);
    }

    public async Task<string> DispatchAsync(string request, CancellationToken ct)
    {
        object response;
        var deliveryMayHaveStarted=false;
        try
        {
            if (System.Text.Encoding.UTF8.GetByteCount(request) > 16384) throw new ArgumentException();
            using var doc = JsonDocument.Parse(request, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.GetProperty("apiVersion").GetString() != "1") throw new ArgumentException();
            var operation = root.GetProperty("operation").GetString();
            if (operation == "health") response = new { apiVersion = "1", ok = true, data = new { connected = Connected, state = State } };
            else if (operation == "library.publish")
            {
                var notice = root.GetProperty("payload").GetProperty("notice").Deserialize<Jellyfin.LibraryNotifications.LibraryNotice>(Jellyfin.LibraryNotifications.LibraryNoticeFactory.Json) ?? throw new ArgumentException();
                var accepted = services.GetRequiredService<BridgeLibraryNotices>().Accept(notice);
                response = new { apiVersion = "1", ok = accepted, data = new { status = accepted ? "accepted_or_skipped" : "capacity_reached" } };
            }
            else if(operation=="identity.profile"){
                var id=root.GetProperty("payload").GetProperty("discordId").GetString();if(!BridgeStore.Snowflake(id))throw new ArgumentException();
                var session=gateway;if(session is not { Connected: true }||!Store.Read().Settings.Enabled)throw new InvalidOperationException();
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(5));
                var user=await session.Socket.Rest.GetUserAsync(ulong.Parse(id!),SingleAttempt(deadline.Token)).WaitAsync(deadline.Token);
                if (!session.Connected || !ReferenceEquals(gateway,session)) throw new InvalidOperationException();
                response=new{apiVersion="1",ok=true,data=new{discordId=user.Id.ToString(),username=DiscordIdentityLabel.Username(user.Username)}};
            }
            else if (operation is "send" or "send.secret")
            {
                var payload = root.GetProperty("payload");
                var direct = payload.GetProperty("directMessage").GetBoolean();
                DateTimeOffset? expiresAt = null;
                if (operation == "send.secret")
                {
                    expiresAt = payload.GetProperty("expiresAt").GetDateTimeOffset();
                    var now = DateTimeOffset.UtcNow;
                    if (!direct || expiresAt <= now || expiresAt > now.AddHours(6)) throw new ArgumentException();
                }
                var destination=payload.GetProperty("destination").GetString()!;var text=payload.GetProperty("text").GetString()!;
                if(!BridgeStore.Snowflake(destination)||text is not {Length:>0 and <=2000})throw new ArgumentException();
                var current=Store.Read();if(!direct&&!current.Settings.AllowedChannelIds.Contains(destination))throw new UnauthorizedAccessException();
                Guid? deliveryId=null;
                string? fingerprint=null;
                string? status=null;
                if(payload.TryGetProperty("deliveryId",out var delivery)){
                    if(!Guid.TryParse(delivery.GetString(),out var parsed)||parsed==Guid.Empty)throw new ArgumentException();deliveryId=parsed;
                    fingerprint=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{operation,destination,direct,text}))));
                    // Read an existing receipt even when offline; a delivered message
                    // may be acknowledged, but claimed/uncertain work is never resent.
                    ct.ThrowIfCancellationRequested();deliveryMayHaveStarted=true;
                    status=Store.BeginDelivery(parsed,fingerprint,claimAllowed:false);
                    if(status=="delivered")return JsonSerializer.Serialize(new{apiVersion="1",ok=true,data=new{delivered=true,deduplicated=true}});
                    if(status!="unavailable")return JsonSerializer.Serialize(new{apiVersion="1",ok=false,error=new{code="outcome_uncertain",retryable=false}});
                    deliveryMayHaveStarted=false;
                }
                // Recipient and guild lookups cannot deliver a message. Race
                // competing sends only after those checks, at the send boundary.
                bool BeginSend()
                {
                    deliveryMayHaveStarted=true;
                    if (deliveryId is not {} id) return true;
                    status=Store.BeginDelivery(id,fingerprint!);
                    return status=="new";
                }
                try
                {
                    await SendAsync(destination,direct,text,current.Revision,ct,expiresAt:expiresAt,beginSend:BeginSend);
                    if (deliveryId is {} sent)
                    {
                        if (status=="new") Store.CompleteDelivery(sent,true);
                        else if (status!="delivered") return JsonSerializer.Serialize(new{apiVersion="1",ok=false,error=new{code="outcome_uncertain",retryable=false}});
                    }
                }
                catch when (deliveryMayHaveStarted && status=="new")
                {
                    Store.CompleteDelivery(deliveryId!.Value,false);
                    ct.ThrowIfCancellationRequested();
                    return JsonSerializer.Serialize(new{apiVersion="1",ok=false,error=new{code="outcome_uncertain",retryable=false}});
                }
                response = new { apiVersion = "1", ok = true, data = new { delivered = true } };
            }
            else throw new ArgumentException();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (UnauthorizedAccessException) { response = new { apiVersion = "1", ok = false, error = new { code = "denied", retryable = false } }; }
        catch (ArgumentException) { response = new { apiVersion = "1", ok = false, error = new { code = "invalid_request", retryable = false } }; }
        catch { response = new { apiVersion = "1", ok = false, error = new { code = deliveryMayHaveStarted ? "outcome_uncertain" : "unavailable", retryable = !deliveryMayHaveStarted } }; }
        return JsonSerializer.Serialize(response);
    }
}
