using System.Text.Json;

namespace IssueBridge.Core;

/// <summary>
/// Finds a camera inside issue JSON. Handles the ACC/Autodesk viewer state (viewport.eye/target/up),
/// BCF-style cameras (camera_view_point/camera_direction/camera_up_vector) and Navisworks-style
/// cameras (position + rotation quaternion), wherever they are nested.
/// </summary>
public static class CameraFinder
{
    static readonly string[] EyeKeys = { "eye", "camera_view_point", "cameraViewPoint", "view_point", "viewPoint", "camera_position", "cameraPosition", "position" };
    static readonly string[] DirKeys = { "camera_direction", "cameraDirection", "direction", "view_direction", "viewDirection", "forward" };
    static readonly string[] TargetKeys = { "target", "camera_target", "cameraTarget", "look_at", "lookAt", "pivotPoint", "pivot_point" };
    static readonly string[] UpKeys = { "up", "camera_up_vector", "cameraUpVector", "up_vector", "upVector", "worldUpVector" };
    static readonly string[] RotKeys = { "rotation", "quaternion", "orientation" };
    static readonly string[] FovKeys = { "fieldOfView", "field_of_view", "fov", "view_angle" };
    static readonly string[] OrthoHeightKeys = { "orthographicHeight", "orthographic_height", "view_to_world_scale", "viewToWorldScale" };

    /// <summary>Autodesk viewer state (viewer.getState()), as stored on ACC issue pushpins.</summary>
    public static Camera? FromViewerState(JsonElement state, bool addGlobalOffset)
    {
        var vp = state.Get("viewport");
        if (vp is not { } viewport) return null;
        var cam = FromObject(viewport);
        if (cam == null) return null;
        if (addGlobalOffset && state.Get("globalOffset").Vec() is { } offset)
            cam.Position += offset;
        return cam;
    }

    /// <summary>Depth-first search for the first object that describes a camera.</summary>
    public static Camera? Search(JsonElement el, int depth = 0)
    {
        if (depth > 12) return null;
        if (el.ValueKind == JsonValueKind.Object)
        {
            // Prefer obvious containers first.
            foreach (var key in new[] { "viewpoint", "view_point_data", "camera", "perspective_camera", "orthogonal_camera", "viewerState", "viewer_state", "viewport" })
            {
                if (el.Get(key) is { } child && child.ValueKind == JsonValueKind.Object)
                {
                    if (key is "viewerState" or "viewer_state" && FromViewerState(child, true) is { } vs) return vs;
                    if (Search(child, depth + 1) is { } c) return c;
                }
            }
            if (FromObject(el) is { } direct) return direct;
            foreach (var p in el.EnumerateObject())
                if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array && Search(p.Value, depth + 1) is { } c)
                    return c;
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                if (Search(item, depth + 1) is { } c) return c;
        }
        return null;
    }

    /// <summary>Reads a camera from one object's own fields, or returns null.</summary>
    public static Camera? FromObject(JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object) return null;
        var eye = o.Get(EyeKeys).Vec();
        if (eye == null) return null;

        var up = o.Get(UpKeys).Vec() ?? Vec3.UnitZ;
        Camera? cam = null;

        if (o.Get(RotKeys).Quaternion() is { } q)
        {
            cam = new Camera { Position = eye.Value, Rotation = q };
        }
        else if (o.Get(DirKeys).Vec() is { } dir && dir.Length > 1e-9)
        {
            cam = Camera.FromEyeDirection(eye.Value, dir, up);
        }
        else if (o.Get(TargetKeys).Vec() is { } target && (target - eye.Value).Length > 1e-9)
        {
            cam = Camera.FromEyeTarget(eye.Value, target, up);
        }
        if (cam == null) return null;

        var projection = o.Str("projection", "projection_type", "camera_type").ToLowerInvariant();
        var ortho = o.Get("isOrthographic", "is_orthographic", "orthographic").Bool()
                    ?? (projection.StartsWith("ortho") || o.Get("view_to_world_scale", "viewToWorldScale") != null);
        cam.Orthographic = ortho;

        if (o.Get(FovKeys).Num() is { } fov && fov > 0)
            cam.FieldOfView = fov > Math.PI ? fov * Math.PI / 180.0 : fov; // degrees or radians
        if (o.Get(OrthoHeightKeys).Num() is { } h && h > 0)
            cam.OrthoHeight = h;
        if (o.Get("focal", "focal_distance", "focalDistance", "distanceToOrbit").Num() is { } f && f > 0)
            cam.FocalDistance = f;
        return cam;
    }

    /// <summary>Applies the scale and offset from settings to a camera taken from source coordinates.</summary>
    public static Camera Transform(Camera cam, NavisworksSettings s)
    {
        cam.Position = cam.Position * s.Scale + s.Offset.ToVec3();
        cam.FocalDistance *= s.Scale;
        cam.OrthoHeight *= s.Scale;
        return cam;
    }
}
