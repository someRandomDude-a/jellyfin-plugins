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

    [Fact]
    public async Task InvitationUsesHttpsButtonAndRestrictsMentionsToSelectedRecipient()
    {
        var channel=DispatchProxy.Create<IMessageChannel,MessageChannelProbe>();
        var probe=(MessageChannelProbe)(object)channel;
        var address=new Uri("https://fixture.invalid/join#fixture");
        var invitation=new WatchPartyInvitation(address,1,DateTimeOffset.UtcNow.AddMinutes(5),1,false,
            "Fixture",TimeSpan.FromSeconds(65),()=>true);
        var card=SlashCommands.PartyCard(invitation);
        Assert.Contains("0:01:05",Assert.Single(card.Fields).Value);
        Assert.Empty(SlashCommands.PartyCard(invitation with { Title=null }).Fields);
        Assert.Contains("Jellyfin sign-in required",card.Description);
        Assert.Contains($"<t:{invitation.Expires.ToUnixTimeSeconds()}:R>",card.Description);
        var shared = SlashCommands.PartyCard(invitation with { Guests=true,Title="@everyone\n**movie**" });
        Assert.Contains("Guests allowed",shared.Description);
        Assert.DoesNotContain('@',Assert.Single(shared.Fields).Value);
        Assert.DoesNotContain(address.AbsoluteUri,shared.Description);
        var buttons=SlashCommands.LinkButton("Join",address);
        await BridgeRuntime.SendToChannelAsync(channel,"<@12345678>",card,default,buttons:buttons,mention:12345678);
        Assert.Same(buttons,probe.Argument("components"));
        var mentions=Assert.IsType<AllowedMentions>(probe.Argument("allowedMentions"));
        Assert.Equal(12345678UL,Assert.Single(mentions.UserIds));
        Assert.Equal(AllowedMentionTypes.None,mentions.AllowedTypes);
        Assert.Throws<ArgumentException>(()=>SlashCommands.LinkButton("Join",new Uri("http://fixture.invalid/")));
    }

    [Fact]
    public void HelpRespectsCommandAvailabilityAndTopicWithoutExposingOverrides()
    {
        var settings = new Configuration { EnableWatchPartyCommands=false };
        var card = SlashCommands.HelpCard(settings,null)!;
        Assert.DoesNotContain(card.Fields,f=>f.Value.Contains("/watchparty") || f.Value.Contains("`/invite`"));
        Assert.Empty(SlashCommands.HelpCard(settings,"party")!.Fields);
        var id = Guid.NewGuid();
        settings.Permissions.Users[id] = new() { ["invite.create"]=true };
        var signup = Assert.Single(SlashCommands.HelpCard(settings,"signup")!.Fields);
        Assert.Contains("`/invite`",signup.Value);
        Assert.DoesNotContain(id.ToString(),signup.Value);
        settings.Permissions.Defaults["help"]=false;
        Assert.Null(SlashCommands.HelpCard(settings,null));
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
