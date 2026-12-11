using System.Text.Json;
using System.Xml.Linq;
using IssueBridge.Core;
using IssueBridge.Navisworks;
using IssueBridge.Procore;
using Xunit;

namespace IssueBridge.Tests;

public class CameraMathTests
{
    static void Near(double expected, double actual) => Assert.InRange(actual, expected - 1e-9, expected + 1e-9);

    [Fact]
    public void LookingDownMinusZWithYUpIsIdentity()
    {
        var q = CameraMath.LookRotation(new Vec3(0, 0, -1), new Vec3(0, 1, 0));
        Near(0, q.X); Near(0, q.Y); Near(0, q.Z); Near(1, q.W);
    }

    [Fact]
    public void LookingNorthWithZUpIsPlus90AboutX()
    {
        var q = CameraMath.LookRotation(new Vec3(0, 1, 0), Vec3.UnitZ);
        var s = Math.Sqrt(0.5);
        Near(s, q.X); Near(0, q.Y); Near(0, q.Z); Near(s, q.W);
    }

    [Theory]
    [InlineData(1, 2, -3)]
    [InlineData(-5, 0.2, 0.1)]
    [InlineData(0, 0, -1)] // straight down (plan view)
    [InlineData(0.3, -0.7, 0.4)]
    public void RotationPointsCameraAlongDirectionWithUpRoughlyUp(double x, double y, double z)
    {
        var dir = new Vec3(x, y, z).Normalized();
        var q = CameraMath.LookRotation(dir, Vec3.UnitZ);
        var forward = q.Rotate(new Vec3(0, 0, -1));
        Near(dir.X, forward.X); Near(dir.Y, forward.Y); Near(dir.Z, forward.Z);
        var up = q.Rotate(new Vec3(0, 1, 0));
        Near(0, Vec3.Dot(up, dir));
        if (Math.Abs(dir.Z) < 0.99) Assert.True(up.Z > 0);
    }
}

public class CameraFinderTests
{
    // Viewer state from the ACC pins:batch-get documentation example, plus a global offset.
    const string AccViewerState = """
        {
          "version": "2.0",
          "globalOffset": { "x": 100, "y": 200, "z": 10 },
          "viewport": {
            "isOrthographic": false,
            "fieldOfView": 45,
            "eye": [ 11.93456399701644, -63.303164503703584, 23.691735672776954 ],
            "target": [ -1.179143015468064, -6.361187926162934, -10.224027244435305 ],
            "up": [ -0.11265990933995478, 0.4891887482888158, 0.8648711542045641 ]
          }
        }
        """;

    [Fact]
    public void ReadsAccViewerStateAndAddsGlobalOffset()
    {
        using var doc = JsonDocument.Parse(AccViewerState);
        var cam = CameraFinder.FromViewerState(doc.RootElement, addGlobalOffset: true)!;
        Assert.Equal(111.93456399701644, cam.Position.X, 9);
        Assert.Equal(136.6968354962964, cam.Position.Y, 9);
        Assert.Equal(33.691735672776954, cam.Position.Z, 9);
        Assert.False(cam.Orthographic);
        Assert.Equal(Math.PI / 4, cam.FieldOfView, 9);

        var eye = new Vec3(11.93456399701644, -63.303164503703584, 23.691735672776954);
        var target = new Vec3(-1.179143015468064, -6.361187926162934, -10.224027244435305);
        var forward = cam.Rotation.Rotate(new Vec3(0, 0, -1));
        var expected = (target - eye).Normalized();
        Assert.Equal(expected.X, forward.X, 9);
        Assert.Equal(expected.Y, forward.Y, 9);
        Assert.Equal(expected.Z, forward.Z, 9);
        Assert.Equal((target - eye).Length, cam.FocalDistance, 9);
    }

