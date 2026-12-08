using AccountHub.Api;
using Xunit;

namespace AccountHub.Notifications.Tests;

public sealed class GroupingTests
{
    [Fact] public async Task CategoryOverridesAreScopedDurableAndDoNotRewriteSourceDefaultsOrStoredEvents()
    {
        var f=new Fixture();f.Service.Register(Registration());var entry=f.Event() with{Metadata=new(){["showId"]="42"}};
        f.Store.SetCategoryGroupingPreference(f.Host.Alice,new("deletion-queue","proposal.updated",false));
        Assert.Null((await f.Service.PresentAsync(f.Host.Alice,entry,f.Service.Catalog(),default)).Group);
        Assert.NotNull((await f.Service.PresentAsync(f.Host.Bob,entry,f.Service.Catalog(),default)).Group);
        var reopened=new NotificationStore(f.Options,f.Protection,f.Clock);Assert.False(Assert.Single(reopened.CategoryGroupingPreferences(f.Host.Alice)).Enabled);
        Assert.Empty(reopened.GroupingPreferences(f.Host.Alice));
        reopened.SetCategoryGroupingPreference(f.Host.Alice,new("deletion-queue","proposal.updated",null));
        Assert.Empty(reopened.CategoryGroupingPreferences(f.Host.Alice));
        Assert.NotNull((await f.Service.PresentAsync(f.Host.Alice,entry,f.Service.Catalog(),default)).Group);
    }
    [Theory] [InlineData("DROP TABLE notification_category_grouping")] [InlineData("UPDATE notification_category_grouping_format SET version=99")]
    public void DamagedOrFutureCategoryFormatIsNotReset(string sql)
    {
        var f=new Fixture();f.Store.SetCategoryGroupingPreference(f.Host.Alice,new("deletion-queue","proposal.updated",false));
        using var db=new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source="+f.Options.DatabasePath);db.Open();using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
        Assert.Throws<NotificationException>(()=>f.Store.CategoryGroupingPreferences(f.Host.Alice));
        Assert.Throws<NotificationException>(()=>f.Store.SetCategoryGroupingPreference(f.Host.Alice,new("deletion-queue","proposal.updated",true)));
    }
    [Fact] public void ProducerPreferenceDependenciesRejectCyclesAndUnknownTargets()
    {
        var f=new Fixture();var registration=Registration() with{PreferenceCategories=[new("category.all","All"),new("category.selected","Selected",false){DisabledBy=["category.all"]}]};
        f.Service.Register(registration);Assert.Equal("category.all",f.Service.Catalog().Single().PreferenceCategories![1].DisabledBy.Single());
        Assert.Throws<NotificationException>(()=>f.Service.Register(registration with{PreferenceCategories=[new("category.all","All"){DisabledBy=["category.selected"]},new("category.selected","Selected"){DisabledBy=["category.all"]}]}));
        Assert.Throws<NotificationException>(()=>f.Service.Register(registration with{PreferenceCategories=[new("category.all","All"){DisabledBy=["category.unknown"]}]}));
    }
    [Fact] public void ProducerNestingIsRoundTrippedAndRejectsUnsafeRelationships()
    {
        var f=new Fixture();var registration=Registration() with{PreferenceCategories=[new("category.all","All"){AggregateChildren=true},new("category.selected","Selected",false){ParentType="category.all"}]};
        f.Service.Register(registration);var categories=f.Service.Catalog().Single().PreferenceCategories!;
        Assert.True(categories[0].AggregateChildren);Assert.Equal("category.all",categories[1].ParentType);
        Assert.Throws<NotificationException>(()=>f.Service.Register(registration with{PreferenceCategories=[new("category.all","All"){ParentType="category.selected"},new("category.selected","Selected"){ParentType="category.all"}]}));
        Assert.Throws<NotificationException>(()=>f.Service.Register(registration with{PreferenceCategories=[new("category.all","All"){AggregateChildren=true}]}));
        Assert.Throws<NotificationException>(()=>f.Service.Register(registration with{PreferenceCategories=[new("category.all","All"){ParentType="category.missing"}]}));
        Assert.Throws<NotificationException>(()=>f.Service.Register(registration with{PreferenceCategories=[new("category.all","All"){AggregateChildren=true},new("category.selected","Selected"){ParentType="category.all",DisabledBy=["category.all"]}]}));
        Assert.Throws<NotificationException>(()=>f.Service.Register(registration with{PreferenceCategories=[new("category.all","All"),new("category.selected","Selected"){ParentType="category.all",Channels=["discord"]}]}));
    }
    [Fact] public async Task ProducerDeclaredDominanceAndMetadataDetermineWhichCategoryGroupingApplies()
    {
        var f=new Fixture();f.Service.Register(Registration() with{PreferenceCategories=[
            new("category.all","All"){Groupable=true,AppliesTo=["proposal.updated"]},
            new("category.requested","Requested",false){Groupable=true,AppliesTo=["proposal.updated"],DisabledBy=["category.all"],MatchMetadataKey="interest",MatchMetadataValue="requested"}
        ]});
        var entry=f.Event() with{Metadata=new(){["showId"]="42",["interest"]="requested"}};
        f.Store.SetCategoryGroupingPreference(f.Host.Alice,new("deletion-queue","category.requested",false));
        f.Store.SetPreference(f.Host.Alice,new("deletion-queue","category.requested","in-app",true));
        Assert.NotNull((await f.Service.PresentAsync(f.Host.Alice,entry,f.Service.Catalog(),default)).Group);
        f.Store.SetPreference(f.Host.Alice,new("deletion-queue","category.all","in-app",false));
        Assert.Null((await f.Service.PresentAsync(f.Host.Alice,entry,f.Service.Catalog(),default)).Group);
        Assert.NotNull((await f.Service.PresentAsync(f.Host.Alice,entry with{Metadata=new(){["showId"]="42",["interest"]="other"}},f.Service.Catalog(),default)).Group);
    }
    private static NotificationRegistration Registration(string source="deletion-queue") => new(source,"1",[new("proposal.updated","Proposal","Proposal changes","explicit-users",new(),[])]) { Grouping=new("showId","Show","showName") };
    [Fact] public async Task ProducerKeyAndLabelAreProjectedPerRecipientWithoutChangingStoredEvents()
    {
        var f=new Fixture();f.Service.Register(Registration());
        var entry=f.Event() with {Metadata=new(){["showId"]="show-42",["showName"]="Example show"}};
        await f.Publish(entry);
        var first=await f.Service.PresentAsync(f.Host.Alice,entry,f.Service.Catalog(),default);
        var second=await f.Service.PresentAsync(f.Host.Alice,entry with {EventId=Guid.NewGuid(),Title="Another episode"},f.Service.Catalog(),default);
        Assert.Equal(first.Group,second.Group);Assert.Equal("Example show",first.Group!.Label);Assert.Equal(64,first.Group.Key.Length);Assert.DoesNotContain("show-42",first.Group.Key);
        Assert.Null(f.Store.Inbox(f.Host.Alice,0,10,null,false,false).Single().Event.Group);
        Assert.Null((await f.Service.PresentAsync(f.Host.Alice,entry with {Metadata=null},f.Service.Catalog(),default)).Group);
        Assert.Null((await f.Service.PresentAsync(f.Host.Alice,entry with {Severity="critical"},f.Service.Catalog(),default)).Group);
    }
    [Fact] public async Task PersonalOverrideWinsOverRevisionedPluginDefaultAndCanBeClearedToInherit()
    {
        var f=new Fixture();f.Service.Register(Registration());var entry=f.Event() with{Metadata=new(){["showId"]="42"}};
        f.Service.SaveGrouping(new("deletion-queue",1,false));Assert.Equal(2,f.Service.Catalog().Single().Revision);
        Assert.Throws<NotificationException>(()=>f.Service.SaveGrouping(new("deletion-queue",1,true)));
        Assert.Null((await f.Service.PresentAsync(f.Host.Alice,entry,f.Service.Catalog(),default)).Group);
        f.Store.SetGroupingPreference(f.Host.Alice,new("deletion-queue",true));
        Assert.NotNull((await f.Service.PresentAsync(f.Host.Alice,entry,f.Service.Catalog(),default)).Group);
        Assert.Null((await f.Service.PresentAsync(f.Host.Bob,entry,f.Service.Catalog(),default)).Group);
        f.Store.SetGroupingPreference(f.Host.Alice,new("deletion-queue",null));Assert.Empty(f.Store.GroupingPreferences(f.Host.Alice));
        Assert.Null((await f.Service.PresentAsync(f.Host.Alice,entry,f.Service.Catalog(),default)).Group);
    }
    [Fact] public async Task GroupsAreSourceScopedAndPreferencesAndDefaultsSurviveRestartAndReregistration()
    {
        var f=new Fixture();var registration=Registration();f.Service.Register(registration);f.Service.Register(Registration("discord-bridge"));
        var entry=f.Event() with{Metadata=new(){["showId"]="42"}};
        var a=await f.Service.PresentAsync(f.Host.Alice,entry,f.Service.Catalog(),default);
        var b=await f.Service.PresentAsync(f.Host.Alice,entry with{Source="discord-bridge"},f.Service.Catalog(),default);
        Assert.NotEqual(a.Group!.Key,b.Group!.Key);
        f.Service.SaveGrouping(new("deletion-queue",1,false));f.Store.SetGroupingPreference(f.Host.Alice,new("discord-bridge",false));
        f.Service.Register(registration with {Version="2"});
        var reopened=new NotificationStore(f.Options,f.Protection,f.Clock);
        Assert.False(reopened.NotificationTypes().Single(value=>value.Source=="deletion-queue").Grouping!.DefaultEnabled);
        Assert.False(reopened.GroupingPreferences(f.Host.Alice).Single().Enabled);
    }
    [Fact] public async Task ProducersCannotForgeGroupingProjectionOrDeclareSecretMetadataAsAGroupingKey()
    {
        var f=new Fixture();
        foreach(var key in new[]{"password","token","authorization","path","bad.key"})Assert.Throws<NotificationException>(()=>f.Service.Register(Registration() with{Grouping=new(key,"Unsafe")}));
        f.Service.Register(Registration());
        await Assert.ThrowsAsync<NotificationException>(()=>f.Publish(f.Event() with{Group=new("forged","Show")}));
        f.Service.Register(Registration("discord-bridge") with{Grouping=null});
        Assert.Throws<NotificationException>(()=>f.Service.SaveGrouping(new("discord-bridge",1,true)));
    }
}
