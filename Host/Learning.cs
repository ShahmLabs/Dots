using static Store;
using System.Text.RegularExpressions;

sealed partial class Agent
{
    const string Brief = "Keep answers short and lead with the main point.";
    const string Detailed = "Give detailed explanations with relevant examples.";
    const string Bullets = "Use bullet points for multi-part answers.";
    const string Tables = "Use tables when comparing options.";

    internal void LearnDiscordFact(string scope, string question, string fact)
    {
        fact = fact.Trim().TrimEnd('.');
        if (fact.Length is < 8 or > 240 || Tools.Sensitive(question) ||
            Regex.IsMatch(question, @"(?i)[?؟]|https?://|\b(may|might|maybe|probably|unsure|guess|think|perhaps|possibly|today|yesterday|just|forgot|testing|fixed)\b") ||
            !Regex.Split(question, @"(?<=[.!])\s+|\r?\n").Any(line => line.Trim().TrimEnd('.') == fact)) return;
        var saved = db.Rows("kind='memory'");
        if (saved.Length >= 100 || saved.Any(m => m.Digest == scope && m.Body.Equals(fact, StringComparison.OrdinalIgnoreCase))) return;
        db.Add("memory", "Discord · #agent", fact, digest: scope);
    }

    void LearnCheck(string command)
    {
        if (!cfg.ObserveApps || !cfg.Proactive || gate != "" || !Broker.ValidSkill(command) ||
            DeclinedSuggestion("checks")) return;
        var schedules = db.Rows("kind='schedule'");
        if (schedules.Length >= 12 || schedules.Any(s => s.Body == command)) return;

        string topic = Hash("check:" + command);
        string today = topic + DateTime.Today.ToString("yyyyMMdd");
        if (db.Find(today) != null) return;
        long since = new DateTimeOffset(DateTime.Today.AddDays(-6)).ToUnixTimeSeconds();
        var recent = db.Rows("kind='sample' and digest=$p0 and created>=$p1", topic, since);
        bool offered = false;
        if (recent.Length >= 2 && !recent.Any(e => e.Status == "Suggested"))
        {
            broker.Suggest("/every 1440 " + command);
            if (broker.PendingId != "")
            {
                string check = command switch { "/health" => "PC health", "/services" => "homelab", _ => "running apps" };
                db.Add("chat", name, $"You’ve checked {check} on three days in the past week. Want me to check daily and send you the results?",
                    digest: "review", id: "tip-checks-" + Random(8));
                offered = true;
            }
        }
        db.Add("sample", offered ? "Suggested" : "Checked", command, digest: topic, id: today);
    }

    string? StyleRequest(string text)
    {
        var request = text.ToLowerInvariant().TrimEnd('.', '!', ' ');
        var match = Regex.Match(request, @"^(?:please )?(?:from now on,? |always |i prefer |i like it when you |دائما |دائماً )(.+?)(?: please)?$");
        var (topic, style) = match.Groups[1].Value switch
        {
            "keep your answers short" or "shorter answers" or "short replies" or "be concise" or "be more concise" or "keep replies short" => ("Length", Brief),
            "detailed answers" or "longer answers" or "give more detail" or "be more detailed" => ("Length", Detailed),
            "bullet points" or "use bullet points" => ("Format", Bullets),
            "use tables for comparisons" or "tables for comparisons" => ("Format", Tables),
            "reply in english" or "english replies" => ("Language", "Reply in English."),
            "reply in arabic" or "arabic replies" or "رد بالعربي" => ("Language", "Reply in Arabic."),
            _ => ("", "")
        };
        return topic == "" ? null : OfferStyle(topic, style, "You asked about reply style.");
    }

    static string Pattern(string body)
    {
        if (Regex.IsMatch(body, @"(?m)^\s*\|? *:?-{3,}:? *\| *:?-{3,}")) return Tables;
        if (Regex.Count(body, @"(?m)^ *(?:[-*•]|\d+\.) +") >= 2) return Bullets;
        return body.Length switch { >= 650 => Detailed, >= 60 and <= 300 => Brief, _ => "" };
    }

    void LearnRating(Entry message, string vote)
    {
        if (vote is not ("👍" or "👎") || db.Scalar("select reaction from messages where id=$p0", message.Id) != vote) return;
        var pattern = Pattern(message.Body);
        if (pattern == "" || vote == "👎" && pattern is Bullets or Tables) return;
        var topic = pattern is Brief or Detailed ? "Length" : "Format";
        var last = db.Find("lesson-" + topic);
        if (last?.Due > Now) return;
        var recent = db.Rows("kind='chat' and digest='answer' and created>$p0 and id in (select id from messages where reaction=$p1) order by rowid desc limit 20",
            Math.Max(Now - 30 * 86400, last?.Created ?? 0), vote);
        if (!recent.Any(e => e.Id == message.Id) || !recent.Any(e => e.Body != message.Body && Pattern(e.Body) == pattern)) return;
        var style = vote == "👍" ? pattern : pattern == Brief ? Detailed : Brief;
        var feature = pattern switch { Brief => "short answers", Detailed => "long answers", Tables => "answers with tables", _ => "answers with lists" };
        OfferStyle(topic, style, $"You gave {vote} to two {feature}.");
    }

    string OfferStyle(string topic, string style, string reason)
    {
        var result = broker.Preference(topic, style);
        if (!result.StartsWith("Review")) return result;
        string key = "lesson-" + topic;
        if (db.Find(key) is Entry old) db.Remove(old);
        db.Add("feedback", "Suggested", topic, Now + 7 * 86400, id: key);
        db.Add("chat", name, $"{reason} Should I remember this?\n\n**{style}**\n\nReview it in Approvals.", digest: "review");
        return result;
    }

    string ReplyStyle() => string.Join("\n", db.Rows("kind='memory' and digest like 'style:%'").Select(e => e.Body));
}
