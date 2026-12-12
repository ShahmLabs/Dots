using static Store;

sealed class Agent : IDisposable
{
    readonly Settings cfg;
    readonly string root;
    readonly Store db;
    readonly Broker broker;
    readonly Func<Context> observe;
    readonly object sync = new();
    Context context;
    string gate = "", active = "", code = "", lastApp = "";
    long expires, nextHealth, nextSample, nextClean, nextReview;
    CancellationTokenSource? work;
    bool stopped, paused;
    string name = "Dot", instructions = "", model = "";
    readonly Dictionary<string, string> timelines = new();
    Item TaskItem(Entry e)
    {
        string key = e.Id + e.Status;
        if (!timelines.TryGetValue(key, out var detail)) timelines[key] = detail = db.Timeline(e.Id);
        if (timelines.Count > 256) timelines.Clear();
        var item = e.Display() with { Body = Broker.Describe(e.Body) };
        if (e.Digest.Length == 64 && e.Body.StartsWith("["))
        {
            var change = Change.Parse(e);
            item = item with { Body = $"{change.Kind} · {change.Name}\n{Broker.Describe(change.Content)}" };
        }
        return item with { Detail = detail };
    }
    public string Endpoint = "";
    public Agent(string root, Settings cfg, Func<Context> observe)
    {
        this.root = root;
        this.cfg = cfg;
        this.observe = observe;
        context = observe();
        Directory.CreateDirectory(root);
        db = new(Path.Combine(root, "dots.db"));
        stopped = db.Find("stop") != null;
        paused = db.Find("pause") != null;
        name = db.Find("name")?.Body ?? "Dot";
        instructions = db.Find("instructions")?.Body ?? "";
        broker = new(db, root, () => Refresh() == "", Send);
        foreach (var e in db.Rows("status in ('Executing','Verifying')"))
        {
            try { broker.Verify(e); } catch { db.Move(e, "Failed · inspect target"); }
        }
        foreach (var e in db.Rows("status in ('Investigating','Approved')")) db.Move(e, e.Digest.Length == 64 ? "Interrupted" : "Paused");
        nextReview = (db.Find("review")?.Created ?? Now - 540) + 600;
        Refresh();
    }
    string Refresh()
    {
        context = observe();
        gate = stopped ? "Stopped" : paused ? "Paused" : context.Gate(cfg);
        if (gate != "" && active != "") work?.Cancel();
        return gate;
    }
    string Status => gate != "" ? gate : active != "" ? "Investigating" :
        db.Scalar("select id from entries where status='Queued' and due<=$p0 limit 1", Now) != "" ? "Queued" :
        db.Scalar("select id from entries where kind='approval' limit 1") != "" ? "Awaiting approval" :
        cfg.Inference ? "Ready" : "Ready · offline tools";

