using System.Reflection;
using Discord.Interactions;
using Jellyfin.Plugin.DiscordBridge;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DiscordBridge.Tests;

public sealed class InvitationOptionsTests
{
    [Fact]
    public async Task DiscordBuildsTopicChoicesAndInvitationBoundsOffline()
    {
        using var client = new Discord.Rest.DiscordRestClient();
        using var commands = new InteractionService(client);
        var directory = Directory.CreateTempSubdirectory("discord-commands-");
        try
        {
            using var services = new ServiceCollection().AddLogging().AddSingleton<BridgeRuntime>()
                .AddSingleton<WatchPartyCommands>().AddSingleton(new BridgeStore(directory.FullName)).BuildServiceProvider();
            await commands.AddModuleAsync<SlashCommands>(services);
        }
        finally { directory.Delete(true); }
        var help = Assert.Single(commands.SlashCommands,command => command.Name == "help");
        var topic = Assert.Single(help.Parameters);
        Assert.False(topic.IsRequired);
        Assert.Equal(new[] { "account", "signup", "party" },topic.Choices.Select(choice => choice.Value.ToString()));
        foreach (var name in new[] { "invite", "watchparty" })
        {
            var command = Assert.Single(commands.SlashCommands,item => item.Name == name);
            Assert.Equal(1d,command.Parameters.Single(option => option.Name == "uses").MinValue);
            Assert.Equal(name == "invite" ? 15d : 1d,command.Parameters.Single(option => option.Name == "expires-in-minutes").MinValue);
        }
    }

    public class SessionProxy:DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method,object?[]? args)=>method?.Name=="get_Sessions"?Array.Empty<SessionInfo>():throw new NotSupportedException(method?.Name);
    }
    [Fact]public async Task MissingRealNativeDeviceHasActionableGuidanceWithoutCallingAPartyProvider()
    {
        var directory=Path.Combine(Path.GetTempPath(),"opencode","bridge-no-device-"+Guid.NewGuid().ToString("N"));
        try{
            var store=new BridgeStore(directory);var before=store.Read();
            using var provider=new ServiceCollection().AddSingleton(store).AddSingleton(DispatchProxy.Create<ISessionManager,SessionProxy>()).BuildServiceProvider();
            var error=await Assert.ThrowsAsync<AccountCommandException>(()=>new WatchPartyCommands(provider).InviteAsync(Guid.NewGuid(),default));
            Assert.Equal("active_device_required",error.Code);Assert.Contains("No invitation was created",error.Message);Assert.Equal(before.Revision,store.Read().Revision);
        }finally{if(Directory.Exists(directory))Directory.Delete(directory,true);}
    }
    [Fact] public void SignupAndWatchPartyAreDistinctTopLevelCommandsWithOnlyTheRequestedOptions()
    {
        var methods=typeof(SlashCommands).GetMethods().Where(m=>m.GetCustomAttribute<SlashCommandAttribute>() is not null).ToArray();
        var party=Assert.Single(methods,m=>m.GetCustomAttribute<SlashCommandAttribute>()!.Name=="watchparty");
        Assert.Equal(new[]{"user","uses","minutes","guests","details"},party.GetParameters().Select(p=>p.Name));
        Assert.All(party.GetParameters(),p=>Assert.True(p.IsOptional));
        var signup=Assert.Single(methods,m=>m.GetCustomAttribute<SlashCommandAttribute>()!.Name=="invite");
        Assert.Equal(new[]{"uses","minutes","profileId","user"},signup.GetParameters().Select(p=>p.Name));
        Assert.All(signup.GetParameters(),p=>Assert.True(p.IsOptional));
    }
    [Fact] public void PartyOverridesCanOnlyNarrowLimitsAndSharingNeedsSeparatePermission()
    {
        var user=Guid.NewGuid();
        var config=new Configuration{WatchPartyUses=4,WatchPartyExpiryMinutes=20};
        Assert.Equal((4,20,false),WatchPartyCommands.Options(config,user,null,null,null,false));
        Assert.Equal((2,10,false),WatchPartyCommands.Options(config,user,2,10,false,false));
        foreach(var (uses,minutes) in new[]{(0,5),(5,10),(1,0),(1,21)})
            Assert.Throws<AccountCommandException>(()=>WatchPartyCommands.Options(config,user,uses,minutes,null,false));
        Assert.Throws<AccountCommandException>(()=>WatchPartyCommands.Options(config,user,null,null,null,true));
        config.Permissions.Users[user]=new(){["party.details"]=true,["party.guests"]=true};
        Assert.Throws<AccountCommandException>(()=>WatchPartyCommands.Options(config,user,null,null,true,true));
        config.WatchPartyGuests=true;
        Assert.Equal((4,20,true),WatchPartyCommands.Options(config,user,null,null,true,true));
        Assert.Throws<AccountCommandException>(()=>WatchPartyCommands.Options(config,Guid.NewGuid(),null,null,true,true));
    }
    [Fact] public void IndependentBridgeDefaultsAreBoundedAndNativeAuthorityIsNotGranted()
    {
        var config=new Configuration();Assert.Equal(1,config.InviteDefaultUses);Assert.False(config.WatchPartyGuests);BridgeStore.Validate(config);
        config.InviteDefaultUses=3;config.InviteMaxUses=2;Assert.Throws<ArgumentException>(()=>BridgeStore.Validate(config));
        config.InviteDefaultUses=2;BridgeStore.Validate(config);
        config.InviteMaxExpiryMinutes=30;Assert.Throws<ArgumentException>(()=>BridgeStore.Validate(config));
        config.InviteDefaultExpiryMinutes=30;BridgeStore.Validate(config);
        config.WatchPartyUses=101;Assert.Throws<ArgumentException>(()=>BridgeStore.Validate(config));
        Assert.False(BridgePermissions.Allowed(config,"invite.create"));Assert.False(BridgePermissions.Allowed(config,"party.guests"));
        Assert.True(BridgePermissions.Allowed(config,"party.share.channel"));config.Permissions.Defaults["party.share.channel"]=false;Assert.False(BridgePermissions.Allowed(config,"party.share.channel"));
        Assert.False(new BridgeLibraryNotices(null!).ObserveNative);
        Assert.False(new BridgeLibraryNotices(null!).CaptureLocally);
    }
}
