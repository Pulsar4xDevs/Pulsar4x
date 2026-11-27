using System;

namespace Pulsar4X.Orbital
{
    /// <summary>
    /// A basic 3d (homogeneous 4x4) matrix and functions.
    /// To use: create Identity matrices for the operation you want to do,
    /// ie: rotateX, rotateY, -RotateX, then multiply those identity matrces together.
    /// from there, do a Transform on the product of the above with a Vector3.
    /// A value type with inline fields: building, multiplying and transforming allocate nothing.
    /// Rows are X (M11..M14), Y (M21..M24), Z (M31..M34), W (M41..M44); a vector is a column
    /// (x, y, z, 1), as before. <c>default</c> is the zero matrix (the old array version had no
    /// usable default); use <see cref="Identity"/> or <see cref="IDMatrix"/>.
    /// </summary>
    public readonly struct Matrix3d : IEquatable<Matrix3d>
    {
        public readonly double M11, M12, M13, M14;
        public readonly double M21, M22, M23, M24;
        public readonly double M31, M32, M33, M34;
        public readonly double M41, M42, M43, M44;

        public static readonly Matrix3d Identity = new Matrix3d(1);

        /// <summary>Diagonal matrix: <paramref name="single"/> on the diagonal, zero elsewhere.</summary>
        public Matrix3d(double single)
            : this(single, 0, 0, 0,
                   0, single, 0, 0,
                   0, 0, single, 0,
                   0, 0, 0, single)
        {
        }

        public Matrix3d(double m11, double m12, double m13, double m14,
                        double m21, double m22, double m23, double m24,
                        double m31, double m32, double m33, double m34,
                        double m41, double m42, double m43, double m44)
        {
            M11 = m11; M12 = m12; M13 = m13; M14 = m14;
            M21 = m21; M22 = m22; M23 = m23; M24 = m24;
            M31 = m31; M32 = m32; M33 = m33; M34 = m34;
            M41 = m41; M42 = m42; M43 = m43; M44 = m44;
        }

        /// <summary>Element at <paramref name="row"/>, <paramref name="column"/> (0-3 each).</summary>
        public double this[int row, int column]
        {
            get
            {
                switch (row * 4 + column)
                {
                    case 0: return M11; case 1: return M12; case 2: return M13; case 3: return M14;
                    case 4: return M21; case 5: return M22; case 6: return M23; case 7: return M24;
                    case 8: return M31; case 9: return M32; case 10: return M33; case 11: return M34;
                    case 12: return M41; case 13: return M42; case 14: return M43; case 15: return M44;
                    default: throw new IndexOutOfRangeException();
                }
            }
        }

        public static Matrix3d IDMatrix() => Identity;

        public static Matrix3d IDRotateZ(double theta)
        {
            double c = Math.Cos(theta), s = Math.Sin(theta);
            return new Matrix3d(
                c, s, 0, 0,
                -s, c, 0, 0,
                0, 0, 1, 0,
                0, 0, 0, 1);
        }

        public static Matrix3d IDRotateX(double theta)
        {
            double c = Math.Cos(theta), s = Math.Sin(theta);
            return new Matrix3d(
                1, 0, 0, 0,
                0, c, -s, 0,
                0, s, c, 0,
                0, 0, 0, 1);
        }

        public static Matrix3d IDRotateY(double theta)
        {
            double c = Math.Cos(theta), s = Math.Sin(theta);
            return new Matrix3d(
                c, s, 0, 0,
                0, 1, 0, 0,
                -s, 0, c, 0,
                0, 0, 0, 1);
        }

        public static Matrix3d IDScale(double x, double y, double z)
        {
            return new Matrix3d(
                x, 0, 0, 0,
                0, y, 0, 0,
                0, 0, z, 0,
                0, 0, 0, 1);
        }

        public static Matrix3d IDTranslate(double x, double y, double z)
        {
            return new Matrix3d(
                1, 0, 0, x,
                0, 1, 0, y,
                0, 0, 1, z,
                0, 0, 0, 1);
        }

        /// <summary>
        /// Dot product of left matrix dot right matrix.
        /// Each element sums its four products left to right, as the array version did.
        /// </summary>
        /// <param name="l"> lefthand matrix</param>
        /// <param name="r"> righthand matrix</param>
        public static Matrix3d operator *(in Matrix3d l, in Matrix3d r)
        {
            return new Matrix3d(
                l.M11 * r.M11 + l.M12 * r.M21 + l.M13 * r.M31 + l.M14 * r.M41,
                l.M11 * r.M12 + l.M12 * r.M22 + l.M13 * r.M32 + l.M14 * r.M42,
                l.M11 * r.M13 + l.M12 * r.M23 + l.M13 * r.M33 + l.M14 * r.M43,
                l.M11 * r.M14 + l.M12 * r.M24 + l.M13 * r.M34 + l.M14 * r.M44,

                l.M21 * r.M11 + l.M22 * r.M21 + l.M23 * r.M31 + l.M24 * r.M41,
                l.M21 * r.M12 + l.M22 * r.M22 + l.M23 * r.M32 + l.M24 * r.M42,
                l.M21 * r.M13 + l.M22 * r.M23 + l.M23 * r.M33 + l.M24 * r.M43,
                l.M21 * r.M14 + l.M22 * r.M24 + l.M23 * r.M34 + l.M24 * r.M44,

                l.M31 * r.M11 + l.M32 * r.M21 + l.M33 * r.M31 + l.M34 * r.M41,
                l.M31 * r.M12 + l.M32 * r.M22 + l.M33 * r.M32 + l.M34 * r.M42,
                l.M31 * r.M13 + l.M32 * r.M23 + l.M33 * r.M33 + l.M34 * r.M43,
                l.M31 * r.M14 + l.M32 * r.M24 + l.M33 * r.M34 + l.M34 * r.M44,

                l.M41 * r.M11 + l.M42 * r.M21 + l.M43 * r.M31 + l.M44 * r.M41,
                l.M41 * r.M12 + l.M42 * r.M22 + l.M43 * r.M32 + l.M44 * r.M42,
                l.M41 * r.M13 + l.M42 * r.M23 + l.M43 * r.M33 + l.M44 * r.M43,
                l.M41 * r.M14 + l.M42 * r.M24 + l.M43 * r.M34 + l.M44 * r.M44);
        }

        /// <summary>Multiply this 4x4 matrix by the column (x, y, z, 1); returns x, y, z.</summary>
        public Vector3 Transform(in Vector3 vector)
        {
            return new Vector3(
                M11 * vector.X + M12 * vector.Y + M13 * vector.Z + M14,
                M21 * vector.X + M22 * vector.Y + M23 * vector.Z + M24,
                M31 * vector.X + M32 * vector.Y + M33 * vector.Z + M34);
        }

        public bool Equals(Matrix3d other) =>
            M11 == other.M11 && M12 == other.M12 && M13 == other.M13 && M14 == other.M14 &&
            M21 == other.M21 && M22 == other.M22 && M23 == other.M23 && M24 == other.M24 &&
            M31 == other.M31 && M32 == other.M32 && M33 == other.M33 && M34 == other.M34 &&
            M41 == other.M41 && M42 == other.M42 && M43 == other.M43 && M44 == other.M44;

        public override bool Equals(object? obj) => obj is Matrix3d other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(HashCode.Combine(M11, M12, M13, M14, M21, M22, M23, M24),
                             HashCode.Combine(M31, M32, M33, M34, M41, M42, M43, M44));

        public static bool operator ==(in Matrix3d a, in Matrix3d b) => a.Equals(b);
        public static bool operator !=(in Matrix3d a, in Matrix3d b) => !a.Equals(b);
    }
}