    public State Handle(Request q, bool local)
    {
        lock (sync)
        {
            if (q.Text == null || q.Id == null || q.Op == null || q.Token == null || q.Digest == null ||
                q.Text.Length > 1500 || q.Id.Length > 64) throw new InvalidDataException();
            string notice = "", secret = "";
            if (!local)
            {
                if (q.Op == "pair")
                {
                    if (code == "" || expires <= Now || q.Text != code || Refresh() != "" ||
                        !System.Text.RegularExpressions.Regex.IsMatch(q.Id, @"^[a-zA-Z0-9 _-]{1,40}$"))
                        throw new UnauthorizedAccessException();
                    code = "";
                    secret = Random(32);
                    db.Add("device", "Paired", q.Id, id: Hash(secret));
                }
                else if (db.Find(Hash(q.Token)) is not { Kind: "device" }) throw new UnauthorizedAccessException();
            }
            broker.Expire();
            if (q.Op == "stop")
            {
                if (!stopped) db.Add("setting", "Stopped", "", id: "stop");
                stopped = true;
                work?.Cancel();
                foreach (var e in db.Rows("kind in ('task','approval','schedule') and status in ('Queued','Paused','Investigating','Pending','Recurring','Suspended','Approved')")) db.Move(e, "Cancelled");
                code = "";
                Refresh();
            }
            else if (q.Op == "pause" && !paused && !stopped)
            {
                db.Add("setting", "Paused", "", id: "pause");
                paused = true;
                Refresh();
            }
            else if (q.Op == "resume" && paused && !stopped)
            {
                db.Remove(db.Find("pause")!);
                paused = false;
                Refresh();
            }
            else if (local && q.Op == "resume" && db.Find("stop") is Entry stop)
            {
                db.Remove(stop);
                stopped = false;
                Refresh();
            }
            else if (local && q.Op == "revoke" && db.Find(q.Id) is { Kind: "device" } device) db.Remove(device);
            else if (q.Op is not ("state" or "pair"))
            {
                if (Refresh() != "") notice = "Paused · " + gate;
                else if (q.Op == "code" && local)
                {
                    if (Endpoint == "") notice = "Remote access is disabled in settings.";
                    else { code = Random(8); expires = Now + 120; secret = Endpoint + " " + code; }
                }
                else if (q.Op == "profile" && System.Text.RegularExpressions.Regex.IsMatch(q.Id, @"^[\p{L}\p{N} _-]{1,24}$")
                    && q.Id.Trim() != "" && q.Id.Trim() != "You" && !Tools.Sensitive(q.Text + " " + q.Id))
                {
                    db.Atomic(() =>
                    {
                        foreach (var old in db.Rows("id in ('name','instructions')")) db.Remove(old);
                        db.Add("setting", "Name", q.Id.Trim(), id: "name");
                        db.Add("setting", "Instructions", q.Text, id: "instructions");
                    });
                    name = q.Id.Trim();
                    instructions = q.Text;
                    notice = "Profile saved.";
                }
                else if (q.Op == "backup" && local)
                {
                    string file = Path.Combine(root, $"backup-{Now}.db");
                    db.Backup(file);
                    notice = "Saved " + file;
                }
                else if (q.Op is "approve" or "deny")
                {
                    notice = broker.Decide(q);
                    if (notice is "Change verified." or "Scheduled." or "Remembered." or "Denied. No action taken.") db.Add("chat", name, notice);
                }
                else if (q.Op is "toggle" or "cancel" && db.Find(q.Id) is { Kind: "task" or "schedule", Status: "Paused" or "Queued" or "Investigating" or "Recurring" or "Suspended" } job && (q.Op == "cancel" || job.Kind == "schedule"))
                {
                    if (job.Id == active) work?.Cancel();
                    if (job.Kind == "schedule")
                        foreach (var linked in db.Rows("kind='task' and digest=$p0 and status in ('Queued','Investigating','Paused')", job.Id))
                        {
                            if (linked.Id == active) work?.Cancel();
                            db.Move(linked, "Cancelled");
                        }
                    if (q.Op == "cancel") db.Move(job, "Cancelled");
                    else if (job.Status == "Suspended")
                    {
                        db.Move(job, "Recurring", kind: "schedule");
                        db.Run("update entries set due=$p1 where id=$p0", job.Id, Now + 60 * int.Parse(job.Digest));
                    }
                    else db.Move(job, "Suspended", kind: "schedule");
                }
                else if (q.Op is "forget" or "edit" && db.Find(q.Id) is { Kind: "memory" } m)
                {
                    if (q.Op == "edit" && (Tools.Sensitive(q.Text) || string.IsNullOrWhiteSpace(q.Text))) notice = "Invalid memory.";
                    else db.Atomic(() => { db.Remove(m); if (q.Op == "edit") db.Add("memory", "User", q.Text); });
                }
                else if (q.Op == "send") notice = Send(q.Text.Trim());
                else notice = "Action unavailable.";
            }
            return new(Status, db.Recent("chat").Reverse().ToArray(), db.Rows("kind='task' order by rowid desc limit 40").Select(TaskItem).ToArray(),
                db.Rows("kind='approval' order by rowid").Select(broker.Preview).ToArray(), db.Recent("memory", 100),
                local ? db.Recent("device") : [], notice, secret, context.Quiet || gate != "", name, instructions, model,
                db.Rows("kind='schedule' or (status='Queued' and due>$p0) order by due", Now)
                    .Select(e => new Item(e.Id, (e.Status == "Suspended" ? "Paused" : e.Status == "Recurring" ? $"Every {e.Digest} min" : "Once") + " · " +
                        DateTimeOffset.FromUnixTimeSeconds(e.Due).LocalDateTime.ToString("g"), Broker.Describe(e.Body))).ToArray());
        }
    }

