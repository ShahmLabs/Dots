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

    string Propose(string commands, string? findings = null)
    {
        var steps = commands.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (steps.Length == 1) return broker.Suggest(steps[0]);
        if (steps.Length is < 2 or > 5 || commands.Length > 1400 || Tools.Sensitive(commands) ||
            steps.Any(s => !Regex.IsMatch(s, @"^/(health|processes|windows|services|app [\p{L}\p{N} ._+-]{1,60}|note [\w-]{1,40} .+|remember .+|open .+|research .+|in \d{1,4} reminder .+)$")))
            return "I couldn’t validate that plan. Nothing was run.";
        for (int i = 0; i < steps.Length; i++)
            if (steps[i].Contains("{result}") && (i == 0 || !Regex.IsMatch(steps[i], @"^/note [\w-]+ \{result\}$") ||
                !Regex.IsMatch(steps[i - 1], @"^/(health|processes|windows|services|app |research )")))
                return "Only a local note can use the previous check’s result.";

        var plan = new Plan(steps, 0, findings);
        string notice = broker.Suggest(plan.Current);
        if (broker.PendingId == "") return notice;
        db.Add("plan", "Waiting", JsonSerializer.Serialize(plan), digest: broker.PendingId);
        var outline = string.Join("\n", steps.Select((s, i) => $"{i + 1}. {Broker.Describe(s)}"));
        if (findings != null) outline += " only if the problem persists.";
        return $"**Here's my plan**\n\n{outline}\n\nPlease review step 1. I’ll ask before each step.";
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
        return item with { Title = $"{plan.Label} · {item.Title}", Body = item.Body + "\n\nApproves this step only." };
    }

    // The next approval is created only after the previous operation has a terminal receipt.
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
            bool pending = false;
            db.Remove(link);
            if (step?.Status != "Completed")
                message = $"{plan.Label} · {step?.Status ?? "Unavailable"}. I stopped the plan here.";
            else if (plan.Index == 0 && plan.Findings != null && !plan.Findings.Split('\n').Intersect(Tools.Findings(result).Split('\n')).Any())
                message = Tools.Recovered(plan.Findings, result)
                    ? "The affected services passed the recheck. I skipped the diagnostic note."
                    : "I couldn’t reproduce the original finding. I skipped the note and will keep watching.";
            else if (plan.Index + 1 == plan.Steps.Length)
                message = $"**Plan complete.** I verified all {plan.Steps.Length} steps.\n\n" + string.Join("\n", plan.Steps.Select(s => "✓ " + Broker.Describe(s)));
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
                    pending = true;
                    db.Add("plan", "Waiting", JsonSerializer.Serialize(next), digest: broker.PendingId);
                    message = $"Step {plan.Index + 1} verified. **{next.Label}** · {Broker.Describe(next.Current)}. Ready for your approval.";
                }
            }
            db.Add("chat", name, message, digest: pending ? "review" : "");
        });
    }
}
