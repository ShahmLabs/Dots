using System.Text.Json;
using System.Text.RegularExpressions;
using static Store;

sealed partial class Agent
{
    internal string ReviewServices(string evidence)
    {
        string issues = Tools.Findings(evidence);
        var prior = db.Find("review");
        bool uncertain = issues == "" && prior is { Body.Length: > 0 } && !Tools.Recovered(prior.Body, evidence);
        if (prior != null) db.Remove(prior);
        db.Add("observation", uncertain ? "Unconfirmed" : "Observed", uncertain ? prior!.Body : issues, id: "review");
        if (uncertain)
            return prior?.Status == "Unconfirmed" ? "" : "The last check didn’t confirm recovery. I’ll keep watching.";
        if (prior?.Body == issues) return "";
        if (issues == "") return prior == null ? "" : "The affected services passed their latest checks.";

        string report = "I found a change in your homelab.\n" + issues;
        if (DeclinedSuggestion("homelab")) return report;
        string plan = Propose($"/services\n/note service-check-{Now} {{result}}", issues);
        return report + "\n\n" + plan;
    }

    bool DeclinedSuggestion(string topic) => db.Find("feedback-" + topic)?.Due > Now;

    record Plan(string[] Steps, int Index, string? Findings = null)
    {
        public string Label => $"Step {Index + 1} of {Steps.Length}";
        public string Current => Steps[Index];
    }

    static bool ReadOnlyStep(string command) => Broker.ValidSkill(command) ||
        command is "/windows" or "/outlook" || command.StartsWith("/inspect ") ||
        command.StartsWith("/app ") || command.StartsWith("/research ") || DiscordReads.Command(command) != null;

    string RunPending()
    {
        var entry = db.Find(broker.PendingId)!;
        var notice = broker.Decide(new("approve", Id: entry.Id, Digest: entry.Digest));
        if (db.Find(entry.Id)?.Kind == "approval") db.Move(entry, "Cancelled");
        return db.Find(entry.Id)?.Status == "Approved" ? "" : notice;
    }

    string QuickRequest(string command)
    {
        var notice = broker.Suggest(command);
        return broker.PendingId == "" ? notice : RunPending();
    }

    internal static bool ValidPlanStep(string s) =>
        Broker.TimedReminder(s, out _, out _, out _) || Regex.IsMatch(s, @"^/(health|processes|windows|services|discord (?:alerts|channels|read)|app [\p{L}\p{N} ._+-]{1,60}|note [\w-]{1,40} .+|remember .+|open .+|research .+|in [1-9][0-9]{0,3} reminder .+)$");

    string Propose(string commands, string? findings = null)
    {
        var steps = commands.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (steps.Length == 1) return ReadOnlyStep(steps[0]) ? QuickRequest(steps[0]) : broker.Suggest(steps[0]);
        if (steps.Length is < 2 or > 5 || commands.Length > 1400 || Tools.Sensitive(commands) ||
            steps.Any(s => !ValidPlanStep(s)))
            return "I couldn’t validate that plan. Nothing was run.";
        foreach (var step in steps)
            if (Broker.TimedReminder(step, out var id, out _, out var body) && id != "" && !broker.CanMove(id, body))
                return "That reminder is no longer pending. Nothing was run.";
        for (int i = 0; i < steps.Length; i++)
            if (steps[i].Contains("{result}") && (i == 0 || !Regex.IsMatch(steps[i], @"^/note [\w-]+ \{result\}$") ||
                !Regex.IsMatch(steps[i - 1], @"^/(health|processes|windows|services|discord |app |research )")))
                return "Only a local note can use the previous check’s result.";

        var plan = new Plan(steps, 0, findings);
        string notice = broker.Suggest(plan.Current);
        if (broker.PendingId == "") return notice;
        db.Add("plan", "Waiting", JsonSerializer.Serialize(plan), digest: broker.PendingId);
        var outline = string.Join("\n", steps.Select((s, i) => $"{i + 1}. {Broker.Describe(s)}"));
        if (findings != null) outline += " only if the problem persists.";
        if (steps.All(ReadOnlyStep))
        {
            var result = RunPending();
            return result == "" ? $"**I’ll check these in order**\n\n{outline}" : result;
        }
        return $"**Here’s my plan**\n\n{outline}\n\nOne approval covers these steps. I’ll stop if anything fails.";
    }