    [Fact]
    public void FindsBcfStyleCameraNestedInIssue()
    {
        const string json = """
            {
              "id": 42, "title": "Duct vs beam",
              "viewpoint": {
                "perspective_camera": {
                  "camera_view_point": { "x": 10, "y": 20, "z": 30 },
                  "camera_direction": { "x": 0, "y": 1, "z": 0 },
                  "camera_up_vector": { "x": 0, "y": 0, "z": 1 },
                  "field_of_view": 60
                }
              }
            }
            """;
        using var doc = JsonDocument.Parse(json);
        var cam = CameraFinder.Search(doc.RootElement)!;
        Assert.Equal(new Vec3(10, 20, 30), cam.Position);
        Assert.Equal(Math.PI / 3, cam.FieldOfView, 9);
        Assert.Equal(Math.Sqrt(0.5), cam.Rotation.X, 9);
    }

    [Fact]
    public void FindsNavisworksStyleQuaternionCamera()
    {
        const string json = """{ "camera": { "position": [1,2,3], "rotation": { "a": 0, "b": 0, "c": 0, "d": 1 }, "projection": "orthographic", "orthographic_height": 12 } }""";
        using var doc = JsonDocument.Parse(json);
        var cam = CameraFinder.Search(doc.RootElement)!;
        Assert.True(cam.Orthographic);
        Assert.Equal(12, cam.OrthoHeight);
        Assert.Equal(Quat.Identity, cam.Rotation);
    }

    [Fact]
    public void PushpinOnlyPositionIsNotACamera()
    {
        using var doc = JsonDocument.Parse("""{ "id": 1, "position": { "x": 1, "y": 2, "z": 3 } }""");
        Assert.Null(CameraFinder.Search(doc.RootElement));
    }

    [Fact]
    public void TransformAppliesScaleThenOffset()
    {
        var cam = new Camera { Position = new Vec3(10, 0, 1), FocalDistance = 10 };
        var s = new NavisworksSettings { Scale = 0.3048, Offset = new Vec3Setting { X = 5 } };
        CameraFinder.Transform(cam, s);
        Assert.Equal(5 + 3.048, cam.Position.X, 9);
        Assert.Equal(3.048, cam.FocalDistance, 9);
    }
}

public class ProcoreMappingTests
{
    [Fact]
    public void MapsCommonFields()
    {
        const string json = """
            {
              "id": 987, "number": "12", "title": "Sprinkler main hits duct",
              "description": "<p>Move <b>sprinkler</b> up</p>",
              "status": "open", "priority": "high",
              "assignee": { "name": "Pat Lee", "email_address": "pat@example.com" },
              "created_by": { "name": "Sam" }, "created_at": "2026-03-01T10:00:00Z",
              "due_date": "2026-03-15", "location": { "name": "Level 2" }, "trade": { "name": "Fire Protection" },
              "comments": [ { "body": "Looking at it", "created_by": { "name": "Pat Lee" }, "created_at": "2026-03-02T10:00:00Z" } ]
            }
            """;
        using var doc = JsonDocument.Parse(json);
        var client = new ProcoreClient(new ProcoreSettings { IssueWebUrl = "https://app.example/{projectId}/{issueId}" }, new HttpClient());
        var issue = client.Map(doc.RootElement, "555");
        Assert.Equal("987", issue.Id);
        Assert.Equal("#12 Sprinkler main hits duct", issue.DisplayName);
        Assert.Equal("Move sprinkler up", issue.Description);
        Assert.Equal("Pat Lee", issue.Assignee);
        Assert.Equal("pat@example.com", issue.AssigneeEmail);
        Assert.Equal("Level 2", issue.Location);
        Assert.Equal("Fire Protection", issue.Trade);
        Assert.Equal("https://app.example/555/987", issue.Url);
        Assert.Single(issue.Comments);
        Assert.Null(issue.Camera);
    }
}

