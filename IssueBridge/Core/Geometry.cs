namespace IssueBridge.Core;

public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vec3 operator -(Vec3 a) => new(-a.X, -a.Y, -a.Z);

    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public Vec3 Normalized() { var l = Length; return l < 1e-12 ? this : new(X / l, Y / l, Z / l); }
    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vec3 Cross(Vec3 a, Vec3 b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    public static readonly Vec3 UnitZ = new(0, 0, 1);
}

/// <summary>Unit quaternion. Navisworks writes it as a=X, b=Y, c=Z, d=W.</summary>
public readonly record struct Quat(double X, double Y, double Z, double W)
{
    public static readonly Quat Identity = new(0, 0, 0, 1);

    public Quat Normalized()
    {
        var l = Math.Sqrt(X * X + Y * Y + Z * Z + W * W);
        return l < 1e-12 ? Identity : new(X / l, Y / l, Z / l, W / l);
    }

    public Vec3 Rotate(Vec3 v)
    {
        // v' = q v q*
        var u = new Vec3(X, Y, Z);
        var t = Vec3.Cross(u, v) * 2;
        return v + t * W + Vec3.Cross(u, t);
    }
}

public static class CameraMath
{
    /// <summary>
    /// Rotation for a Navisworks camera. The camera looks down its local -Z axis with local +Y up
    /// (the OpenGL convention Navisworks uses), so local -Z is mapped onto <paramref name="direction"/>
    /// and local +Y onto the component of <paramref name="up"/> perpendicular to it.
    /// </summary>
    public static Quat LookRotation(Vec3 direction, Vec3 up)
    {
        var f = direction.Normalized();
        var r = Vec3.Cross(f, up);
        if (r.Length < 1e-9)
        {
            // Looking straight along the up vector (plan view): pick any sideways axis.
            r = Vec3.Cross(f, Math.Abs(f.Y) < 0.9 ? new Vec3(0, 1, 0) : new Vec3(1, 0, 0));
        }
        r = r.Normalized();
        var u = Vec3.Cross(r, f).Normalized();
        var b = -f;

        // Rotation matrix with columns r, u, b.
        double m00 = r.X, m01 = u.X, m02 = b.X;
        double m10 = r.Y, m11 = u.Y, m12 = b.Y;
        double m20 = r.Z, m21 = u.Z, m22 = b.Z;

        double trace = m00 + m11 + m22;
        double qx, qy, qz, qw;
        if (trace > 0)
        {
            double s = Math.Sqrt(trace + 1.0) * 2;
            qw = 0.25 * s;
            qx = (m21 - m12) / s;
            qy = (m02 - m20) / s;
            qz = (m10 - m01) / s;
        }
        else if (m00 > m11 && m00 > m22)
        {
            double s = Math.Sqrt(1.0 + m00 - m11 - m22) * 2;
            qw = (m21 - m12) / s;
            qx = 0.25 * s;
            qy = (m01 + m10) / s;
            qz = (m02 + m20) / s;
        }
        else if (m11 > m22)
        {
            double s = Math.Sqrt(1.0 + m11 - m00 - m22) * 2;
            qw = (m02 - m20) / s;
            qx = (m01 + m10) / s;
            qy = 0.25 * s;
            qz = (m12 + m21) / s;
        }
        else
        {
            double s = Math.Sqrt(1.0 + m22 - m00 - m11) * 2;
            qw = (m10 - m01) / s;
            qx = (m02 + m20) / s;
            qy = (m12 + m21) / s;
            qz = 0.25 * s;
        }
        var q = new Quat(qx, qy, qz, qw).Normalized();
        // Keep W positive so the output is stable (q and -q are the same rotation).
        return q.W < 0 ? new Quat(-q.X, -q.Y, -q.Z, -q.W) : q;
    }
}
