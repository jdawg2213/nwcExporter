using System.Text;
using System.Text.Json;
using IssueBridge.Core;

namespace IssueBridge.Acc;

/// <summary>Creates an ACC issue for each Procore coordination issue that doesn't have one yet.</summary>
public sealed class ProcoreToAccSync(AccClient acc, SyncSettings sync)
{
    /// <summary>Written into each ACC issue's description so a later run can tell it already exists.</summary>
    public static string Marker(string procoreProjectId, string procoreIssueId) => $"[Procore {procoreProjectId}/{procoreIssueId}]";

    public enum Action { Create, Created, AlreadyInAcc, Failed }

    public sealed record ItemResult(string ProcoreId, string Name, Action Action, string Status, string AccNumber, bool Assigned, string Message);

    public sealed record Outcome(List<ItemResult> Items, string IssueTypeName)
    {
        public int Created => Items.Count(i => i.Action is Action.Created or Action.Create);
        public int AlreadyThere => Items.Count(i => i.Action == Action.AlreadyInAcc);
        public int Failed => Items.Count(i => i.Action == Action.Failed);
    }

    /// <param name="subtypeOverride">ACC issue type ID to use instead of sync.accIssueType.</param>
    public async Task<Outcome> RunAsync(string procoreProjectId, string accProjectId, IReadOnlyList<IssueRecord> issues,
        bool dryRun, string? subtypeOverride = null)
    {
        var (subtypeId, typeName) = await ResolveSubtypeAsync(accProjectId, subtypeOverride);
        var results = new List<ItemResult>();

        foreach (var issue in issues)
        {
            var marker = Marker(procoreProjectId, issue.Id);
            var accStatus = MapStatus(issue.Status);
            try
            {
                var found = await acc.SearchIssuesAsync(accProjectId, marker);
                var match = found.FirstOrDefault(f => f.Str("description").Contains(marker, StringComparison.Ordinal));
                if (match.ValueKind != JsonValueKind.Undefined)
                {
                    Log.Info($"  = {issue.DisplayName}  (already in ACC as #{match.Str("displayId")})");
                    results.Add(new(issue.Id, issue.DisplayName, Action.AlreadyInAcc, match.Str("status"), match.Str("displayId"), false, ""));
                    continue;
                }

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
                    Log.Info($"  + {issue.DisplayName}  (would create, status {accStatus}{(assigneeId != null ? ", assigned" : "")})");
                    results.Add(new(issue.Id, issue.DisplayName, Action.Create, accStatus, "", assigneeId != null, ""));
                    continue;
                }

                var created = await acc.CreateIssueAsync(accProjectId, body);
                var newId = created.Str("id");
                var note = "";
                if (accStatus != "open" && accStatus != "draft")
                {
                    try { await acc.UpdateIssueAsync(accProjectId, newId, new() { ["status"] = accStatus }); }
                    catch (UserError ex)
                    {
                        note = $"Created, but couldn't set status to {accStatus}: {ex.Message.Split('\n')[0]}";
                        Log.Info("    " + note);
                    }
                }
                if (sync.CopyComments)
                {
                    foreach (var c in issue.Comments.OrderBy(c => c.CreatedAt))
                    {
                        var who = c.Author;
                        var when = c.CreatedAt is { } d ? d.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "";
                        var header = who == "" && when == ""
                            ? "From Procore:"
                            : $"From Procore — {who}{(who != "" && when != "" ? ", " : "")}{when}:";
                        await acc.AddCommentAsync(accProjectId, newId, $"{header}\n{c.Body}");
                    }
                }
                Log.Info($"  + {issue.DisplayName}  (created as #{created.Str("displayId")})");
                results.Add(new(issue.Id, issue.DisplayName, Action.Created, accStatus, created.Str("displayId"), assigneeId != null, note));
            }
            catch (Exception ex) when (ex is UserError or HttpRequestException or TaskCanceledException)
            {
                Log.Info($"  ! {issue.DisplayName}: {ex.Message}");
                results.Add(new(issue.Id, issue.DisplayName, Action.Failed, accStatus, "", false, ex.Message.Split('\n')[0]));
            }
        }
        return new Outcome(results, typeName);
    }

    async Task<(string Id, string Name)> ResolveSubtypeAsync(string accProjectId, string? overrideId)
    {
        var types = await acc.GetIssueTypesAsync(accProjectId);
        var all = types.Where(t => t.Active).SelectMany(t => t.Subtypes.Where(s => s.Active).Select(s => (Type: t, Sub: s))).ToList();
        if (all.Count == 0) throw new UserError("This ACC project has no active issue types.");

        var wanted = (string.IsNullOrWhiteSpace(overrideId) ? sync.AccIssueType : overrideId).Trim();
        if (wanted.Length == 0)
        {
            var pick = all.FirstOrDefault(x => x.Sub.Title.Equals("Clash", StringComparison.OrdinalIgnoreCase));
            if (pick.Sub == null) pick = all.FirstOrDefault(x => x.Type.Title.Equals("Coordination", StringComparison.OrdinalIgnoreCase));
            if (pick.Sub == null) pick = all[0];
            Log.Info($"New ACC issues will use type \"{pick.Type.Title} › {pick.Sub.Title}\".");
            return (pick.Sub.Id, $"{pick.Type.Title} › {pick.Sub.Title}");
        }

        var match = all.FirstOrDefault(x =>
            x.Sub.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase) ||
            x.Sub.Title.Equals(wanted, StringComparison.OrdinalIgnoreCase) ||
            $"{x.Type.Title} > {x.Sub.Title}".Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (match.Sub == null)
            throw new UserError($"No active ACC issue type called \"{wanted}\" in this project.");
        return (match.Sub.Id, $"{match.Type.Title} › {match.Sub.Title}");
    }

    internal string MapStatus(string procoreStatus)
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
