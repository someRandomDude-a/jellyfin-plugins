using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccountHub.Api;
using AccountHub.Notifications;
using Jellyfin.Plugin.Notifications;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

const string PublishedDigest = "d052af98816f6b21b06b1798709dfd7ade6cea8566b3e2d7d0fbc1b8b0050b2c";
string[] modes = ["pending","failed","delivering","sent","dead-transient","dead-denied","manual-retry","legacy-staged","legacy-cutover","legacy-retired"];
string[] binaries = ["AccountHub.Api.dll","AccountHub.Notifications.dll","Jellyfin.Plugin.Notifications.dll","DiscordBridge.Api.dll","Jellyfin.LibraryNotifications.dll","Jellyfin.Diagnostics.dll"];
var json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, WriteIndented = true };
void Require(bool value, string message) { if (!value) throw new FixtureAssertionException(message); }
string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
string KeyHash(string directory) => Hash(string.Join("\n", Directory.GetFiles(Path.Combine(directory,"keys"),"*.xml").Order().Select(File.ReadAllText)));
JsonDocument ReadJson(string path) { Require(new FileInfo(path).Length <= 16384,"Fixture metadata exceeds limit"); return JsonDocument.Parse(File.ReadAllText(path)); }
SqliteConnection Db(string path) { var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=path, Pooling=false, Mode=SqliteOpenMode.ReadWrite }.ToString()); db.Open(); return db; }
object? Sql(string path, string sql) { using var db=Db(path); using var command=db.CreateCommand(); command.CommandText=sql; return command.ExecuteScalar(); }
void Unpack(string archive, string destination)
{
    using var zip=ZipFile.OpenRead(archive);
    Require(zip.Entries.Count is > 0 and <= 64,"Archive entry bound");
    var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase); long total=0;
    foreach(var entry in zip.Entries) {
        Require(entry.FullName.Length is > 0 and <= 128 && entry.FullName.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '_' or '-'),"Unsafe archive name");
        Require(entry.FullName is not "." and not ".." && names.Add(entry.FullName),"Duplicate/invalid archive entry");
        Require(((entry.ExternalAttributes>>16)&0xF000)!=0xA000 && (entry.ExternalAttributes&(int)FileAttributes.ReparsePoint)==0,"Archive link rejected");
        total=checked(total+entry.Length); Require(entry.Length<=33554432 && total<=67108864,"Archive expansion bound");
    }
    Require(binaries.All(names.Contains),"Missing published binaries");
    Require(!Directory.Exists(destination)&&!File.Exists(destination),"Refusing extraction overwrite");
    Directory.CreateDirectory(destination);
    foreach(var name in binaries) {
        var entry=zip.Entries.Single(e=>e.FullName==name);
        using var source=entry.Open(); using var target=new FileStream(Path.Combine(destination,name),FileMode.CreateNew);
        var buffer=new byte[81920]; long written=0; int count;
        while((count=source.Read(buffer))>0) { written+=count; Require(written<=entry.Length && written<=33554432,"Archive stream bound"); target.Write(buffer,0,count); }
        Require(written==entry.Length,"Truncated archive entry");
    }
}
void Tree(string directory, ref int count)
{
    foreach(var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos()) {
        Require(++count<10000 && (entry.Attributes&FileAttributes.ReparsePoint)==0,"Fixture link/resource boundary");
        if(entry is DirectoryInfo)Tree(entry.FullName,ref count);
    }
}
// Authorization to mutate only a freshly orchestrator-owned synthetic directory.
string root, mode, scenario;
try {
    Require(args.Length==5,"Expected mode/root/ownership/scenario arguments");
    mode=args[0];root=Path.GetFullPath(args[1]);scenario=args[4];
    Require(Guid.TryParseExact(args[2],"D",out _) && modes.Contains(scenario),"Invalid fixture intent");
    // Fourth argument binds the fixed schema of the caller/child protocol.
    Require(args[3]=="v1","Unknown fixture protocol");
    for(var parent=new DirectoryInfo(root);parent is not null;parent=parent.Parent)
        Require(parent.Exists && (parent.Attributes&FileAttributes.ReparsePoint)==0,"Fixture ancestor link boundary");
    int count=0;Tree(root,ref count);
    using var owner=ReadJson(Path.Combine(root,"owner.json"));
    Require(owner.RootElement.GetProperty("version").GetInt32()==1 && owner.RootElement.GetProperty("token").GetString()==args[2],"Fixture ownership mismatch");
    Require(mode is "seed" or "crash" or "verify" or "extract" or "safety","Unknown mode");
} catch { Console.Error.WriteLine("Fixture safety/setup validation failed; no scenario executed"); return 2; }

