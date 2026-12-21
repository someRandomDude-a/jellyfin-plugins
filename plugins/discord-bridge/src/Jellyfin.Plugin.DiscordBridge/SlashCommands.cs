using Discord;
using Discord.Interactions;
using Jellyfin.Plugin.PrivateSyncPlay.Api;

namespace Jellyfin.Plugin.DiscordBridge;

public sealed class SlashCommands(BridgeRuntime runtime, BridgeStore store, WatchPartyCommands parties) : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("help", "Browse Jellyfin commands or choose a topic for private help")]
    public async Task Help([Summary("topic", "Which commands do you need?"),
        Choice("My account", "account"), Choice("Signup invitations", "signup"), Choice("Watch parties", "party")] string? topic = null)
    {
        var settings = store.Read().Settings;
        var card = HelpCard(settings, topic);
        await RespondAsync(card is null ? "Help is disabled." : null, embed:card, ephemeral:true,
            allowedMentions:AllowedMentions.None, options:BridgeRuntime.SingleAttempt());
        runtime.Interactions.Record("help", "completed");
    }

    internal static Embed? HelpCard(Configuration settings, string? topic)
    {
        if (!BridgePermissions.Allowed(settings,"help")) return null;
        var card = new EmbedBuilder().WithTitle("Jellyfin commands").WithColor(new Color(0x00A4DCu))
            .WithFooter("Never share passwords or verification codes.");
        void Group(string key, string name, params (string Command, string Guide)[] commands)
        {
            if (topic != null && topic != key) return;
            var lines = commands.Where(item => BridgePermissions.Advertise(settings,item.Command))
                .Select(item => $"`/{item.Command}`  {item.Guide}").ToArray();
            if (lines.Length > 0) card.AddField(name,string.Join("\n",lines));
        }
        Group("account","My account",("link","Confirm your account in Jellyfin."),
            ("status","Check your link privately."),("reset","Get a recovery DM. Sign in and verify in the same browser."),
            ("unlink","Disconnect Discord. Both accounts stay active."));
        Group("signup","Signup invitations",("invite","Create a private link. Choose a user to send a DM if permitted."),
            ("verify-signup","Only enter the code from your own signup page."));
        Group("party","Watch parties",("watchparty","Start playback in Jellyfin. Choose a user for a DM or post in this approved channel. Anyone with the link can try to join. Playback details stay private unless you enable `share-playback`."));
        return card.WithDescription(card.Fields.Count == 0 ? "No matching commands are enabled on this server."
            : "Commands on this server depend on your account permissions.").Build();
    }
    [SlashCommand("link", "Link through a signed-in Jellyfin confirmation page")]
    public Task Link() => Identity("link.prepare");
    [SlashCommand("verify-signup", "Verify your own Discord account for a Jellyfin signup")]
    public async Task VerifySignup([Summary("code", "Private signup verification code from the invitation page")] string code,
        [Summary("confirm", "Confirm linking your Discord identity to this signup")] bool confirm = false)
    {
        await DeferAsync(ephemeral: true, options: BridgeRuntime.SingleAttempt());
        try
        {
            if (!confirm) { await ReplyAsync("Use confirm:true only for your own signup. Never verify a code supplied by someone else."); return; }
            var result = await runtime.IdentityAsync("signup.verify", Context.User.Id, CancellationToken.None, Context.User.Username, new { code, confirm });
            await ReplyAsync(result.GetProperty("message").GetString());
        }
        catch { await ReplyAsync("Signup verification could not be confirmed. Return to the invitation page and check its status; do not share the code."); }
    }
    [SlashCommand("unlink", "Remove your verified Jellyfin link")]
    public async Task Unlink([Summary("confirm", "Confirm unlinking your own Discord account")] bool confirm = false)
    { if (!confirm) { await RespondAsync("Run again with confirm:true to unlink your own account.", ephemeral: true, allowedMentions: AllowedMentions.None, options: BridgeRuntime.SingleAttempt()); return; } await Identity("unlink"); }
    [SlashCommand("reset", "Send your own one-time password recovery link by DM")]
    public Task Reset() => Identity("reset");
    [SlashCommand("status", "Show your own link status")]
    public Task Status() => Identity("status");
    [SlashCommand("invite", "Create a signup invitation using administrator-approved defaults and limits")]
    public async Task AccountInvite([Summary("uses", "Maximum account signups; administrator limits apply"), MinValue(1)] int? uses = null, [Summary("expires-in-minutes", "At least 15 minutes; administrator limits apply"), MinValue(15)] int? minutes = null,
        [Summary("profile-id", "Optional invite profile ID; native Jellyfin administrators only")] string? profileId = null,
        [Summary("user", "Send this signup invitation by direct message to this user")] IUser? user = null)
    {
        await DeferAsync(ephemeral: true, options: BridgeRuntime.SingleAttempt());
        try {
            var snapshot=store.Read(); var c=snapshot.Settings; var count=uses??c.InviteDefaultUses; var expiry=minutes??c.InviteDefaultExpiryMinutes;
            Guid? sender=null;
            if(user is not null){
                if(user.IsBot || user.Id==Context.User.Id){await ReplyAsync("Choose another person to invite.");return;}
                sender=(await runtime.IdentityAsync("identity",Context.User.Id,CancellationToken.None)).GetProperty("userId").GetGuid();
                if(!BridgePermissions.Permitted(c,"invite.dm",sender.Value)){await ReplyAsync("Sending signup invitations by DM is disabled for your account.");return;}
            }
            if(count<1||count>c.InviteMaxUses||expiry<15||expiry>c.InviteMaxExpiryMinutes) { await ReplyAsync(runtime.Failure("invite_limits",$"Choose uses from 1–{c.InviteMaxUses} and expiry from 15–{c.InviteMaxExpiryMinutes} minutes. No invitation was created."));runtime.Interactions.Record("invite.create","rejected_limits"); return; }
            var result=await runtime.IdentityAsync("invite.create",Context.User.Id,CancellationToken.None,Context.User.Username,new{uses=count,expiresInMinutes=expiry,profileId});
            var message=result.GetProperty("message").GetString();
            if (result.TryGetProperty("invitationUrl",out var url) && url.ValueKind==System.Text.Json.JsonValueKind.String)
            {
                var buttons=LinkButton("Create account",new Uri(url.GetString()!));
                if (user is null)
                    await FollowupAsync(embed:SignupCard(false),components:buttons,ephemeral:true,allowedMentions:AllowedMentions.None,options:BridgeRuntime.SingleAttempt());
                else
                {
                    var current=(await runtime.IdentityAsync("identity",Context.User.Id,CancellationToken.None)).GetProperty("userId").GetGuid();
                    if (current!=sender || store.Read().Revision!=snapshot.Revision) throw new UnauthorizedAccessException();
                    await runtime.SendAsync(user.Id.ToString(),true,$"<@{user.Id}> You’re invited to Jellyfin.",snapshot.Revision,
                        CancellationToken.None,mediaCard:SignupCard(true),buttons:buttons,mention:user.Id);
                    await ReplyAsync("Signup invitation sent by DM.");
                }
            }
            else await ReplyAsync(message);
            runtime.Interactions.Record("invite.create","completed");
        } catch(AccountCommandException error) { await ReplyAsync(runtime.Failure(error.Code,error.Message,error.ErrorId)); }
        catch { await ReplyAsync(runtime.Failure("invite_uncertain","Invitation could not be confirmed. Check existing invitations before creating another.")); }
    }
    [SlashCommand("watchparty", "Post a watch party in this channel or choose a user for a private DM")]
    public async Task WatchParty([Summary("user", "Optional @user: DM the link instead of posting it in this approved channel")] IUser? user = null,
        [Summary("uses","Limit the number of joins"), MinValue(1)] int? uses = null,
        [Summary("expires-in-minutes","Shorten the invitation lifetime"), MinValue(1)] int? minutes = null,
        [Summary("guests","Allow guests only when enabled by the administrator")] bool? guests = null,
        [Summary("share-playback","Share the current title and playback position with everyone receiving this link")] bool details = false)
    {
        await DeferAsync(ephemeral: true, options: BridgeRuntime.SingleAttempt());
        try {
            var c=store.Read().Settings;
            if(user?.IsBot==true)throw AccountCommandException.FromCode("invalid_party_recipient");
            if(user is null&&!c.AllowedChannelIds.Contains(Context.Channel.Id.ToString())) { await ReplyAsync("This channel is not approved. Use an approved channel or specify @user for a DM.");return; }
            var identity=await runtime.IdentityAsync("identity",Context.User.Id,CancellationToken.None);var native=identity.GetProperty("userId").GetGuid();
            BridgePermissions.Require(c,user is null?"party.share.channel":"party.share.dm",native);
            var link=await parties.InviteAsync(native,CancellationToken.None,uses,minutes,guests,details);
            var currentIdentity=await runtime.IdentityAsync("identity",Context.User.Id,CancellationToken.None);
            if(currentIdentity.GetProperty("userId").GetGuid()!=native)throw new UnauthorizedAccessException();
            var current=store.Read();var latest=current.Settings;if(!latest.Enabled||current.Revision!=link.BridgeRevision)throw new UnauthorizedAccessException();
            WatchPartyCommands.Options(latest,native,uses,minutes,guests,details);
            BridgePermissions.Require(latest,user is null?"party.share.channel":"party.share.dm",native);
            await runtime.SendAsync((user?.Id??Context.Channel.Id).ToString(),user is not null,user is null?null:$"<@{user.Id}> You’re invited!",
                link.BridgeRevision,CancellationToken.None,PartyCard(link),link.StillCurrent,link.Expires,
                buttons:LinkButton("Join watch party",link.Url),mention:user?.Id);
            await ReplyAsync(user is null?"Invitation posted in this channel.":"Invitation sent by DM to the selected user.");
            runtime.Interactions.Record("watchparty",user is null?"delivered_channel":"delivered_dm");
        } catch(AccountCommandException error){runtime.Interactions.Record("watchparty","unavailable");await ReplyAsync(runtime.Failure(error.Code,error.Message,error.ErrorId));}
        catch(WatchPartyException error)when(error.StatusCode is 400 or 403 or 409 or 429){runtime.Interactions.Record("watchparty","unavailable");var safe=AccountCommandException.FromCode("native_party_denied");await ReplyAsync(runtime.Failure(safe.Code,safe.Message,error.ErrorId));}
        catch(Exception error) {runtime.Interactions.Record("watchparty","unavailable"); await ReplyAsync(runtime.Failure("party_invite_uncertain","Unable to confirm the invitation or delivery. Check the selected destination and native party before trying again; no automatic resend was made.",(error as WatchPartyException)?.ErrorId)); }
    }
    internal static MessageComponent LinkButton(string label, Uri url)
    {
        if (!url.IsAbsoluteUri || url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length != 0 || url.AbsoluteUri.Length > 512)
            throw new ArgumentException("Invalid invitation address.");
        return new ComponentBuilder().WithButton(label,style:ButtonStyle.Link,url:url.AbsoluteUri).Build();
    }

    internal static Embed SignupCard(bool recipient) => new EmbedBuilder()
        .WithTitle(recipient ? "Join Jellyfin" : "Signup invitation ready").WithColor(new Color(0x00A4DCu))
        .WithDescription(recipient ? "Review the invitation and choose your account details in Jellyfin."
            : "Copy the link from the button and share it only with the intended recipient.")
        .WithFooter("Keep this invitation private.").Build();

    internal static Embed PartyCard(WatchPartyInvitation link)
    {
        var card = new EmbedBuilder().WithTitle("Jellyfin watch party").WithColor(new Color(0x7662E8u))
            .WithDescription($"**{(link.Guests ? "Guests allowed" : "Jellyfin sign-in required")}**\n" +
                $"Up to {link.Uses} {(link.Uses == 1 ? "join" : "joins")} · Expires <t:{link.Expires.ToUnixTimeSeconds()}:R>")
            .WithFooter("Anyone with this link can try to join.");
        if (!string.IsNullOrWhiteSpace(link.Title))
        {
            var title = new string(link.Title.Where(c=>!char.IsControl(c)).Take(180).ToArray());
            if (!string.IsNullOrWhiteSpace(title))
                card.AddField("Now playing",LibraryDiscordCard.Plain(title)+$" · `{(int)link.Position.TotalHours}:{link.Position.Minutes:00}:{link.Position.Seconds:00}`");
        }
        return card.Build();
    }

    private async Task Identity(string operation)
    {
        await DeferAsync(ephemeral: true, options: BridgeRuntime.SingleAttempt());
        try
        {
            var result = await runtime.IdentityAsync(operation, Context.User.Id, CancellationToken.None,Context.User.Username);
            var message=result.GetProperty("message").GetString();
            if (operation == "link.prepare" && result.TryGetProperty("linkUrl",out var link))
            {
                var card = new EmbedBuilder().WithTitle("Connect Discord to Jellyfin").WithColor(new Color(0x00A4DCu))
                    .WithDescription("Check both accounts in Jellyfin before confirming. Your browser may already be signed in.")
                    .WithFooter("Private link · Expires in 5 minutes").Build();
                await FollowupAsync(embed:card, components:LinkButton("Review accounts",new Uri(link.GetString()!)),
                    ephemeral:true,allowedMentions:AllowedMentions.None,options:BridgeRuntime.SingleAttempt());
            }
            else await ReplyAsync(message);
            runtime.Interactions.Record(operation, "completed");
        }
        catch (AccountCommandException error) { runtime.Interactions.Record(operation, "unavailable"); await ReplyAsync(runtime.Failure(error.Code,error.Message,error.ErrorId)); }
        catch (Exception error) { runtime.Interactions.Record(operation, "unavailable");var timeout=error is OperationCanceledException or TimeoutException;await ReplyAsync(runtime.Failure(timeout?"account_timeout":"account_unavailable",timeout?"The request timed out. Check your account.":"Account service unavailable. Contact an administrator.")); }
    }

    private Task ReplyAsync(string? message) =>
        FollowupAsync(message, ephemeral: true, allowedMentions: AllowedMentions.None, options: BridgeRuntime.SingleAttempt());
}
