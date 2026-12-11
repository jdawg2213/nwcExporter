using System.Text;
using IssueBridge.Core;

namespace IssueBridge.Acc;

/// <summary>Creates an ACC issue for each Procore coordination issue that doesn't have one yet.</summary>
public sealed class ProcoreToAccSync(AccClient acc, SyncSettings sync)
{
    /// <summary>Written into each ACC issue's description so a later run can tell it already exists.</summary>
    public static string Marker(string procoreProjectId, string procoreIssueId) => $"[Procore {procoreProjectId}/{procoreIssueId}]";

    public sealed record Outcome(int Created, int AlreadyThere, int Failed);

    public async Task<Outcome> RunAsync(string procoreProjectId, string accProjectId, IReadOnlyList<IssueRecord> issues, bool dryRun)
    {
        var subtypeId = await ResolveSubtypeAsync(accProjectId);
        int created = 0, existing = 0, failed = 0;

        foreach (var issue in issues)
        {
            var marker = Marker(procoreProjectId, issue.Id);
            try
            {
                var found = await acc.SearchIssuesAsync(accProjectId, marker);
                var match = found.FirstOrDefault(f => f.Str("description").Contains(marker, StringComparison.Ordinal));
                if (match.ValueKind != System.Text.Json.JsonValueKind.Undefined)
                {
                    Console.WriteLine($"  = {issue.DisplayName}  (already in ACC as #{match.Str("displayId")})");
                    existing++;
                    continue;
                }

                var accStatus = MapStatus(issue.Status);
                var body = new Dictionary<string, object?>
                {
                    ["title"] = Limit(issue.DisplayName, 100),
                    ["description"] = BuildDescription(issue, marker),
                    ["issueSubtypeId"] = subtypeId,
                    // Create as open, then move to the mapped status: not every status is allowed on create.
                    ["status"] = accStatus == "draft" ? "draft" : "open",
                    ["published"] = sync.Published,
                };
                if (DateTime.TryParse(issue.DueDate, out var due)) body["dueDate"] = due.ToString("yyyy-MM-dd");
                if (!string.IsNullOrWhiteSpace(issue.Location)) body["locationDetails"] = Limit(issue.Location, 250);

                string? assigneeId = null;
                if (sync.MatchAssigneeByEmail && !string.IsNullOrWhiteSpace(issue.AssigneeEmail))
                    assigneeId = await acc.FindUserIdByEmailAsync(accProjectId, issue.AssigneeEmail);
                if (assigneeId != null)
                {
                    body["assignedTo"] = assigneeId;
                    body["assignedToType"] = "user";
                }

                if (dryRun)
                {
                    Console.WriteLine($"  + {issue.DisplayName}  (would create, status {accStatus}{(assigneeId != null ? ", assigned" : "")})");
                    created++;
                    continue;
                }

                var newId = await acc.CreateIssueAsync(accProjectId, body);
                if (accStatus != "open" && accStatus != "draft")
                {
                    try { await acc.UpdateIssueAsync(accProjectId, newId, new() { ["status"] = accStatus }); }
                    catch (UserError ex) { Console.WriteLine($"    Created, but couldn't set status to {accStatus}: {ex.Message.Split('\n')[0]}"); }
                }
                if (sync.CopyComments)
                {
                    foreach (var c in issue.Comments.OrderBy(c => c.CreatedAt))
                    {
                        var who = string.IsNullOrEmpty(c.Author) ? "" : $"{c.Author}";
                        var when = c.CreatedAt is { } d ? d.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "";
                        var header = (who, when) switch
                        {
                            ("", "") => "From Procore:",
                            _ => $"From Procore — {who}{(who != "" && when != "" ? ", " : "")}{when}:",
                        };
                        await acc.AddCommentAsync(accProjectId, newId, $"{header}\n{c.Body}");
                    }
                }
                Console.WriteLine($"  + {issue.DisplayName}  (created)");
                created++;
            }
            catch (Exception ex) when (ex is UserError or HttpRequestException or TaskCanceledException)
            {
                Console.WriteLine($"  ! {issue.DisplayName}: {ex.Message}");
                failed++;
            }
        }
        return new Outcome(created, existing, failed);
    }

    async Task<string> ResolveSubtypeAsync(string accProjectId)
    {
        var types = await acc.GetIssueTypesAsync(accProjectId);
        var all = types.Where(t => t.Active).SelectMany(t => t.Subtypes.Where(s => s.Active).Select(s => (Type: t, Sub: s))).ToList();
        if (all.Count == 0) throw new UserError("This ACC project has no active issue types.");

        var wanted = sync.AccIssueType.Trim();
        if (wanted.Length == 0)
        {
            var pick = all.FirstOrDefault(x => x.Sub.Title.Equals("Clash", StringComparison.OrdinalIgnoreCase));
            if (pick.Sub == null) pick = all.FirstOrDefault(x => x.Type.Title.Equals("Coordination", StringComparison.OrdinalIgnoreCase));
            if (pick.Sub == null) pick = all[0];
            Console.WriteLine($"New ACC issues will use type \"{pick.Type.Title} › {pick.Sub.Title}\". Set sync.accIssueType to choose another.");
            return pick.Sub.Id;
        }

        var match = all.FirstOrDefault(x =>
            x.Sub.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase) ||
            x.Sub.Title.Equals(wanted, StringComparison.OrdinalIgnoreCase) ||
            $"{x.Type.Title} > {x.Sub.Title}".Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (match.Sub == null)
            throw new UserError($"No active ACC issue type called \"{wanted}\". Run: IssueBridge acc-types --acc-project {accProjectId}");
        return match.Sub.Id;
    }

    string MapStatus(string procoreStatus)
    {
        static string Norm(string s) => s.Trim().Replace(' ', '_').ToLowerInvariant();
        var key = Norm(procoreStatus);
        var hit = sync.StatusMap.FirstOrDefault(kv => Norm(kv.Key) == key).Value;
        return string.IsNullOrWhiteSpace(hit) ? "open" : hit.Trim();
    }

    static string BuildDescription(IssueRecord issue, string marker)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(issue.Description)) sb.AppendLine(issue.Description.Trim()).AppendLine();
        void Line(string label, string value) { if (!string.IsNullOrWhiteSpace(value)) sb.AppendLine($"{label}: {value.Trim()}"); }
        Line("Procore status", issue.Status);
        Line("Priority", issue.Priority);
        Line("Type", issue.Type);
        Line("Trade", issue.Trade);
        Line("Assigned in Procore", issue.Assignee);
        Line("Created by", issue.CreatedBy);
        Line("Link", issue.Url);

        // Keep the marker even when the text has to be cut to ACC's 1000-character limit.
        var tail = "\n" + marker;
        var text = sb.ToString().TrimEnd();
        if (text.Length + tail.Length > 1000) text = text[..(1000 - tail.Length - 1)] + "…";
        return text + tail;
    }

    static string Limit(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
