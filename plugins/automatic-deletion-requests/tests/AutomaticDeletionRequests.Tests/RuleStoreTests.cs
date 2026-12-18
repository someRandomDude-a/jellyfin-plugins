using System.Reflection;
using System.Text.Json;
using Jellyfin.Plugin.AutomaticDeletionRequests;
using MediaBrowser.Common.Configuration;

namespace AutomaticDeletionRequests.Tests;

public sealed class RuleStoreTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "automatic-store-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(root, "automatic-deletion-requests", "rules.json");
    private RuleStore Store() {
        var paths = DispatchProxy.Create<IApplicationPaths, LiveRuleTests.Proxy>();
        ((LiveRuleTests.Proxy)(object)paths).Call = (method, _) => method.Name == "get_DataPath" ? root : throw new NotSupportedException();
        return new(paths);
    }
    private string Database => Path.ChangeExtension(FilePath,"sqlite3");
    private void Seed(Action<RuleState>? configure = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var state = new RuleState { SchemaVersion = 2 };
        if (configure == null) state.Submitted["old-rule"] = [Guid.NewGuid()];
        else configure(state);
        File.WriteAllBytes(FilePath, JsonSerializer.SerializeToUtf8Bytes(state));
        File.WriteAllBytes(FilePath + ".installed", [1]);
    }

    [Fact] public void UnchangedRuleReceiptDoesNotReplaceTheFile()
    {
        Seed();
        Assert.Single(Store().Read(s => s.Submitted));
        File.SetLastWriteTimeUtc(Database, DateTime.UnixEpoch.AddDays(3650));
        var before = File.GetLastWriteTimeUtc(Database);
        Store().Write(s => s.Submitted["old-rule"] = [.. s.Submitted["old-rule"]]);
        Assert.Equal(before, File.GetLastWriteTimeUtc(Database));
    }

    [Theory][InlineData(999)][InlineData(-1)]
    public void UnsupportedSchemaNeverAdoptsOrOverwritesState(int version) {
        Seed();var document=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
        document["SchemaVersion"]=version;var original=document.ToJsonString();File.WriteAllText(FilePath,original);
        Assert.Throws<InvalidOperationException>(()=>Store().Read(s=>s.Configuration));
        Assert.Throws<InvalidOperationException>(()=>Store().Write(s=>true));
        Assert.Equal(original,File.ReadAllText(FilePath));
    }
    [Fact]public void UnversionedPublishedShapeKeepsReceiptsDuringAtomicUpgrade(){
        Seed();var document=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        document.Remove("SchemaVersion");File.WriteAllText(FilePath,document.ToJsonString());
        var receipt=Assert.Single(Store().Read(s=>s.Submitted["old-rule"]));
        Store().Write(s=>true);
        Assert.Equal(2,JsonDocument.Parse(File.ReadAllText(FilePath)).RootElement.GetProperty("SchemaVersion").GetInt32());
        Assert.Equal(receipt,Assert.Single(Store().Read(s=>s.Submitted["old-rule"])));
    }
    [Fact]public void CutoverPreservesPublishedEnablementAndResumesFromAnUncommittedTemporaryFile(){
        Seed();var document=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        document.Remove("SchemaVersion");
        var config=document["Configuration"]!.AsObject();
        var actor=Guid.NewGuid();var library=Guid.NewGuid();var time=DateTimeOffset.UtcNow;
        config["Enabled"]=true;config["ActorId"]=actor;config["LibraryId"]=library;config["Revision"]=7;
        document["LastRun"]=JsonSerializer.SerializeToNode(time);
        File.WriteAllText(FilePath,document.ToJsonString());
        File.WriteAllText(FilePath+".pending","{");

        var loaded=Store().Read(s=>s);
        Assert.Equal(2,loaded.SchemaVersion);
        Assert.True(loaded.Configuration.Enabled);
        Assert.Equal((actor,library,7L),(loaded.Configuration.ActorId,loaded.Configuration.LibraryId,loaded.Configuration.Revision));
        Assert.Equal(time,loaded.LastRun);
        Assert.Single(loaded.Submitted["old-rule"]);
        Assert.False(File.Exists(FilePath+".pending"));
        var committed=File.ReadAllBytes(FilePath);
        Assert.True(Store().Read(s=>s.Configuration.Enabled));
        Assert.Equal(committed,File.ReadAllBytes(FilePath));
    }
    [Fact]public void LowercaseFutureSchemaCannotBeSilentlyTreatedAsLegacy(){
        Seed();var document=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        document.Remove("SchemaVersion");document["schemaVersion"]=999;File.WriteAllText(FilePath,document.ToJsonString());
        Assert.Throws<InvalidOperationException>(()=>Store().Read(s=>s.Configuration));
    }
    [Fact]
    public void PublishedVersionOneRulesRetainTheirOldTargetAndReceipts()
    {
        var receipt = Guid.NewGuid();
        Seed(state =>
        {
            state.Submitted["original"] = [receipt];
            state.Configuration = state.Configuration with
            {
                Rules = [new("original", "Original rule", true, "all",
                    [new("title", "contains", JsonSerializer.SerializeToElement("Fixture"))])]
            };
        });
        var published = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        published["SchemaVersion"] = 1;
        File.WriteAllText(FilePath, published.ToJsonString());
        File.WriteAllText(FilePath + ".pending", "{");
        var upgraded = Store().Read(state => state);
        var rule = Assert.Single(upgraded.Configuration.Rules);
        Assert.Null(rule.TargetScope);
        Assert.True(rule.Enabled);
        Assert.Equal(receipt, Assert.Single(upgraded.Submitted["original"]));
        Assert.Equal(2, upgraded.SchemaVersion);
        Assert.False(File.Exists(FilePath + ".pending"));
    }

    [Fact] public void MissingEstablishedStateFailsClosedAcrossNewStoreInstances() {
        Seed(); File.Delete(FilePath);
        Assert.Throws<InvalidOperationException>(() => Store().Read(s => s.Configuration));
        Assert.Throws<InvalidOperationException>(() => Store().Write(s => true));
        Assert.False(File.Exists(FilePath));
    }
    [Fact] public void MissingDatabaseCannotReimportStalePublishedRules()
    {
        Seed();
        Store().Write(s => s.Configuration = s.Configuration with { Revision = 42 });
        Assert.True(Store().Current(42, false));
        Assert.False(Store().Current(42));
        File.Delete(Database);
        Assert.Throws<InvalidOperationException>(() => Store().Read(s => s.Configuration));
        Assert.Throws<InvalidOperationException>(() => Store().Write(s => true));
        Assert.False(File.Exists(Database));
    }
    [Fact] public void LegacyStateIsAdoptedAndOrphanedPendingStateIsNotAFirstInstall() {
        Seed(); File.Delete(FilePath + ".installed");
        Assert.Single(Store().Read(s => s.Submitted)); Assert.True(File.Exists(FilePath + ".installed"));
        File.Delete(Database); File.Delete(Database + ".installed");
        File.Delete(FilePath); File.Delete(FilePath + ".installed"); File.WriteAllText(FilePath + ".pending", "{}");
        Assert.Throws<InvalidOperationException>(() => Store().Read(s => s.Configuration));
    }
    [Fact] public void LargeCatalogRoundTripsAndRejectsDanglingLibraryOutputsAtomically() {
        var rules = Enumerable.Range(0, 101).Select(i => new Rule("rule"+i, "Rule", false, "all",
            [new Condition("title","contains",JsonSerializer.SerializeToElement("film"))])).ToArray();
        var filters = Enumerable.Range(0, 60).Select(i => new LibraryFilter("library"+i, "Library", Guid.NewGuid(),
            rules[0], i == 0 ? rules.Select(r => r.Id).ToArray() : [])).ToArray();
        Store().Write(s => s.Configuration = s.Configuration with { Rules=rules, Filters=filters });
        Assert.Throws<InvalidOperationException>(() => Store().Write(s => s.Configuration = s.Configuration with { Rules=rules[..^1] }));
        var saved=Store().Read(s=>s.Configuration);
        Assert.Equal(60,saved.Filters!.Length);
        Assert.Equal(saved.Rules.Select(r=>r.Id),saved.Filters[0].Outputs);
    }
    [Fact] public void OversizedWritePreservesLastReadableState() {
        Seed(); var before = File.ReadAllBytes(FilePath);
        Assert.Throws<InvalidOperationException>(() => Store().Write(s => {
            s.Configuration = s.Configuration with { Rules = Enumerable.Range(0, 50).Select(i => new Rule("r" + i, "Rule", false, "all",
                Enumerable.Range(0, 50).Select(_ => new Condition("title", "contains", JsonSerializer.SerializeToElement(new string('a', 450)))).ToArray())).ToArray() };
            for (var i = 0; i < 4; i++) s.Submitted["history" + i] = Enumerable.Range(0, 9000).Select(_ => Guid.NewGuid()).ToHashSet();
            return true;
        }));
        Assert.Equal(before, File.ReadAllBytes(FilePath)); Assert.Single(Store().Read(s => s.Submitted));
        Assert.False(File.Exists(FilePath + ".pending"));
    }
    [Theory] [InlineData("{\"Configuration\":null}")] [InlineData("{\"Submitted\":null}")]
    [InlineData("{\"Submitted\":{\"rule\":null}}")]
    [InlineData("{\"Submitted\":{\"rule\":[\"00000000-0000-0000-0000-000000000000\"]}}")]
    public void InvalidStateNeverResetsOrRewritesHistory(string json) {
        Seed(); File.WriteAllText(FilePath, json);
        Assert.Throws<InvalidOperationException>(() => Store().Read(s => s.Configuration));
        Assert.Equal(json, File.ReadAllText(FilePath));
    }
    [Fact] public void NullRulesAndConditionsAreRejectedAsInvalidConfiguration() {
        var config = Store().Read(s => s.Configuration);
        Assert.Throws<InvalidOperationException>(() => RuleEngine.Validate(config with { Rules = [null!] }));
        Assert.Throws<InvalidOperationException>(() => RuleEngine.Validate(config with { Rules = [new("r", "Rule", false, "all", [null!])] }));
    }
    [Fact] public void RuleHandlerSelectionPersistsAndHistoricalMissingSelectionUsesTheDefaultWithoutLosingReceipts() {
        var receipt = Guid.NewGuid();
        Store().Write(s => s.Submitted["old-rule"] = [receipt]);
        Store().Write(s => { s.Configuration = s.Configuration with { Rules = [new("r", "Rule", false, "all", [new("title", "contains", JsonSerializer.SerializeToElement(""))]) { HandlerId = "chosen" }] }; return true; });
        Assert.Equal("chosen", Assert.Single(Store().Read(s => s.Configuration.Rules)).HandlerId);
        var document = JsonSerializer.SerializeToNode(Store().Read(s => s))!;
        File.Delete(Database); File.Delete(Database + ".installed");
        document["Configuration"]!["Rules"]![0]!.AsObject().Remove("HandlerId"); File.WriteAllText(FilePath, document.ToJsonString());
        Assert.Equal("default", Assert.Single(Store().Read(s => s.Configuration.Rules)).HandlerId);
        Assert.Equal(receipt, Assert.Single(Store().Read(s => s.Submitted["old-rule"])));
    }
    [Theory] [InlineData(null)] [InlineData("")] [InlineData("../handler")] [InlineData("handler\nother")]
    public void InvalidHandlerSelectionCannotOverwriteSavedConfiguration(string? handler) {
        Seed(); var before = File.ReadAllBytes(FilePath);
        Assert.Throws<InvalidOperationException>(() => Store().Write(s => { s.Configuration = s.Configuration with { Rules = [new("r", "Rule", false, "all", [new("title", "contains", JsonSerializer.SerializeToElement(""))]) { HandlerId = handler! }] }; return true; }));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