var configs=Path.Combine(root,scenario);
var legacy=scenario.StartsWith("legacy-",StringComparison.Ordinal);
var original=Path.Combine(configs,legacy?"AccountHub":"Notifications",legacy?"account-hub.db":"notifications.db");
var manifestPath=Path.Combine(root,scenario+".json");
try {
    if(mode=="extract") {
        var archivePath=Path.Combine(root,"published.zip");
        using(var stream=File.OpenRead(archivePath))Require(Convert.ToHexStringLower(SHA256.HashData(stream))==PublishedDigest,"Immutable published digest mismatch");
        Unpack(archivePath,Path.Combine(root,"published"));return 0;
    }
    if(mode=="safety") {
        // Synthetic archives exercise guards before loading any published assembly.
        var safety=Path.Combine(root,"safety");Require(!Directory.Exists(safety),"Refusing safety fixture overwrite");Directory.CreateDirectory(safety);
        void Archive(string path, string? extra) {
            using var zip=ZipFile.Open(path,ZipArchiveMode.Create);
            foreach(var name in binaries.Concat(extra is null?[]:new[]{extra})) { using var stream=zip.CreateEntry(name).Open();stream.WriteByte(1); }
        }
        var index=0;
        foreach(var bad in new[]{"../outside.dll","C:outside.dll","sub/file.dll","sub\\file.dll","AccountHub.Api.dll"}) {
            var zip=Path.Combine(safety,(index++)+".zip");Archive(zip,bad);bool rejected=false;
            try { Unpack(zip,zip+".out"); } catch(FixtureAssertionException) { rejected=true; }
            Require(rejected&&!Directory.Exists(zip+".out"),"Unsafe archive not rejected before extraction");
        }
        var good=Path.Combine(safety,"good.zip");Archive(good,null);Unpack(good,good+".out");
        bool overwrite=false;try { Unpack(good,good+".out"); }catch(FixtureAssertionException) { overwrite=true; }
        Require(overwrite&&File.ReadAllBytes(Path.Combine(good+".out",binaries[0])).SequenceEqual(new byte[]{1}),"Extraction overwrote fixture evidence");
        foreach(var kind in new[]{"link","count","size","missing"}) {
            var zipPath=Path.Combine(safety,kind+".zip");
            using(var zip=ZipFile.Open(zipPath,ZipArchiveMode.Create)) {
                foreach(var name in binaries.Where(name=>kind!="missing"||name!=binaries[0])) { using var stream=zip.CreateEntry(name).Open();stream.WriteByte(1); }
                if(kind=="link")zip.CreateEntry("link.dll").ExternalAttributes=unchecked((int)0xA1FF0000);
                if(kind=="count")for(var i=0;i<65;i++)zip.CreateEntry("extra-"+i);
                if(kind=="size") { using var stream=zip.CreateEntry("large.dll").Open();stream.Write(new byte[33554433]); }
            }
            bool rejected=false;try { Unpack(zipPath,zipPath+".out"); }catch(FixtureAssertionException) { rejected=true; }
            Require(rejected&&!Directory.Exists(zipPath+".out"),"Archive link/count/size/completeness guard failed");
        }
        // Invalid marker/path guards are tested by the orchestrator's focused tests.
        Console.WriteLine("PASS archive traversal, duplicate and overwrite guards");return 0;
    }
    if(mode=="seed") {
        Require(!Directory.Exists(configs)&&!File.Exists(configs)&&!File.Exists(manifestPath),"Refusing scenario overwrite");
        Directory.CreateDirectory(configs);
        var load=new PublishedContext(Path.Combine(root,"published"));
        var old=load.LoadFromAssemblyPath(Path.Combine(root,"published","AccountHub.Notifications.dll"));
        var api=load.LoadFromAssemblyPath(Path.Combine(root,"published","AccountHub.Api.dll"));
        var plugin=load.LoadFromAssemblyPath(Path.Combine(root,"published","Jellyfin.Plugin.Notifications.dll"));
        Type T(string name)=>old.GetType("AccountHub.Notifications."+name,true)!;
        object Read(string name,object value)=>JsonSerializer.Deserialize(JsonSerializer.Serialize(value),T(name),json)!;
        object? Call(object target,string method,params object?[] values)=>target.GetType().GetMethods().Single(m=>m.Name==method&&m.GetParameters().Length==values.Length).Invoke(target,values);
        if(!legacy)Require((string)plugin.GetType("Jellyfin.Plugin.Notifications.NotificationsMigration",true)!.GetMethod("Initialize",[typeof(string)])!.Invoke(null,[configs])! == original,"Unexpected published database path");
        var directory=Path.GetDirectoryName(original)!;Directory.CreateDirectory(directory);
        var protection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(directory,"keys")),b=>b.SetApplicationName(legacy?"AccountHub":"Notifications"));
        var clock=new Clock();var store=Activator.CreateInstance(T("NotificationStore"),Read("NotificationOptions",new{DatabasePath=original}),protection,clock)!;
        Call(store,"ConfigurePush",0L,true,"https://example.invalid/",true);
        var privateHash=Hash((string)Call(store,"PushSettings")!.GetType().GetProperty("PrivateKey")!.GetValue(Call(store,"PushSettings"))!);
        using var ec=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);var point=ec.ExportParameters(false);
        var subscription=Read("PushSubscription",new{Endpoint="https://fcm.googleapis.com/owned-synthetic-"+scenario,P256dh=WebPush.Encode([4,..point.Q.X!,..point.Q.Y!]),Auth=WebPush.Encode(RandomNumberGenerator.GetBytes(16))});
        var user=Guid.NewGuid();var other=Guid.NewGuid();var device=(string)Call(store,"SavePush",user,subscription)!;
        var route=Read("Route",new{Id="owned",Source="*",Type="*",Channel="webhook",Destination="https://example.invalid/hook",AdminOnly=true,Secret="owned-synthetic-upgrade-secret-32-characters"});
        var routes=Array.CreateInstance(T("Route"),1);routes.SetValue(route,0);
        Call(store,"SaveSettings",Read("Settings",new{Revision=0,Routes=new[]{new{Id="owned",Source="*",Type="*",Channel="webhook",Destination="https://example.invalid/hook",AdminOnly=true,Secret="owned-synthetic-upgrade-secret-32-characters"}},NotificationDays=90}));
        var prefs=Array.CreateInstance(T("Preference"),1);prefs.SetValue(Read("Preference",new{Source="deletion-queue",Type="proposal.*",Channel="discord",Enabled=false}),0);Call(store,"Preferences",user,prefs);
        object ApiValue(object value)=>JsonSerializer.Deserialize(Contract.Serialize(value),api.GetType(value.GetType().FullName!,true)!,json)!;
        Call(store,"RegisterTypes",ApiValue(new NotificationRegistration("deletion-queue","1",[new("proposal.updated","Proposal","A proposal changes","explicit-users",new(),[])]){Grouping=new("groupId","Proposal group","groupLabel")}));
        Call(store,"SaveNotificationLayout",ApiValue(new NotificationLayoutUpdate("deletion-queue","proposal.updated",1,new(){Canvas=new(180,[new("title","title",0,0,100,50,FontFamily:"serif",FontWeight:700)])})));
        Call(store,"SaveNotificationDefaults",ApiValue(new NotificationDefaultsUpdate("deletion-queue","proposal.updated",2,new(false,false,"low"))));
        Call(store,"SaveNotificationGrouping",ApiValue(new NotificationGroupingUpdate("deletion-queue",3,false)));
        Call(store,"SetGroupingPreference",user,ApiValue(new NotificationGroupingPreference("deletion-queue",false)));
        var entry=new NotificationEvent(1,Guid.NewGuid(),"deletion-queue","proposal.updated","info","Owned historical notice","Retain original body",[user],true,clock.Now);
        var oldEntry=JsonSerializer.Deserialize(Contract.Serialize(entry),api.GetType("AccountHub.Api.NotificationEvent",true)!,json)!;
        var tupleType=typeof(ValueTuple<,,,>).MakeGenericType(typeof(Guid),typeof(bool),routes.GetType(),typeof(string));var tuple=Activator.CreateInstance(tupleType,user,true,routes,null)!;var fanout=Array.CreateInstance(tupleType,1);fanout.SetValue(tuple,0);
        var accepted=Call(store,"Accept",oldEntry,"owned-event-hash",fanout,false)!;
        var notice=(Guid)((Array)accepted.GetType().GetProperty("NotificationIds")!.GetValue(accepted)!).GetValue(0)!;
        Guid delivery;
        if(scenario=="pending")delivery=Guid.Parse((string)Sql(original,"SELECT id FROM nh_deliveries")!);
        else {
            object? claim=null;var attempts=scenario is "dead-transient" or "manual-retry"?6:1;
            for(var i=0;i<attempts;i++) {
                claim=Call(store,"Claim")!;
                if(scenario!="delivering")Call(store,"Complete",claim,Read("SendResult",new{Delivered=scenario=="sent",Retryable=legacy||scenario is "failed" or "dead-transient" or "manual-retry",Error="synthetic lost acknowledgement"}));
                clock.Now=clock.Now.AddDays(1);
            }
            delivery=(Guid)claim!.GetType().GetProperty("Id")!.GetValue(claim)!;
            if(scenario=="manual-retry")Require((bool)Call(store,"Retry",delivery)!,"Published Retry failed");
        }
        SqliteConnection.ClearAllPools();
        if(legacy)Sql(original,"CREATE TABLE fixture_unrelated_hub(value INTEGER); INSERT INTO fixture_unrelated_hub VALUES(123)");
        var manifest=new{scenario,user,other,notice,delivery,device,privateHash,keyHash=KeyHash(directory),bodyHash=Hash((string)Sql(original,"SELECT body FROM nh_deliveries")!),attempts=Sql(original,"SELECT attempts FROM nh_deliveries"),terminal=Sql(original,"SELECT terminal FROM nh_deliveries")};
        using var output=new FileStream(manifestPath,FileMode.CreateNew);JsonSerializer.Serialize(output,manifest,json);
        Console.WriteLine("SEEDED published storage: "+scenario);return 0;
    }
    using var document=ReadJson(manifestPath);var item=document.RootElement;
    Require(item.GetProperty("scenario").GetString()==scenario,"Manifest scenario mismatch");
    Require(Directory.Exists(configs)&&File.Exists(original),"Missing fixture data");
    if(mode=="crash") {
        Require(legacy,"Crash mode requires an extraction scenario");var phase=scenario["legacy-".Length..];
        var initialize=typeof(NotificationsMigration).GetMethod("Initialize",BindingFlags.NonPublic|BindingFlags.Static,null,[typeof(string),typeof(Action<string>)],null)!;
        initialize.Invoke(null,[configs,(Action<string>)(point=>{if(point==phase){Console.WriteLine("ABRUPT committed checkpoint: "+phase);Console.Out.Flush();Environment.Exit(73);}})]);
        throw new InvalidOperationException("Crash checkpoint not reached");
    }
    var path=NotificationsMigration.Initialize(configs);
    Require(path==Path.Combine(configs,"Notifications","notifications.db"),"Unexpected destination");
    var currentProtection=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(configs,"Notifications","keys")),b=>b.SetApplicationName("Notifications"));
    var currentClock=new Clock{Now=DateTimeOffset.UtcNow.AddDays(10)};
    NotificationStore Open()=>new(new(){DatabasePath=path,RequireExistingDatabase=true},currentProtection,currentClock);
    var current=Open();Require(current.Ready&&current.Healthy(),"Current store unavailable");Require(Convert.ToInt32(Sql(path,"SELECT version FROM nh_schema"))==2,"Schema did not upgrade");
    var recipient=item.GetProperty("user").GetGuid();var stranger=item.GetProperty("other").GetGuid();var deliveryId=item.GetProperty("delivery").GetGuid();
    Require(current.Inbox(recipient,0,25,null,false).Single().Id==item.GetProperty("notice").GetGuid(),"Inbox identity changed");Require(current.Inbox(stranger,0,25,null,false).Count==0,"Cross-account inbox leak");Require(!current.Preferences(recipient).Single().Enabled,"Preference lost");
    Require(current.Settings(false).Routes.Single().Secret=="owned-synthetic-upgrade-secret-32-characters","Protected route lost");Require(Hash(current.PushSettings().PrivateKey)==item.GetProperty("privateHash").GetString(),"Push key changed");Require(KeyHash(Path.GetDirectoryName(original)!)==item.GetProperty("keyHash").GetString(),"Original protection keys changed");
    Require(current.PushSettings().DefaultOn&&current.PushSettings().ConsentMessage==PushConfiguration.DefaultConsentMessage,"Historical Push defaults lost");Require(current.PushTargets(recipient).Single().Id==item.GetProperty("device").GetString(),"Subscription changed");Require(current.PushTargets(stranger).Length==0,"Cross-account Push leak");Require(current.PushJobs().Length==0,"Old Push redispatched");
    Require(Hash((string)Sql(path,"SELECT body FROM nh_deliveries")!)==item.GetProperty("bodyHash").GetString(),"Snapshot changed");
    Require(Convert.ToInt64(Sql(path,"SELECT attempts FROM nh_deliveries"))==item.GetProperty("attempts").GetInt64(),"Attempt evidence changed");
    if(item.GetProperty("terminal").ValueKind==JsonValueKind.Number)Require(Convert.ToInt64(Sql(path,"SELECT terminal FROM nh_deliveries"))==item.GetProperty("terminal").GetInt64(),"Terminal timestamp changed");
    var catalog=current.NotificationTypes();Require(catalog.Length==1&&catalog[0].Revision==4&&catalog[0].Types.Single().Defaults?.InApp==false&&catalog[0].Types.Single().Layout.Canvas?.Layers?.Single().FontFamily=="serif"&&catalog[0].Grouping?.DefaultEnabled==false&&current.GroupingPreferences(recipient).SingleOrDefault()?.Enabled==false,"Registry/layout/default/grouping lost");
    Require((current.Claim()!=null)==(scenario=="pending"),"Historical attempt became fresh dispatch");var reopened=Open();Require(!reopened.Retry(deliveryId),"Historical attempt became manually retryable");Require(reopened.Claim() is null,"Reopen repeated a claim");
    if(legacy) { Require(Convert.ToInt32(Sql(original,"SELECT value FROM fixture_unrelated_hub"))==123,"Unrelated Hub data lost");Require(Convert.ToInt32(Sql(original,"SELECT count(*) FROM nh_moved"))==1,"Source retirement missing"); }
    Console.WriteLine("VERIFIED storage preservation and non-replay: "+scenario);return 0;
} catch(Exception error) {
    // Synthetic fixtures only; do not dump protected records, keys or exception payloads.
    Console.Error.WriteLine("Scenario failed: "+scenario+" / "+mode+" ("+error.GetType().Name+")"+(error is FixtureAssertionException?": "+error.Message:""));return 1;
}

sealed class Clock : TimeProvider {
    public DateTimeOffset Now {get;set;}=DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow()=>Now;
}
sealed class FixtureAssertionException(string message) : Exception(message);
sealed class PublishedContext(string directory) : AssemblyLoadContext("published-notifications",false) {
    protected override Assembly? Load(AssemblyName name) {
        if(name.Name is "AccountHub.Notifications" or "AccountHub.Api" or "Jellyfin.Plugin.Notifications" or "DiscordBridge.Api" or "Jellyfin.LibraryNotifications" or "Jellyfin.Diagnostics")return LoadFromAssemblyPath(Path.Combine(directory,name.Name+".dll"));
        return null;
    }
}
