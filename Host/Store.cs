using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

record Entry(string Id, string Kind, string Status, string Body, long Created, long Due, string Digest)
{
    public Item Display() => new(Id, $"{Status}   {DateTimeOffset.FromUnixTimeSeconds(Created).LocalDateTime:g}", Body, Digest);
}

sealed class Store : IDisposable
{
    readonly SqliteConnection db;
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string Random(int size = 16) => Convert.ToHexString(RandomNumberGenerator.GetBytes(size));
    static string Seal(string text) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser));
    static string Open(string text) => Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text), null, DataProtectionScope.CurrentUser));

    public Store(string path)
    {
        db = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        if (Scalar("pragma quick_check") != "ok") throw new InvalidDataException("State check failed");
        Run("""
            pragma journal_mode=WAL;
            pragma synchronous=FULL;
            create table if not exists entries(
                id text primary key, kind text, status text, body text, created integer, due integer, digest text);
            create index if not exists entries_by_kind on entries(kind,created);
            create table if not exists receipts(ts integer, id text, outcome text, chain text);
            create virtual table if not exists terms using fts5(id unindexed, words);
            create table if not exists messages(id text primary key, job text unique, parent text, reaction text default '', receipt text default 'Received');
            pragma user_version=2;
            """);
    }
    SqliteCommand Command(string sql, params object[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$p" + i, args[i]);
        return cmd;
    }
    public void Run(string sql, params object[] args)
    {
        using var cmd = Command(sql, args);
        cmd.ExecuteNonQuery();
    }
    public string Scalar(string sql, params object[] args)
    {
        using var cmd = Command(sql, args);
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }
    bool inTransaction;
    public void Atomic(Action action)
    {
        if (inTransaction) { action(); return; }
        using var tx = db.BeginTransaction();
        inTransaction = true;
        try { action(); tx.Commit(); }
        finally { inTransaction = false; }
    }
    public Entry[] Rows(string condition, params object[] args)
    {
        using var cmd = Command("select * from entries where " + condition, args);
        using var r = cmd.ExecuteReader();
        var result = new List<Entry>();
        while (r.Read()) result.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), Open(r.GetString(3)),
            r.GetInt64(4), r.GetInt64(5), r.GetString(6)));
        return result.ToArray();
    }
    public Entry? Find(string id) => Rows("id=$p0", id).SingleOrDefault();
    public Item[] Recent(string kind, int count = 40) =>
        Rows("kind=$p0 order by rowid desc limit $p1", kind, count).Select(x => x.Display()).ToArray();

    public void RecordMessage(string job, string text, string parent, string name)
    {
        var id = Add("chat", "You", text);
        Run("insert into messages(id,job,parent) values($p0,$p1,$p2)", id, job, parent);
        if (!text.StartsWith('/')) Add("chat", name, Tools.Acknowledge(text), digest: "ack");
    }
    public string Quote(string job)
    {
        string id = Scalar("select parent from messages where job=$p0", job);
        if (id == "" || Find(id) is not { Kind: "chat" } original) return "";
        return original.Body[..Math.Min(4000, original.Body.Length)];
    }
    public Item[] Chat(string before = "")
    {
        const string page = "kind='chat' and ($p0='' or rowid < (select rowid from entries where kind='chat' and id=$p0)) order by rowid desc limit 40";
        var entries = Rows(page, before).Reverse().ToArray();
        var meta = new Dictionary<string, (string Receipt, string Reaction, string Parent)>();
        using (var cmd = Command("select id,receipt,reaction,parent from messages where id in (select id from entries where " + page + ")", before))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) meta[reader.GetString(0)] = (reader.GetString(1), reader.GetString(2), reader.GetString(3));
        long previous = 0;
        return entries.Select(e =>
        {
            var m = meta.GetValueOrDefault(e.Id);
            string quote = "";
            if (!string.IsNullOrEmpty(m.Parent) && Find(m.Parent) is { Kind: "chat" } parent) quote = parent.Display().Preview;
            string stamp = e.Created - previous >= 900 ? DateTimeOffset.FromUnixTimeSeconds(e.Created).LocalDateTime.ToString("MMM d  h:mm tt") : "";
            previous = e.Created;
            return e.Display() with { Receipt = m.Receipt ?? "", Reaction = m.Reaction ?? "", Quote = quote, Stamp = stamp, Parent = m.Parent ?? "" };
        }).ToArray();
    }
    static IEnumerable<string> Words(string text) => Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]{2,}")
        .Select(m => Hash(m.Value)).Distinct().Take(128);
    public string Recall(string query, string scope = "")
    {
        string match = string.Join(" OR ", Words(query).Take(16));
        if (match == "") return "";
        return string.Join("\n", Rows("kind='memory' and id in (select id from terms where terms match $p0 and ($p1='' or id in (select id from entries where digest=$p1)) order by rank limit 4)", match, scope)
            .Select(x => x.Body));
    }
    public string Add(string kind, string status, string body, long due = 0, string digest = "", string? id = null)
    {
        id ??= Random(8);
        Run("insert into entries values($p0,$p1,$p2,$p3,$p4,$p5,$p6)", id, kind, status, Seal(body), Now, due, digest);
        if (kind == "memory" && !digest.StartsWith("style:")) Run("insert into terms values($p0,$p1)", id, string.Join(" ", Words(body)));
        if (kind is "task" or "approval" or "device") Audit(id, status + " " + digest);
        return id;
    }
    public void Remove(Entry entry)
    {
        if (entry.Kind == "memory") Run("delete from terms where id=$p0", entry.Id);
        Run("delete from entries where id=$p0", entry.Id);
        Audit(entry.Id, "Removed " + entry.Kind);
    }
    public void Move(Entry e, string status, string? body = null, string kind = "task")
    {
        Run("update entries set status=$p1,body=$p2,kind=$p3 where id=$p0", e.Id, status, Seal(body ?? e.Body), kind);
        if (kind == "task" && status is "Completed" or "Cancelled" or "Failed" or "Resource limit" or "Unavailable" or "Expired" or "Investigating")
            Run("update messages set receipt=$p1 where job=$p0", e.Id, status switch { "Investigating" => "Read", "Completed" => "Responded", _ => status });
        Audit(e.Id, status);
    }
    public void Audit(string id, string action)
    {
        long now = Now;
        var prev = Scalar("select chain from receipts order by rowid desc limit 1");
        Run("insert into receipts values($p0,$p1,$p2,$p3)", now, id, action, Hash($"{prev}|{now}|{id}|{action}"));
    }
    public string Timeline(string id)
    {
        using var cmd = Command("select ts,outcome from receipts where id=$p0 order by rowid desc limit 12", id);
        using var r = cmd.ExecuteReader();
        var events = new List<string>();
        while (r.Read()) events.Add($"{DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0)).LocalDateTime:T}   {r.GetString(1).Split(' ')[0]}");
        events.Reverse();
        return string.Join("\n", events);
    }
    public void Backup(string file)
    {
        using var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        copy.Open();
        db.BackupDatabase(copy);
        using var sanitize = copy.CreateCommand();
        sanitize.CommandText = """
            begin;
            delete from entries where kind in ('device','plan','sample');
            update entries set kind='task',status='Cancelled on restore'
                where kind in ('approval','schedule') or (kind='task' and status in ('Queued','Paused','Investigating','Executing','Verifying','Approved'));
            commit;
            """;
        sanitize.ExecuteNonQuery();
    }
    public void Dispose() => db.Dispose();
}