    Item Preview(Entry e)
    {
        var item = broker.Preview(e);
        var link = db.Rows("kind='plan' and digest=$p0", e.Id).SingleOrDefault();
        if (link == null)
        {
            if (cfg.Inference && db.Scalar("select id from entries where kind='task' and status='Completed' and digest=$p0", "question-" + e.Id) != "")
                return item with { Body = item.Body + "\n\nThe local AWAC model can summarize the results for your question." };
            return item;
        }
        var plan = JsonSerializer.Deserialize<Plan>(link.Body)!;
        var outline = string.Join("\n", plan.Steps.Select((s, i) => $"{i+1}. {Broker.Describe(s)}" +
            (s.StartsWith("/note ") && !s.EndsWith(" {result}") ? " · " + s.Split(' ', 3)[2] : "")));
        if (plan.Findings != null) outline += " only if the problem persists.";
        return item with { Title = $"Approve full plan · {plan.Steps.Length} steps",
            Digest = Hash(e.Digest + link.Body), Body = outline + "\n\nI’ll verify each step before continuing.\nExpires " +
                DateTimeOffset.FromUnixTimeSeconds(e.Due).LocalDateTime.ToShortTimeString() };
    }

    string DecideChange(Request request)
    {
        if (db.Find(request.Id) is not { Kind: "approval" } entry ||
            db.Scalar("select id from entries where kind='plan' and digest=$p0", request.Id) == "") return broker.Decide(request);
        if (Preview(entry).Digest != request.Digest) return "Request unavailable or changed.";
        return broker.Decide(request with { Digest = entry.Digest });
    }

    internal void FollowUp(string id, string result = "")
    {
        var link = db.Rows("kind='plan' and digest=$p0", id).SingleOrDefault();
        if (link == null) return;
        var step = db.Find(id);
        if (step?.Status is "Pending" or "Approved" or "Investigating" or "Executing" or "Verifying") return;
        var plan = JsonSerializer.Deserialize<Plan>(link.Body)!;
        db.Atomic(() =>
        {
            string message;
            db.Remove(link);
            if (step?.Status != "Completed")
                message = $"{plan.Label} · {step?.Status ?? "Unavailable"}. I stopped the plan here.";
            else if (plan.Index == 0 && plan.Findings != null && !plan.Findings.Split('\n').Intersect(Tools.Findings(result).Split('\n')).Any())
                message = Tools.Recovered(plan.Findings, result)
                    ? "The affected services passed the recheck. I skipped the diagnostic note."
                    : "I couldn’t reproduce the original finding. I skipped the note and will keep watching.";
            else if (plan.Index + 1 == plan.Steps.Length)
                message = $"All done! I checked all {plan.Steps.Length} steps.\n\n" + string.Join("\n", plan.Steps.Select(s => "✓ " + Broker.Describe(s)));
            else
            {
                var next = plan with { Index = plan.Index + 1 };
                string command = next.Current;
                if (command.EndsWith(" {result}", StringComparison.Ordinal))
                {
                    if (string.IsNullOrWhiteSpace(result) || result.Length > 4000 || Tools.Sensitive(result))
                    {
                        db.Add("chat", name, "I couldn’t safely prepare the note from that result. I stopped the plan.");
                        return;
                    }
                    command = command[..^8] + result;
                }
                string notice = broker.Suggest(command);
                if (broker.PendingId == "") message = $"I stopped before step {next.Index + 1}. {notice}";
                else
                {
                    var nextId = broker.PendingId;
                    db.Add("plan", "Waiting", JsonSerializer.Serialize(next), digest: nextId);
                    db.Add("chat", name, $"✓ Step {plan.Index + 1} done. **{next.Label}** · {Broker.Describe(next.Current)}", digest: "ack");
                    RunPending();
                    FollowUp(nextId);
                    return;
                }
            }
            db.Add("chat", name, message);
        });
    }
}