    const string Help = """
        /health   /processes   /inspect PID   /services   /windows   /focus PID
        /remember text   /note name text   /undo operation-id
        /skill name /health   /run name   /in minutes /health
        /every minutes /health   /in minutes reminder text
        /help   ·   Use Approvals to review proposed changes.
        """;
    string Send(string text)
    {
        if (text == "" || Tools.Sensitive(text)) return "Empty or sensitive text refused. Keep secrets out of chat.";
        var v = text.Split(' ', 2);
        string arg = v.Length == 2 ? v[1].Trim() : "";
        switch (v[0])
        {
            case "/help": db.Add("chat", "Dots", Help); return "";
            case "/remember":
                if (arg == "") return "Include a fact to remember.";
                if (db.Rows("kind='memory'").Length >= 100) return "Memory is full. Remove an entry first.";
                if (!db.Rows("kind='memory'").Any(e => e.Body == arg)) db.Add("memory", "User", arg);
                return "Remembered.";
            case "/note": return broker.Propose("Note", arg);
            case "/undo": return broker.Undo(arg);
            case "/skill": return broker.Propose("Skill", arg);
            case "/run":
                text = broker.Skill(arg) ?? "";
                if (text == "") return "No approved skill with that name.";
                break;
            case "/watch":
            case "/every":
            case "/in":
                var parts = arg.Split(' ', 2);
                if (parts.Length != 2 || !int.TryParse(parts[0], out int minutes) || minutes is < 1 or > 1440 || parts[1].Trim() == "" || (parts[1].StartsWith('/') && !Broker.ValidSkill(parts[1])))
                    return "Use /in 15 /health, /processes or /services.";
                if (parts[1].StartsWith("reminder ", StringComparison.OrdinalIgnoreCase)) parts[1] = parts[1][9..];
                if (string.IsNullOrWhiteSpace(parts[1])) return "Include the reminder text.";
                var action = v[0] == "/watch" ? "Watch · " + parts[1] : Broker.ValidSkill(parts[1]) ? parts[1] : "Reminder · " + parts[1];
                if (v[0] == "/in") return Queue(action, Now + minutes * 60);
                var schedules = db.Rows("kind='schedule'");
                if (schedules.Length >= 12 || schedules.Any(x => x.Body == action && x.Digest == minutes.ToString())) return "Duplicate or full schedule.";
                db.Add("schedule", "Recurring", action, v[0] == "/watch" ? Now : Now + minutes * 60, minutes.ToString());
                return "Scheduled.";
            case "/discord":
            case "/research": return broker.Suggest(text);
            case "/focus": return broker.Focus(arg);
            case "/inspect":
                if (!int.TryParse(arg, out int pid) || pid <= 0) return "Use /inspect PID.";
                break;
            default:
                if (text.StartsWith('/') && text != "/windows" && !Broker.ValidSkill(text)) return "Unknown command. Use /help.";
                break;
        }
        return Queue(text, Now);
    }
    string Queue(string text, long due)
    {
        var pending = db.Rows("kind='task' and status in ('Queued','Investigating','Paused')");
        if (pending.Length >= 16) return "Queue full.";
        if (pending.Any(x => x.Body == text && Math.Abs(x.Due - due) < 60)) return "Already queued.";
        db.Atomic(() => { if (due <= Now) db.Add("chat", "You", text); db.Add("task", "Queued", text, due); });
        return due > Now ? "Scheduled." : "";
    }
    void Observe()
    {
        if (Now >= nextClean)
        {
            db.Run("delete from entries where kind in ('chat','task','sample') and status not in ('Queued','Paused','Investigating') and (kind='sample' or length(digest)<>64) and created<$p0",
                Now - 86400L * Math.Clamp(cfg.RetentionDays, 1, 3650));
            nextClean = Now + 3600;
        }
        if (Now >= nextHealth)
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.AvailableFreeSpace < d.TotalSize / 20))
            {
                string id = "disk-" + d.Name + DateTime.Today.ToString("yyyyMMdd");
                if (db.Find(id) != null) continue;
                db.Add("task", "Finding", $"{d.Name} below 5% free", id: id);
                db.Add("chat", "Alert", $"{d.Name} has {d.AvailableFreeSpace >> 20} MiB free. Review disk usage?");
            }
            nextHealth = Now + 300;
        }
        if (!cfg.ObserveApps || Now < nextSample || context.App == "" || context.Idle > 180) return;
        nextSample = Now + 60;
        string slot = Hash(context.App + ":" + DateTime.Now.Hour);
        if (slot == lastApp) return;
        lastApp = slot;
        var key = slot + DateTime.Today.ToString("yyyyMMdd");
        if (db.Find(key) != null) return;
        db.Add("sample", "Observed", context.App, digest: slot, id: key);
        if (db.Scalar("select count(*) from entries where kind='sample' and digest=$p0", slot) == "3" &&
            !Tools.Sensitive(context.App)) db.Add("chat", "Suggestion", $"You used {context.App} around {DateTime.Now.Hour}:00 on three days. Save this routine?");
    }
    public void Tick()
    {
        lock (sync)
        {
            broker.Expire();
            if (Refresh() != "") return;
            Observe();
            if (cfg.Proactive && Now >= nextReview && active == "" && db.Scalar("select id from entries where status in ('Queued','Paused') and kind='task' and due<=$p0", Now) == "")
            {
                nextReview = Now + 600;
                db.Add("task", "Queued", "Review desktop and homelab health", Now, "review");
            }
            foreach (var schedule in db.Rows("kind='schedule' and status='Recurring' and due<=$p0", Now))
            {
                db.Atomic(() =>
                {
                    db.Run("update entries set due=$p1 where id=$p0", schedule.Id, Now + 60 * int.Parse(schedule.Digest));
                    if (db.Scalar("select id from entries where status in ('Queued','Paused','Investigating') and digest=$p0", schedule.Id) == "")
                        db.Add("task", "Queued", schedule.Body, Now, schedule.Id);
                });
            }
            if (active != "") return;
            var job = db.Rows("kind='task' and (status='Approved' or (status in ('Queued','Paused') and due<=$p0)) order by status='Approved' desc,due limit 1", Now).FirstOrDefault();
            if (job == null) return;
            if (job.Status == "Approved" ? Now >= job.Due : Now - job.Due > 86400) { db.Move(job, "Expired"); return; }
            active = job.Id;
            work = new(TimeSpan.FromSeconds(70));
            db.Move(job, "Investigating");
            string memory = db.Recall(job.Body);
            var history = db.Recent("chat", 9).Skip(1).Where(i => !Tools.Sensitive(i.Body)).Reverse().ToArray();
            var snapshot = context;
            _ = Task.Run(() => Execute(job, memory, history, snapshot, work.Token));
        }
    }
    async Task Execute(Entry job, string memory, Item[] history, Context snapshot, CancellationToken ct)
    {
        string answer, status = "Completed", suggestion = "";
        bool review = job.Digest == "review";
        bool watch = job.Body.StartsWith("Watch · ") && job.Digest.Length == 16;
        void Selected(string selected) { lock (sync) model = selected; }
        try
        {
            ct.ThrowIfCancellationRequested();
            answer = job.Body switch
            {
                _ when job.Status == "Approved" => Change.Parse(job) switch
                {
                    { Kind: "Research" } query => await Research.Search(query.Content, ct),
                    { Kind: "Discord" } action => await Discord.Run(root, action, job.Id, ct),
                    _ => throw new InvalidDataException()
                },
                _ when review => Tools.Findings(await Tools.Services(cfg, ct)),
                _ when watch => await Tools.Ask(cfg, job.Body[8..], memory, [], name, instructions, snapshot, Selected, _ => { }, ct, true),
                "/health" => Tools.Health(snapshot),
                "/processes" => Tools.Processes(),
                "/windows" => Tools.Windows(),
                "/services" => await Tools.Services(cfg, ct),
                _ when job.Body.StartsWith("/inspect ") => await Tools.Inspect(int.Parse(job.Body[9..]), ct),
                _ when job.Body.StartsWith("Reminder · ") => job.Body,
                _ => await Tools.Ask(cfg, job.Body, memory, history, name, instructions, snapshot,
                    Selected, command => suggestion = command, ct)
            };
            if (answer.StartsWith("AWAC unavailable") || answer.StartsWith("Inference is off")) status = "Unavailable";
        }
        catch (Exception) { answer = job.Status == "Approved" ? "I couldn't confirm the external request. Check its destination before retrying." : "I couldn't complete the check. Please try again."; status = "Failed"; }
        lock (sync)
        {
            if (db.Find(job.Id)?.Status == "Investigating")
            {
                if (Refresh() != "" && job.Status != "Approved") db.Move(job, "Paused");
                else db.Atomic(() =>
                {
                    if (suggestion != "" && !ct.IsCancellationRequested && status == "Completed") answer = broker.Suggest(suggestion);
                    if (review || watch)
                    {
                        string key = review ? "review" : "watch-" + job.Digest;
                        var previous = db.Find(key);
                        if (previous != null) db.Remove(previous);
                        db.Add("observation", "Observed", answer, id: key);
                        if (answer == previous?.Body || (watch && answer == "QUIET")) answer = "";
                        else if (review && answer == "" && previous != null && previous.Body != "") answer = "The local services that needed attention are responding normally again.";
                        else if (review && answer != "") answer = "I found a change in your homelab.\n" + answer;
                    }
                    db.Move(job, status);
                    if (answer != "") db.Add("chat", name, answer);
                });
            }
            active = "";
            work?.Dispose();
            work = null;
        }
    }
    public void Dispose() { lock (sync) { work?.Cancel(); db.Dispose(); } }
}
