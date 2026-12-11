using System.Globalization;
using System.Text.Json;

namespace IssueBridge.Core;

/// <summary>Lenient readers for API JSON whose exact field names vary.</summary>
public static class J
{
    public static JsonElement? Get(this JsonElement el, params string[] names)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in names)
        {
            if (el.TryGetProperty(name, out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                return v;
        }
        // Case-insensitive fallback
        foreach (var p in el.EnumerateObject())
            foreach (var name in names)
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                    return p.Value;
        return null;
    }

    /// <summary>A string for a value; for objects, their name/title-like field.</summary>
    public static string Text(this JsonElement? el)
    {
        if (el is not { } v) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Object => v.Get("name", "full_name", "title", "label", "display_name", "login", "email").Text(),
            JsonValueKind.Array => string.Join(", ", v.EnumerateArray().Select(x => ((JsonElement?)x).Text()).Where(s => s != "")),
            _ => "",
        };
    }

    public static string Str(this JsonElement el, params string[] names) => el.Get(names).Text();

    public static double? Num(this JsonElement? el)
    {
        if (el is not { } v) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        if (v.ValueKind == JsonValueKind.String &&
            double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        return null;
    }

    public static bool? Bool(this JsonElement? el)
    {
        if (el is not { } v) return null;
        if (v.ValueKind == JsonValueKind.True) return true;
        if (v.ValueKind == JsonValueKind.False) return false;
        if (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out var b)) return b;
        return null;
    }

    public static DateTimeOffset? Date(this JsonElement? el)
    {
        var s = el.Text();
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
    }

    /// <summary>Reads {x,y,z}, [x,y,z] or "x,y,z".</summary>
    public static Vec3? Vec(this JsonElement? el)
    {
        if (el is not { } v) return null;
        switch (v.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var x = v.Get("x", "X").Num(); var y = v.Get("y", "Y").Num(); var z = v.Get("z", "Z").Num();
                return x != null && y != null && z != null ? new Vec3(x.Value, y.Value, z.Value) : null;
            }
            case JsonValueKind.Array:
            {
                var a = v.EnumerateArray().Select(e => ((JsonElement?)e).Num()).ToList();
                return a.Count >= 3 && a.Take(3).All(n => n != null) ? new Vec3(a[0]!.Value, a[1]!.Value, a[2]!.Value) : null;
            }
            case JsonValueKind.String:
            {
                var parts = (v.GetString() ?? "").Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) return null;
                var n = parts.Take(3).Select(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : (double?)null).ToList();
                return n.All(d => d != null) ? new Vec3(n[0]!.Value, n[1]!.Value, n[2]!.Value) : null;
            }
        }
        return null;
    }

    /// <summary>Reads {x,y,z,w}, {a,b,c,d} or [x,y,z,w].</summary>
    public static Quat? Quaternion(this JsonElement? el)
    {
        if (el is not { } v) return null;
        if (v.ValueKind == JsonValueKind.Object)
        {
            var x = v.Get("x", "a").Num(); var y = v.Get("y", "b").Num(); var z = v.Get("z", "c").Num(); var w = v.Get("w", "d").Num();
            return x != null && y != null && z != null && w != null ? new Quat(x.Value, y.Value, z.Value, w.Value).Normalized() : null;
        }
        if (v.ValueKind == JsonValueKind.Array)
        {
            var a = v.EnumerateArray().Select(e => ((JsonElement?)e).Num()).ToList();
            return a.Count == 4 && a.All(n => n != null) ? new Quat(a[0]!.Value, a[1]!.Value, a[2]!.Value, a[3]!.Value).Normalized() : null;
        }
        return null;
    }
}
