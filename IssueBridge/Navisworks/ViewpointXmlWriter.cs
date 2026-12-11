using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using IssueBridge.Core;

namespace IssueBridge.Navisworks;

/// <summary>
/// Writes issues as a Navisworks viewpoints XML file. In Navisworks: Saved Viewpoints window →
/// right-click → Import Viewpoints. Each issue becomes a saved viewpoint whose comments carry
/// the issue details and its discussion.
/// </summary>
public sealed class ViewpointXmlWriter(NavisworksSettings settings)
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public sealed record Result(int Written, List<IssueRecord> SkippedNoCamera, int Approximate);

    public Result Write(string path, string rootFolderName, IReadOnlyList<IssueRecord> issues)
    {
        var withCamera = issues.Where(i => i.Camera != null).ToList();
        var skipped = issues.Where(i => i.Camera == null).ToList();

        var xs = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) };
        using var w = XmlWriter.Create(path, xs);
        w.WriteStartDocument();
        w.WriteStartElement("exchange");
        w.WriteAttributeString("xmlns", "xsi", null, "http://www.w3.org/2001/XMLSchema-instance");
        w.WriteAttributeString("xsi", "noNamespaceSchemaLocation", "http://www.w3.org/2001/XMLSchema-instance",
            "http://download.autodesk.com/us/navisworks/schemas/nw-exchange-12.0.xsd");
        w.WriteAttributeString("units", settings.Units);
        w.WriteAttributeString("filename", "");
        w.WriteAttributeString("filepath", "");

        w.WriteStartElement("viewpoints");
        w.WriteStartElement("viewfolder");
        w.WriteAttributeString("name", rootFolderName);
        w.WriteAttributeString("guid", StableGuid("folder:" + rootFolderName));

        if (settings.GroupByStatus)
        {
            foreach (var group in withCamera.GroupBy(i => Pretty(i.Status)).OrderBy(g => StatusOrder(g.Key)))
            {
                w.WriteStartElement("viewfolder");
                w.WriteAttributeString("name", group.Key);
                w.WriteAttributeString("guid", StableGuid($"folder:{rootFolderName}:{group.Key}"));
                foreach (var issue in Sorted(group)) WriteView(w, issue);
                w.WriteEndElement();
            }
        }
        else
        {
            foreach (var issue in Sorted(withCamera)) WriteView(w, issue);
        }

        w.WriteEndElement(); // viewfolder
        w.WriteEndElement(); // viewpoints
        w.WriteEndElement(); // exchange
        w.WriteEndDocument();

        return new Result(withCamera.Count, skipped, withCamera.Count(i => i.Camera!.Approximate));
    }

    static IEnumerable<IssueRecord> Sorted(IEnumerable<IssueRecord> issues) =>
        issues.OrderBy(i => long.TryParse(i.Number, out var n) ? n : long.MaxValue).ThenBy(i => i.Title);

    void WriteView(XmlWriter w, IssueRecord issue)
    {
        var cam = issue.Camera!;
        w.WriteStartElement("view");
        w.WriteAttributeString("name", ViewName(issue));
        w.WriteAttributeString("guid", StableGuid($"{issue.Source}:{issue.Id}"));

        w.WriteStartElement("viewpoint");
        w.WriteAttributeString("tool", "none");
        w.WriteAttributeString("render", "shaded");
        w.WriteAttributeString("lighting", "headlight");
        w.WriteAttributeString("focal", F(cam.FocalDistance));
        w.WriteAttributeString("linear", F(Math.Max(1.0, cam.FocalDistance / 4)));
        w.WriteAttributeString("angular", F(Math.PI / 4));

        w.WriteStartElement("camera");
        w.WriteAttributeString("projection", cam.Orthographic ? "orthographic" : "persp");
        w.WriteAttributeString("near", F(0.1));
        w.WriteAttributeString("far", F(Math.Max(1000.0, cam.FocalDistance * 100)));
        w.WriteAttributeString("aspect", F(1.5));
        // Perspective: vertical field of view in radians. Orthographic: height of the view in model units.
        w.WriteAttributeString("height", F(cam.Orthographic ? cam.OrthoHeight : cam.FieldOfView));

        w.WriteStartElement("position");
        w.WriteStartElement("pos3f");
        w.WriteAttributeString("x", F(cam.Position.X));
        w.WriteAttributeString("y", F(cam.Position.Y));
        w.WriteAttributeString("z", F(cam.Position.Z));
        w.WriteEndElement();
        w.WriteEndElement();

        w.WriteStartElement("rotation");
        w.WriteStartElement("quaternion");
        w.WriteAttributeString("a", F(cam.Rotation.X));
        w.WriteAttributeString("b", F(cam.Rotation.Y));
        w.WriteAttributeString("c", F(cam.Rotation.Z));
        w.WriteAttributeString("d", F(cam.Rotation.W));
        w.WriteEndElement();
        w.WriteEndElement();

        w.WriteEndElement(); // camera
        w.WriteEndElement(); // viewpoint

        var comments = BuildComments(issue);
        if (comments.Count > 0)
        {
            w.WriteStartElement("comments");
            var id = 1;
            foreach (var c in comments)
            {
                w.WriteStartElement("comment");
                w.WriteAttributeString("id", (id++).ToString(Inv));
                w.WriteAttributeString("status", CommentStatus(issue.Status));
                w.WriteElementString("user", Clean(c.Author));
                w.WriteElementString("body", Clean(c.Body));
                if (c.CreatedAt is { } d)
                {
                    var t = d.ToLocalTime();
                    w.WriteStartElement("createddate");
                    w.WriteStartElement("date");
                    w.WriteAttributeString("year", t.Year.ToString(Inv));
                    w.WriteAttributeString("month", t.Month.ToString(Inv));
                    w.WriteAttributeString("day", t.Day.ToString(Inv));
                    w.WriteAttributeString("hour", t.Hour.ToString(Inv));
                    w.WriteAttributeString("minute", t.Minute.ToString(Inv));
                    w.WriteAttributeString("second", t.Second.ToString(Inv));
                    w.WriteEndElement();
                    w.WriteEndElement();
                }
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }

        w.WriteEndElement(); // view
    }

    static List<IssueComment> BuildComments(IssueRecord issue)
    {
        var sb = new StringBuilder();
        void Line(string label, string value) { if (!string.IsNullOrWhiteSpace(value)) sb.AppendLine($"{label}: {value.Trim()}"); }
        Line("Title", issue.Title);
        Line("Status", Pretty(issue.Status));
        Line("Priority", issue.Priority);
        Line("Type", issue.Type);
        Line("Assigned to", issue.Assignee);
        Line("Due", issue.DueDate);
        Line("Location", issue.Location);
        Line("Trade", issue.Trade);
        Line("Created by", issue.CreatedBy);
        Line("Link", issue.Url);
        if (issue.Camera?.Approximate == true)
            sb.AppendLine("Note: this issue had a pushpin but no saved view, so this camera looks at the pushpin from a set distance.");
        if (!string.IsNullOrWhiteSpace(issue.Description))
        {
            sb.AppendLine();
            sb.AppendLine(issue.Description.Trim());
        }

        var list = new List<IssueComment>
        {
            new() { Author = string.IsNullOrEmpty(issue.CreatedBy) ? issue.Source : issue.CreatedBy, Body = sb.ToString().TrimEnd(), CreatedAt = issue.CreatedAt },
        };
        list.AddRange(issue.Comments.Where(c => !string.IsNullOrWhiteSpace(c.Body)).OrderBy(c => c.CreatedAt));
        return list;
    }

    static string ViewName(IssueRecord issue)
    {
        var name = issue.DisplayName;
        if (string.IsNullOrWhiteSpace(name)) name = $"{issue.Source} issue {issue.Id}";
        return Clean(name.Length > 120 ? name[..117] + "..." : name);
    }

    /// <summary>Navisworks comment statuses are New, Active, Approved and Resolved.</summary>
    internal static string CommentStatus(string status)
    {
        var s = status.ToLowerInvariant().Replace(' ', '_');
        return s switch
        {
            "" or "open" or "draft" or "new" or "initiated" => "new",
            "closed" or "resolved" or "void" or "completed" or "done" => "resolved",
            "approved" or "work_completed" or "ready_to_inspect" or "answered" => "approved",
            _ => "active",
        };
    }

    static string Pretty(string status)
    {
        if (string.IsNullOrWhiteSpace(status)) return "No status";
        var s = status.Replace('_', ' ').Trim();
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    static int StatusOrder(string pretty) => CommentStatus(pretty) switch
    {
        "new" => 0, "active" => 1, "approved" => 2, "resolved" => 3, _ => 4,
    };

    static string F(double d) => d.ToString("0.##########", Inv);

    /// <summary>Removes characters that XML 1.0 can't hold.</summary>
    static string Clean(string s) => new(s.Where(XmlConvert.IsXmlChar).ToArray());

    /// <summary>The same issue always gets the same GUID, so re-imports line up.</summary>
    internal static string StableGuid(string key)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(key));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash).ToString();
    }
}