public class ViewpointXmlTests
{
    [Fact]
    public void WritesImportableStructure()
    {
        var withCam = new IssueRecord
        {
            Source = "ACC", Id = "abc", Number = "7", Title = "Clash <A & B>", Status = "open",
            Description = "Pipe through beam", Assignee = "Pat",
            Camera = Camera.FromEyeTarget(new Vec3(0, 0, 10), new Vec3(10, 10, 0), Vec3.UnitZ),
        };
        withCam.Comments.Add(new IssueComment { Author = "Sam", Body = "Seen", CreatedAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero) });
        var closed = new IssueRecord { Source = "ACC", Id = "def", Number = "8", Title = "Done", Status = "closed", Camera = Camera.LookingAtPoint(new Vec3(1, 1, 1), 20) };
        var noCam = new IssueRecord { Source = "ACC", Id = "ghi", Number = "9", Title = "No pin", Status = "open" };

        var path = Path.GetTempFileName();
        try
        {
            var result = new ViewpointXmlWriter(new NavisworksSettings { Units = "m" })
                .Write(path, "ACC Issues", new[] { withCam, closed, noCam });
            Assert.Equal(2, result.Written);
            Assert.Single(result.SkippedNoCamera);
            Assert.Equal(1, result.Approximate);

            var x = XDocument.Load(path);
            Assert.Equal("exchange", x.Root!.Name.LocalName);
            Assert.Equal("m", (string?)x.Root.Attribute("units"));
            var root = x.Root.Element("viewpoints")!.Element("viewfolder")!;
            Assert.Equal("ACC Issues", (string?)root.Attribute("name"));
            Assert.Equal(new[] { "Open", "Closed" }, root.Elements("viewfolder").Select(f => (string)f.Attribute("name")!));

            var view = root.Descendants("view").First(v => ((string)v.Attribute("name")!).StartsWith("#7"));
            Assert.Equal("#7 Clash <A & B>", (string?)view.Attribute("name"));
            var camera = view.Element("viewpoint")!.Element("camera")!;
            Assert.Equal("persp", (string?)camera.Attribute("projection"));
            Assert.NotNull(camera.Element("position")!.Element("pos3f"));
            var quat = camera.Element("rotation")!.Element("quaternion")!;
            Assert.All(new[] { "a", "b", "c", "d" }, a => Assert.NotNull(quat.Attribute(a)));

            var comments = view.Element("comments")!.Elements("comment").ToList();
            Assert.Equal(2, comments.Count);
            Assert.Equal("new", (string?)comments[0].Attribute("status"));
            Assert.Contains("Pipe through beam", comments[0].Element("body")!.Value);
            Assert.Equal("Sam", comments[1].Element("user")!.Value);
            Assert.Equal("2026", (string?)comments[1].Element("createddate")!.Element("date")!.Attribute("year"));

            // Stable GUIDs: same issue, same GUID.
            Assert.Equal(ViewpointXmlWriter.StableGuid("ACC:abc"), (string?)view.Attribute("guid"));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("open", "new")]
    [InlineData("in_progress", "active")]
    [InlineData("In Review", "active")]
    [InlineData("work_completed", "approved")]
    [InlineData("closed", "resolved")]
    public void MapsCommentStatus(string status, string expected) =>
        Assert.Equal(expected, ViewpointXmlWriter.CommentStatus(status));
}

public class ArgsTests
{
    [Fact]
    public void ParsesOptionsAndFlags()
    {
        var opts = Program.ParseArgs(new[] { "procore-to-acc", "--procore-project", "12", "--acc-project=b.xyz", "--dry-run" }, out var pos);
        Assert.Equal(new[] { "procore-to-acc" }, pos);
        Assert.Equal("12", opts["procore-project"]);
        Assert.Equal("b.xyz", opts["acc-project"]);
        Assert.Equal("true", opts["dry-run"]);
        Assert.Equal("xyz", IssueBridge.Acc.AccClient.ProjectId("b.xyz"));
    }
}
