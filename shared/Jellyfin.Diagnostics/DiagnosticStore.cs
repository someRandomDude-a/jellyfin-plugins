using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace Jellyfin.Diagnostics;

public sealed record DiagnosticRecord(string Id,string Source,string Level,string Code,string Operation,DateTimeOffset CreatedAt,string? ExceptionType=null,string? Frames=null)
{
    public int? StatusCode { get; init; }
    public string? PluginVersion { get; init; }
    public bool IsFailure { get; init; }
}
public sealed record DiagnosticSettings(long Revision,string MinimumLevel);
public sealed class DiagnosticStorageException(string message,bool retryable=false):IOException(message) { public bool Retryable { get; }=retryable; }

// This writer owns only its separate diagnostics database, never Jellyfin or
// another plugin's identity, claims, delivery or removal records.
public sealed class DiagnosticStore(string directory)
{
    public static readonly string[] Levels=["debug","info","warning","error","critical"];
    private static readonly string[] Sources=["account-hub","notifications","discord-bridge","private-syncplay","deletion-queue","automatic-deletion-requests"];
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static string RetentionCutoff() => DateTimeOffset.UtcNow.AddDays(-90).ToString("O");
    // Independent budgets prevent noisy debug events from evicting failures or
    // another plugin's records. SQLite reuses freed pages on subsequent inserts.
    private static int Capacity(string level) => level switch {
        "debug" => 64, "info" => 128, "warning" => 512, "error" => 768, "critical" => 128,
        _ => throw new ArgumentException("Unknown diagnostic level")
    };
    private static void Trim(SqliteCommand command, string source, string level)
    {
        command.Parameters.Clear();
        command.CommandText = """
            DELETE FROM diagnostics WHERE rowid IN (
                SELECT rowid FROM diagnostics WHERE source=$source AND level=$level
                ORDER BY created DESC,rowid DESC LIMIT -1 OFFSET $capacity
            )
            """;
        command.Parameters.AddWithValue("$source",source);
        command.Parameters.AddWithValue("$level",level);
        command.Parameters.AddWithValue("$capacity",Capacity(level));
        command.ExecuteNonQuery();
    }
    public void Maintain()
    {
        using var access = Enter();
        if (!File.Exists(Path.Combine(directory,"diagnostics.db")) && !File.Exists(Path.Combine(directory,"diagnostics.installed"))) return;
        using var db = Open(access);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT source,level,count(*),min(created) FROM diagnostics GROUP BY source,level";
        var cutoff = RetentionCutoff();
        var overflow = new List<(string Source,string Level)>();
        var expired = false;
        using (var rows = command.ExecuteReader())
            while (rows.Read()) {
                if (rows.GetInt64(2) > Capacity(rows.GetString(1))) overflow.Add((rows.GetString(0),rows.GetString(1)));
                expired |= string.CompareOrdinal(rows.GetString(3),cutoff) < 0;
            }
        if (expired || overflow.Count != 0) {
            using var tx = db.BeginTransaction();
            command.Transaction = tx;
            if (expired) {
                command.CommandText = "DELETE FROM diagnostics WHERE created < $cutoff";
                command.Parameters.AddWithValue("$cutoff",cutoff);
                command.ExecuteNonQuery();
            }
            foreach (var bucket in overflow) Trim(command,bucket.Source,bucket.Level);
            tx.Commit();
            command.Transaction = null;
        }
        // Only compact substantially oversized, mostly empty legacy files.
        command.CommandText = "SELECT freelist_count > page_count/2 AND freelist_count*page_size >= 4194304 FROM pragma_freelist_count,pragma_page_count,pragma_page_size";
        if (Convert.ToInt32(command.ExecuteScalar()) == 1) {
            command.CommandText = "VACUUM";
            command.ExecuteNonQuery();
        }
    }
    public static string Code(string? code)=>code is {Length:>0 and <=100}&&code.All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-' or '.')?code:"request_failed";
    public static bool IsContention(Exception error)=>error is DiagnosticStorageException{Retryable:true}||error is SqliteException{SqliteErrorCode:5 or 6};
    // Independent plugin/load-context instances coordinate the complete local
    // operation, not two competing initialization/append transactions. SQLite
    // still owns cross-process integrity. One five-second contention budget is
    // shared by the mutex and subsequent database waits; no retry loop is added.
    private sealed class Access(Mutex mutex,Stopwatch elapsed):IDisposable {
        public int TimeoutSeconds(){var remaining=5-elapsed.Elapsed.TotalSeconds;if(remaining<1)throw new DiagnosticStorageException("Diagnostics contention budget exhausted; no history was reset. Retry a read after the current operation finishes",true);return (int)Math.Floor(remaining);}
        public void Dispose(){try{mutex.ReleaseMutex();}finally{mutex.Dispose();}}
    }
    private Access Enter(){
        var path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));if(OperatingSystem.IsWindows())path=path.ToUpperInvariant();
        var mutex=new Mutex(false,"JellyfinSuite.Diagnostics."+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path))));var elapsed=Stopwatch.StartNew();
        try{try{if(!mutex.WaitOne(TimeSpan.FromSeconds(5)))throw new DiagnosticStorageException("Diagnostics contention budget exhausted; no history was reset. Retry a read after the current operation finishes",true);}catch(AbandonedMutexException){/* The mutex is owned; SQLite performs its normal transaction recovery. */}return new Access(mutex,elapsed);}catch{mutex.Dispose();throw;}
    }
    private SqliteConnection Open(Access access){
        Directory.CreateDirectory(directory);var file=Path.Combine(directory,"diagnostics.db");var marker=Path.Combine(directory,"diagnostics.installed");
        var established=File.Exists(marker);
        if(established&&!File.Exists(file))throw new DiagnosticStorageException("Original diagnostics database missing; restore the original stopped diagnostics database");
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Mode=established?SqliteOpenMode.ReadWrite:SqliteOpenMode.ReadWriteCreate,DefaultTimeout=access.TimeoutSeconds(),Pooling=false}.ToString());
        try{db.Open();using var transaction=established?null:db.BeginTransaction(deferred:false);using var command=db.CreateCommand();command.Transaction=transaction;command.CommandText="PRAGMA user_version";var version=Convert.ToInt32(command.ExecuteScalar());if(version is not (0 or 1))throw new DiagnosticStorageException("Unknown diagnostics schema; use a compatible plugin or restore the original stopped diagnostics database");
            if(established&&version==0)throw new DiagnosticStorageException("Original diagnostics schema missing; restore the original stopped diagnostics database. Do not reset retained history");
            if(version==0){command.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";if(Convert.ToInt32(command.ExecuteScalar())!=0)throw new DiagnosticStorageException("Unknown diagnostics schema; preserve the original stopped diagnostics database");
                command.CommandText="CREATE TABLE IF NOT EXISTS diagnostics(id TEXT PRIMARY KEY,source TEXT NOT NULL,level TEXT NOT NULL,code TEXT NOT NULL,operation TEXT NOT NULL,created TEXT NOT NULL,json TEXT NOT NULL);CREATE INDEX IF NOT EXISTS diagnostics_created ON diagnostics(created);CREATE TABLE IF NOT EXISTS diagnostics_settings(id INTEGER PRIMARY KEY CHECK(id=1),revision INTEGER NOT NULL,minimum_level TEXT NOT NULL);INSERT OR IGNORE INTO diagnostics_settings VALUES(1,1,'info');PRAGMA user_version=1;";command.ExecuteNonQuery();}
            transaction?.Commit();if(!established){try{using var identity=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.Read);identity.WriteByte((byte)'1');}catch(IOException)when(File.Exists(marker)){}}return db;
        }catch{db.Dispose();throw;}
    }
    public string Record(DiagnosticRecord value){
        if(!Guid.TryParseExact(value.Id,"D",out _)||!Sources.Contains(value.Source)||!Levels.Contains(value.Level))throw new ArgumentException();
        var safe=value with{Code=Code(value.Code),Operation=Clean(value.Operation,300),ExceptionType=value.ExceptionType is null?null:Clean(value.ExceptionType,200),Frames=value.Frames is null?null:Clean(value.Frames,4096),StatusCode=value.StatusCode is >=100 and <=599?value.StatusCode:null,PluginVersion=value.PluginVersion is {} version&&version.Length<=50&&version.All(c=>char.IsAsciiDigit(c)||c=='.')?version:null};
        using var access=Enter();using var db=Open(access);db.DefaultTimeout=access.TimeoutSeconds();using var command=db.CreateCommand();command.CommandText="SELECT minimum_level FROM diagnostics_settings WHERE id=1";var minimum=(string)command.ExecuteScalar()!;
        if(!Levels.Contains(minimum))throw new DiagnosticStorageException("Invalid diagnostic recording settings; restore the original stopped diagnostics database");
        if(value.IsFailure||Array.IndexOf(Levels,value.Level)>=Array.IndexOf(Levels,minimum))
        {
            using var tx=db.BeginTransaction(deferred:false);command.Transaction=tx;
            command.CommandText="INSERT OR IGNORE INTO diagnostics VALUES($id,$source,$level,$code,$operation,$created,$json)";
            command.Parameters.AddWithValue("$id",value.Id);command.Parameters.AddWithValue("$source",value.Source);
            command.Parameters.AddWithValue("$level",value.Level);command.Parameters.AddWithValue("$code",safe.Code);
            command.Parameters.AddWithValue("$operation",safe.Operation);command.Parameters.AddWithValue("$created",value.CreatedAt.ToUniversalTime().ToString("O"));
            var payload=JsonSerializer.Serialize(safe,Json);
            // Escaped stack frames can be much larger than their character count.
            if (Encoding.UTF8.GetByteCount(payload)>8192) payload=JsonSerializer.Serialize(safe with { Frames=null },Json);
            command.Parameters.AddWithValue("$json",payload);
            if (command.ExecuteNonQuery() == 0) return value.Id;
            command.Parameters.Clear();
            command.CommandText="DELETE FROM diagnostics WHERE created < $cutoff";
            command.Parameters.AddWithValue("$cutoff", RetentionCutoff());
            command.ExecuteNonQuery();
            Trim(command,value.Source,value.Level);
            tx.Commit();
        }
        return value.Id;
    }
    private static string Clean(string value,int length)=>new(value.Where(c=>!char.IsControl(c)||c=='\n').Take(length).ToArray());
    public DiagnosticRecord[] Search(string id,string source,string level,int skip)
    {
        using var access=Enter();using var db=Open(access);db.DefaultTimeout=access.TimeoutSeconds();using var command=db.CreateCommand();
        // A concrete ID can use the primary key even when other filters apply.
        command.CommandText = "SELECT json FROM diagnostics WHERE created >= $cutoff";
        command.Parameters.AddWithValue("$cutoff", RetentionCutoff());
        if (id != "") { command.CommandText += " AND id=$id"; command.Parameters.AddWithValue("$id",id); }
        if (source != "") { command.CommandText += " AND source=$source"; command.Parameters.AddWithValue("$source",source); }
        if (level != "") { command.CommandText += " AND level=$level"; command.Parameters.AddWithValue("$level",level); }
        command.CommandText += " ORDER BY created DESC,id DESC LIMIT 100 OFFSET $skip";
        command.Parameters.AddWithValue("$skip",skip);
        using var rows=command.ExecuteReader();var result=new List<DiagnosticRecord>();
        while(rows.Read())result.Add(JsonSerializer.Deserialize<DiagnosticRecord>(rows.GetString(0),Json)!);
        return result.ToArray();
    }
    public DiagnosticSettings Settings(){using var access=Enter();using var db=Open(access);db.DefaultTimeout=access.TimeoutSeconds();using var command=db.CreateCommand();command.CommandText="SELECT revision,minimum_level FROM diagnostics_settings WHERE id=1";using var rows=command.ExecuteReader();if(!rows.Read()||rows.GetInt64(0)<1||!Levels.Contains(rows.GetString(1)))throw new DiagnosticStorageException("Invalid diagnostics settings; restore the original stopped diagnostics database");return new(rows.GetInt64(0),rows.GetString(1));}
    public bool Configure(long revision,string level){if(!Levels.Contains(level))throw new ArgumentException();using var access=Enter();using var db=Open(access);db.DefaultTimeout=access.TimeoutSeconds();using var command=db.CreateCommand();command.CommandText="UPDATE diagnostics_settings SET revision=revision+1,minimum_level=$level WHERE id=1 AND revision=$revision";command.Parameters.AddWithValue("$level",level);command.Parameters.AddWithValue("$revision",revision);return command.ExecuteNonQuery()==1;}
    public void Clear(Guid[] ids){if(ids.Length is <1 or >100||ids.Contains(Guid.Empty))throw new ArgumentException();using var access=Enter();using var db=Open(access);db.DefaultTimeout=access.TimeoutSeconds();using var tx=db.BeginTransaction();using var command=db.CreateCommand();command.Transaction=tx;command.CommandText="DELETE FROM diagnostics WHERE id=$id";var parameter=command.Parameters.Add("$id",SqliteType.Text);foreach(var id in ids){parameter.Value=id.ToString("D");command.ExecuteNonQuery();}tx.Commit();}
}
