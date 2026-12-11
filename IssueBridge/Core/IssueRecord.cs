namespace IssueBridge.Core;

/// <summary>A camera in model coordinates, ready for a Navisworks viewpoint.</summary>
public sealed class Camera
{
    public Vec3 Position { get; set; }
    public Quat Rotation { get; set; } = Quat.Identity;
    public bool Orthographic { get; set; }
    /// <summary>Vertical field of view, radians (perspective cameras).</summary>
    public double FieldOfView { get; set; } = Math.PI / 4;
    /// <summary>Height of the view in model units (orthographic cameras).</summary>
    public double OrthoHeight { get; set; } = 30;
    /// <summary>Distance from the eye to what it looks at.</summary>
    public double FocalDistance { get; set; } = 10;
    /// <summary>True when the camera was made up from a pushpin location rather than a saved view.</summary>
    public bool Approximate { get; set; }

    public static Camera FromEyeTarget(Vec3 eye, Vec3 target, Vec3 up) =>
        FromEyeDirection(eye, target - eye, up, (target - eye).Length);

    public static Camera FromEyeDirection(Vec3 eye, Vec3 direction, Vec3 up, double focal = 10) => new()
    {
        Position = eye,
        Rotation = CameraMath.LookRotation(direction, up.Length < 1e-9 ? Vec3.UnitZ : up),
        FocalDistance = focal > 1e-6 ? focal : 10,
    };

    /// <summary>A 3/4 view looking down at a point, for issues that only have a pushpin.</summary>
    public static Camera LookingAtPoint(Vec3 point, double distance)
    {
        var dir = new Vec3(1, 1, -0.8).Normalized();
        var cam = FromEyeDirection(point - dir * distance, dir, Vec3.UnitZ, distance);
        cam.Approximate = true;
        return cam;
    }
}

public sealed class IssueComment
{
    public string Author { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTimeOffset? CreatedAt { get; set; }
}

/// <summary>An issue from Procore or ACC in one common shape.</summary>
public sealed class IssueRecord
{
    public string Source { get; set; } = "";
    public string Id { get; set; } = "";
    public string Number { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = "";
    public string Priority { get; set; } = "";
    public string Type { get; set; } = "";
    public string Assignee { get; set; } = "";
    public string AssigneeEmail { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset? CreatedAt { get; set; }
    public string DueDate { get; set; } = "";
    public string Location { get; set; } = "";
    public string Trade { get; set; } = "";
    public string Url { get; set; } = "";
    public List<IssueComment> Comments { get; } = new();
    public Camera? Camera { get; set; }

    public string DisplayName =>
        string.IsNullOrEmpty(Number) ? Title : $"#{Number} {Title}";
}
