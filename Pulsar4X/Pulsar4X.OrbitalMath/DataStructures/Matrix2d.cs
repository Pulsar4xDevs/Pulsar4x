using System;
using System.Collections.Generic;

namespace Pulsar4X.Orbital
{
    /// <summary>
    /// A 2d homogeneous (3x3) matrix. Rows are X (M11..M13), Y (M21..M23), Z (M31..M33); a point
    /// (x, y, 1) is a row vector on the left, so translation lives in the Z row, as before.
    /// A value type (it was a class): <c>new Matrix2d()</c> is still the identity, but
    /// <c>default(Matrix2d)</c> and fresh array elements are the zero matrix. Nothing compared one
    /// to null or shared one by reference when this changed (2026-11-28).
    /// </summary>
    public readonly struct Matrix2d : IEquatable<Matrix2d>
    {
        public readonly double M11, M12, M13;
        public readonly double M21, M22, M23;
        public readonly double M31, M32, M33;

        public static readonly Matrix2d Identity = new Matrix2d();

        /// <summary>The identity, as the class's field initialisers gave.</summary>
        public Matrix2d()
            : this(1, 0, 0,
                   0, 1, 0,
                   0, 0, 1)
        {
        }

        public Matrix2d(double m11, double m12, double m13,
                        double m21, double m22, double m23,
                        double m31, double m32, double m33)
        {
            M11 = m11; M12 = m12; M13 = m13;
            M21 = m21; M22 = m22; M23 = m23;
            M31 = m31; M32 = m32; M33 = m33;
        }

        /// <summary>Element at <paramref name="row"/>, <paramref name="column"/> (0-2 each).</summary>
        public double this[int row, int column]
        {
            get
            {
                switch (row * 3 + column)
                {
                    case 0: return M11; case 1: return M12; case 2: return M13;
                    case 3: return M21; case 4: return M22; case 5: return M23;
                    case 6: return M31; case 7: return M32; case 8: return M33;
                    default: throw new IndexOutOfRangeException();
                }
            }
        }

        public static Matrix2d IDScale(double scaleX, double scaleY)
        {
            return new Matrix2d(
                scaleX, 0, 0,
                0, scaleY, 0,
                0, 0, 1);
        }

        public static Matrix2d IDTranslate(double translateX, double tranlsateY)
        {
            return new Matrix2d(
                1, 0, 0,
                0, 1, 0,
                translateX, tranlsateY, 1);
        }

        public static Matrix2d IDMirror(bool x, bool y)
        {
            // As before: y flips the X row, x flips the Y row.
            return new Matrix2d(
                y ? -1 : 1, 0, 0,
                0, x ? -1 : 1, 0,
                0, 0, 1);
        }

        public static Matrix2d IDRotate(double radians)
        {
            double c = Math.Cos(radians), s = Math.Sin(radians);
            return new Matrix2d(
                c, -s, 0,
                s, c, 0,
                0, 0, 1);
        }

        public static Matrix2d IDRotate90Deg()
        {
            return new Matrix2d(
                0, -1, 0,
                1, 0, 0,
                0, 0, 1);
        }

        public static Matrix2d IDRotate180Deg()
        {
            return new Matrix2d(
                -1, 0, 0,
                0, -1, 0,
                0, 0, 1);
        }

        public static Matrix2d IDRotate270Deg()
        {
            return new Matrix2d(
                0, 1, 0,
                -1, 0, 0,
                0, 0, 1);
        }

        public static Matrix2d operator *(in Matrix2d a, in Matrix2d b)
        {
            return new Matrix2d(
                a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31,
                a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32,
                a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33,

                a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31,
                a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32,
                a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33,

                a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31,
                a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32,
                a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33);
        }

        public Vector2 Transform(in Vector2 point)
        {
            return Transform(point.X, point.Y);
        }

        public Vector2 Transform(double itemx, double itemy)
        {
            Vector2 newpoint2 = new Vector2();
            newpoint2.X = M11 * itemx + M21 * itemy + M31 * 1;
            newpoint2.Y = M12 * itemx + M22 * itemy + M32 * 1;
            return newpoint2;
        }

        public Vector2[] Transform(ICollection<Vector2> points)
        {
            Vector2[] newPoints = new Vector2[points.Count];
            int i = 0;
            foreach (var item in points)
            {
                newPoints[i] = Transform(item);
                i++;
            }
            return newPoints;
        }

        public bool Equals(Matrix2d other) =>
            M11 == other.M11 && M12 == other.M12 && M13 == other.M13 &&
            M21 == other.M21 && M22 == other.M22 && M23 == other.M23 &&
            M31 == other.M31 && M32 == other.M32 && M33 == other.M33;

        public override bool Equals(object? obj) => obj is Matrix2d other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(HashCode.Combine(M11, M12, M13, M21, M22), HashCode.Combine(M23, M31, M32, M33));

        public static bool operator ==(in Matrix2d a, in Matrix2d b) => a.Equals(b);
        public static bool operator !=(in Matrix2d a, in Matrix2d b) => !a.Equals(b);
    }
}
