using System;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("cuttest")]

namespace LevelTools.MeshCutting
{
    public struct Vec2d
    {
        public double x, y;
        public Vec2d(double x, double y) { this.x = x; this.y = y; }
    }

    public struct Vec3d
    {
        public double x, y, z;
        public Vec3d(double x, double y, double z) { this.x = x; this.y = y; this.z = z; }

        public static Vec3d operator +(Vec3d a, Vec3d b) => new Vec3d(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vec3d operator -(Vec3d a, Vec3d b) => new Vec3d(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vec3d operator -(Vec3d a) => new Vec3d(-a.x, -a.y, -a.z);
        public static Vec3d operator *(Vec3d a, double s) => new Vec3d(a.x * s, a.y * s, a.z * s);
        public static Vec3d operator *(double s, Vec3d a) => new Vec3d(a.x * s, a.y * s, a.z * s);

        public static double Dot(Vec3d a, Vec3d b) => a.x * b.x + a.y * b.y + a.z * b.z;
        public static Vec3d Cross(Vec3d a, Vec3d b) =>
            new Vec3d(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);

        public double Length => Math.Sqrt(x * x + y * y + z * z);

        public Vec3d Normalized
        {
            get
            {
                double l = Length;
                return l > 1e-300 ? new Vec3d(x / l, y / l, z / l) : new Vec3d(0, 0, 0);
            }
        }

        public static Vec3d Min(Vec3d a, Vec3d b) => new Vec3d(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Min(a.z, b.z));
        public static Vec3d Max(Vec3d a, Vec3d b) => new Vec3d(Math.Max(a.x, b.x), Math.Max(a.y, b.y), Math.Max(a.z, b.z));

        /// <summary>Ordre total (sert à calculer une intersection d'arête toujours dans le même sens).</summary>
        public static bool Less(Vec3d a, Vec3d b) =>
            a.x != b.x ? a.x < b.x : a.y != b.y ? a.y < b.y : a.z < b.z;
    }
}
