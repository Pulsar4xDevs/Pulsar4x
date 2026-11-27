using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// Matrix3d / Matrix2d became allocation-free value types (2026-11-28). These compare them with
    /// verbatim copies of the array versions (Legacy*, below) within 1e-12.
    /// </summary>
    [TestFixture]
    public class MatrixValueTypeTests
    {
        const double Tol = 1e-12;
        static readonly double[] Angles = { 0, 0.3, -1.1, Math.PI / 2, Math.PI, 2.5, -2.9, 4.0, 6.2 };
        static readonly Vector3[] Vectors =
        {
            new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, 1),
            new Vector3(3.5, -2.25, 7.0), new Vector3(-1.5e11, 4.2e10, -3.3e9), new Vector3(29780.5, -1234.25, 17.0),
        };

        static void Same(Vector3 expected, Vector3 actual, string what)
        {
            double scale = Math.Max(1, expected.Length());
            Assert.That((actual - expected).Length(), Is.LessThanOrEqualTo(Tol * scale), what + $": {expected} vs {actual}");
        }

        static IEnumerable<(string, Matrix3d, LegacyMatrix3d)> Pairs3d()
        {
            yield return ("identity", Matrix3d.IDMatrix(), LegacyMatrix3d.IDMatrix());
            yield return ("diag 2.5", new Matrix3d(2.5), new LegacyMatrix3d(2.5));
            yield return ("scale", Matrix3d.IDScale(2, -3, 0.5), LegacyMatrix3d.IDScale(2, -3, 0.5));
            yield return ("translate", Matrix3d.IDTranslate(100, -20, 3), LegacyMatrix3d.IDTranslate(100, -20, 3));
            foreach (var a in Angles)
            {
                yield return ($"rotX {a}", Matrix3d.IDRotateX(a), LegacyMatrix3d.IDRotateX(a));
                yield return ($"rotY {a}", Matrix3d.IDRotateY(a), LegacyMatrix3d.IDRotateY(a));
                yield return ($"rotZ {a}", Matrix3d.IDRotateZ(a), LegacyMatrix3d.IDRotateZ(a));
            }
        }

        [Test]
        public void Matrix3d_RotationsScaleTranslate_TransformLikeTheArrayVersion()
        {
            int n = 0;
            foreach (var (name, m, legacy) in Pairs3d())
                foreach (var v in Vectors)
                {
                    Same(legacy.Transform(v), m.Transform(v), name);
                    n++;
                }
            Assert.That(n, Is.EqualTo((4 + 3 * Angles.Length) * Vectors.Length));
        }

        [Test]
        public void Matrix3d_Products_MatchTheArrayVersion_ElementByElement()
        {
            var list = new List<(string, Matrix3d, LegacyMatrix3d)>(Pairs3d());
            foreach (var (an, a, la) in list)
                foreach (var (bn, b, lb) in list)
                {
                    var p = a * b;
                    var lp = la * lb;
                    for (int r = 0; r < 4; r++)
                        for (int c = 0; c < 4; c++)
                            Assert.That(p[r, c], Is.EqualTo(lp.Get(r, c)).Within(Tol), $"{an} * {bn} [{r},{c}]");
                    foreach (var v in Vectors)
                        Same(lp.Transform(v), p.Transform(v), $"({an} * {bn}) x v");
                }
            // The orbit chain used by ProgradeToStateVector.
            var chain = Matrix3d.IDRotateZ(-0.7) * Matrix3d.IDRotateX(2.9) * Matrix3d.IDRotateZ(-1.3) * Matrix3d.IDRotateZ(-4.4);
            var lchain = LegacyMatrix3d.IDRotateZ(-0.7) * LegacyMatrix3d.IDRotateX(2.9) * LegacyMatrix3d.IDRotateZ(-1.3) * LegacyMatrix3d.IDRotateZ(-4.4);
            foreach (var v in Vectors)
                Same(lchain.Transform(v), chain.Transform(v), "orbit chain");
            Assert.That(Matrix3d.Identity, Is.EqualTo(Matrix3d.IDMatrix()));
            Assert.That(default(Matrix3d)[3, 3], Is.EqualTo(0), "default is the zero matrix");
        }

        [Test]
        public void Matrix3d_BuildMultiplyTransform_DoesNotAllocate()
        {
            var v = new Vector3(1, 2, 3);
            double sink = Run(v);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
                sink += Run(v);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.EqualTo(0), $"allocated {allocated} bytes ({sink:E1})");

            static double Run(Vector3 v)
            {
                var m = Matrix3d.IDRotateZ(-0.4) * Matrix3d.IDRotateX(0.2) * Matrix3d.IDRotateZ(1.0) * Matrix3d.IDTranslate(1, 2, 3);
                var m2 = Matrix2d.IDTranslate(-1, 2) * Matrix2d.IDRotate(0.3) * Matrix2d.IDTranslate(1, -2);
                return m.Transform(v).X + m2.Transform(new Vector2(v.X, v.Y)).Y;
            }
        }

        static IEnumerable<(string, Matrix2d, LegacyMatrix2d)> Pairs2d()
        {
            yield return ("new (identity)", new Matrix2d(), new LegacyMatrix2d());
            yield return ("scale", Matrix2d.IDScale(2, -0.5), LegacyMatrix2d.IDScale(2, -0.5));
            yield return ("translate", Matrix2d.IDTranslate(100, -7), LegacyMatrix2d.IDTranslate(100, -7));
            yield return ("mirror x", Matrix2d.IDMirror(true, false), LegacyMatrix2d.IDMirror(true, false));
            yield return ("mirror y", Matrix2d.IDMirror(false, true), LegacyMatrix2d.IDMirror(false, true));
            yield return ("mirror xy", Matrix2d.IDMirror(true, true), LegacyMatrix2d.IDMirror(true, true));
            yield return ("rot90", Matrix2d.IDRotate90Deg(), LegacyMatrix2d.IDRotate90Deg());
            yield return ("rot180", Matrix2d.IDRotate180Deg(), LegacyMatrix2d.IDRotate180Deg());
            yield return ("rot270", Matrix2d.IDRotate270Deg(), LegacyMatrix2d.IDRotate270Deg());
            foreach (var a in Angles)
                yield return ($"rot {a}", Matrix2d.IDRotate(a), LegacyMatrix2d.IDRotate(a));
        }

        [Test]
        public void Matrix2d_AllBuildersAndProducts_MatchTheClassVersion()
        {
            var pts = new List<Vector2>();
            foreach (var v in Vectors)
                pts.Add(new Vector2(v.X, v.Y));
            var list = new List<(string, Matrix2d, LegacyMatrix2d)>(Pairs2d());
            foreach (var (an, a, la) in list)
            {
                var got = a.Transform(pts);
                var want = la.Transform(pts);
                for (int k = 0; k < pts.Count; k++)
                    Assert.That((got[k] - want[k]).Length(), Is.LessThanOrEqualTo(Tol * Math.Max(1, want[k].Length())), an);
                foreach (var (bn, b, lb) in list)
                {
                    var p = a * b;
                    var lp = la * lb;
                    foreach (var q in pts)
                    {
                        var g = p.Transform(q);
                        var w = lp.Transform(q);
                        Assert.That((g - w).Length(), Is.LessThanOrEqualTo(Tol * Math.Max(1, w.Length())), $"{an} * {bn}");
                    }
                }
            }
            // Draw.RotatePointAround's chain.
            var o = new Vector2(5, -3);
            var m = Matrix2d.IDTranslate(-o.X, -o.Y) * Matrix2d.IDRotate(-0.8) * Matrix2d.IDTranslate(o.X, o.Y);
            var lm = LegacyMatrix2d.IDTranslate(-o.X, -o.Y) * LegacyMatrix2d.IDRotate(-0.8) * LegacyMatrix2d.IDTranslate(o.X, o.Y);
            Assert.That((m.Transform(new Vector2(9, 4)) - lm.Transform(new Vector2(9, 4))).Length(), Is.LessThanOrEqualTo(Tol * 10));
            Assert.That(new Matrix2d(), Is.EqualTo(Matrix2d.Identity));
        }
    }

    // ---- verbatim copies of the pre-2026-11-28 array implementations, the reference ----

    /// <summary>
    /// A basic 3d matrix class and functions.
    /// To use: create Identity matrices for the operation you want to do,
    /// ie: rotateX, rotateY, -RotateX, then multiply those identity matrces together.
    /// from there, do a Translate on the product of the above with a Vector3d. 
    /// </summary>
    internal struct LegacyMatrix3d
    {
        double[] X;// = new double[4] { 1, 0, 0, 0 };
        double[] Y;// = new double[4] { 0, 1, 0, 0 };
        double[] Z;// = new double[4] { 0, 0, 1, 0 };
        double[] W;// = new double[4] { 0, 0, 0, 1 };

        public LegacyMatrix3d(double single)
        {
            X = new double[4] { single, 0, 0, 0 };
            Y = new double[4] { 0, single, 0, 0 };
            Z = new double[4] { 0, 0, single, 0 };
            W = new double[4] { 0, 0, 0, single };
        }


        internal double Get(int r, int c) => Row(r)[c];

        double[] Row(int row)
        {
            if (row == 0)
                return X;
            if (row == 1)
                return Y;
            if (row == 2)
                return Z;
            if (row == 3)
                return W;
            else throw new IndexOutOfRangeException();
        }


        public static LegacyMatrix3d IDMatrix()
        {
            return new LegacyMatrix3d()
            {
                X = new double[4] { 1, 0, 0, 0 },
                Y = new double[4] { 0, 1, 0, 0 },
                Z = new double[4] { 0, 0, 1, 0 },
                W = new double[4] { 0, 0, 0, 1 }
            };

        }

        public static LegacyMatrix3d IDRotateZ(double theta)
        {

            return new LegacyMatrix3d()
            {
                X = new double[4] { Math.Cos(theta), Math.Sin(theta), 0, 0 },
                Y = new double[4] { -Math.Sin(theta), Math.Cos(theta), 0, 0 },
                Z = new double[4] { 0, 0, 1, 0 },
                W = new double[4] { 0, 0, 0, 1 }
            };
        }

        public static LegacyMatrix3d IDRotateX(double theta)
        {

            return new LegacyMatrix3d()
            {
                X = new double[4] { 1, 0, 0, 0 },
                Y = new double[4] { 0, Math.Cos(theta), -Math.Sin(theta), 0 },
                Z = new double[4] { 0, Math.Sin(theta), Math.Cos(theta), 0 },
                W = new double[4] { 0, 0, 0, 1 }
            };
        }

        public static LegacyMatrix3d IDRotateY(double theta)
        {

            return new LegacyMatrix3d()
            {
                X = new double[4] { Math.Cos(theta), Math.Sin(theta), 0, 0 },
                Y = new double[4] { 0, 1, 0, 0 },
                Z = new double[4] { -Math.Sin(theta), 0, Math.Cos(theta), 0 },
                W = new double[4] { 0, 0, 0, 1 }
            };
        }

        public static LegacyMatrix3d IDScale(double x, double y, double z)
        {
            return new LegacyMatrix3d()
            {
                X = new double[4] { x, 0, 0, 0 },
                Y = new double[4] { 0, y, 0, 0 },
                Z = new double[4] { 0, 0, z, 0 },
                W = new double[4] { 0, 0, 0, 1 }
            };
        }

        public static LegacyMatrix3d IDTranslate(double x, double y, double z)
        {
            return new LegacyMatrix3d()
            {
                X = new double[4] { 1, 0, 0, x },
                Y = new double[4] { 0, 1, 0, y },
                Z = new double[4] { 0, 0, 1, z },
                W = new double[4] { 0, 0, 0, 1 }
            };
        }

        /// <summary>
        /// Dot product of left matrix dot right matrix
        /// </summary>
        /// <param name="l"> lefthand matrix</param>
        /// <param name="r"> righthand matrix</param>
        /// <returns></returns>
        public static LegacyMatrix3d operator *(LegacyMatrix3d l, LegacyMatrix3d r)
        {

            LegacyMatrix3d newMatrix = new LegacyMatrix3d(1);

            //row0
            for (int i = 0; i < 4; i++)
            {
                newMatrix.X[i] = MultiplyRowbyColomn(l, r, 0, i);
            }

            //row1
            for (int i = 0; i < 4; i++)
            {
                newMatrix.Y[i] = MultiplyRowbyColomn(l, r, 1, i);
            }

            //row2
            for (int i = 0; i < 4; i++)
            {
                newMatrix.Z[i] = MultiplyRowbyColomn(l, r, 2, i);
            }

            //row3
            for (int i = 0; i < 4; i++)
            {
                newMatrix.W[i] = MultiplyRowbyColomn(l, r, 3, i);
            }

            return newMatrix;
        }



        static double MultiplyRowbyColomn(LegacyMatrix3d l, LegacyMatrix3d r, int lRow, int rColumn)
        {
            double value = 0;
            for (int i = 0; i < 4; i++)
            {
                value += l.Row(lRow)[i] * r.Row(i)[rColumn];
            }
            return value;
        }

        static double MultiplyRowbyColomn(LegacyMatrix3d l, Vector3 r, int lRow)
        {
            double[] rarray = new[] { r.X, r.Y, r.Z, 1 };
            double value = 0;
            for (int i = 0; i < 4; i++)
            {
                /*
                int ix = lRow;
                int iy = i;
                var rw = l.Row(ix);
                var colomnVal = rw[iy];
                //var colomnVal = l.Row(ix)[iy];
                value += colomnVal * rarray[i];
                */
                value += l.Row(lRow)[i] * rarray[i];
            }
            return value;
        }
        

        public Vector3 Transform(Vector3 vector)
        {
            //multiply a 4x4 matrx by a 3x1 vector;
            /*
            return new Vector3()
            {
                X = X[0] * vector.X + Y[0] * vector.Y + Z[0] * vector.Z + W[0] * 1,
                Y = X[1] * vector.X + Y[1] * vector.Y + Z[1] * vector.Z + W[1] * 1,
                Z = X[2] * vector.X + Y[2] * vector.Y + Z[2] * vector.Z + W[2] * 1
            };
            */
            return new Vector3()
            {
                X = MultiplyRowbyColomn(this, vector, 0),
                Y = MultiplyRowbyColomn(this, vector, 1),
                Z = MultiplyRowbyColomn(this, vector, 2),
            };
        }

    }


    internal class LegacyMatrix2d
    {
        double[] X = new double[3] { 1, 0, 0 };
        double[] Y = new double[3] { 0, 1, 0};
        double[] Z = new double[3] { 0, 0, 1};

        public static LegacyMatrix2d IDScale(double scaleX, double scaleY)
        {
            LegacyMatrix2d matrix = new LegacyMatrix2d()
            {
                X = new double[3] { scaleX, 0, 0 },
                Y = new double[3] { 0, scaleY, 0 },
                Z = new double[3] {0, 0, 1}
            };
            return matrix;
        }

        public static LegacyMatrix2d IDTranslate(double translateX, double tranlsateY)
        {
            LegacyMatrix2d matrix = new LegacyMatrix2d()
            {
                X = new double[3] { 1, 0, 0},
                Y = new double[3] { 0, 1, 0 },
                Z = new double[3] {translateX, tranlsateY, 1}
            };
            return matrix;
            
        }

        public static LegacyMatrix2d IDMirror(bool x, bool y)
        {
            LegacyMatrix2d matrix = new LegacyMatrix2d();
            if (y)
                matrix.X = new double[3] { -1, 0, 0 };
            if (x)
                matrix.Y = new double[3] { 0, -1, 0 };

            return matrix;
        }


        public static LegacyMatrix2d IDRotate(double radians)
        {
            LegacyMatrix2d matrix = new LegacyMatrix2d()
            {
                X = new double[3] { Math.Cos(radians), -Math.Sin(radians), 0 },
                Y = new double[3] { Math.Sin(radians), Math.Cos(radians), 0 },
                Z = new double[3] {0, 0, 1}
            };
            return matrix;
        }

        public static LegacyMatrix2d IDRotate90Deg()
        {
            LegacyMatrix2d matrix = new LegacyMatrix2d()
            {
                X = new double[3] { 0, -1, 0 },
                Y = new double[3] { 1, 0, 0  },
                Z = new double[3] { 0, 0, 1  },
            };
            return matrix;
        }

        public static LegacyMatrix2d IDRotate180Deg()
        {
            LegacyMatrix2d matrix = new LegacyMatrix2d()
            {
                X = new double[3] { -1,  0, 0 },
                Y = new double[3] {  0, -1, 0 },
                Z = new double[3] {  0,  0, 1},
            };
            return matrix;
        }

        public static LegacyMatrix2d IDRotate270Deg()
        {
            LegacyMatrix2d matrix = new LegacyMatrix2d()
            {
                X = new double[3] { 0, 1, 0 },
                Y = new double[3] { -1, 0, 0 },
                Z = new double[3] {0, 0, 1},
            };
            return matrix;
        }

        public static LegacyMatrix2d operator *(LegacyMatrix2d matrixA, LegacyMatrix2d matrixB)
        {
            LegacyMatrix2d newMatrix = new LegacyMatrix2d();
            newMatrix.X[0] = matrixA.X[0] * matrixB.X[0] + matrixA.X[1] * matrixB.Y[0] + matrixA.X[2] * matrixB.Z[0];
            newMatrix.X[1] = matrixA.X[0] * matrixB.X[1] + matrixA.X[1] * matrixB.Y[1] + matrixA.X[2] * matrixB.Z[1];
            newMatrix.X[2] = matrixA.X[0] * matrixB.X[2] + matrixA.X[1] * matrixB.Y[2] + matrixA.X[2] * matrixB.Z[2];

            newMatrix.Y[0] = matrixA.Y[0] * matrixB.X[0] + matrixA.Y[1] * matrixB.Y[0] + matrixA.Y[2] * matrixB.Z[0];
            newMatrix.Y[1] = matrixA.Y[0] * matrixB.X[1] + matrixA.Y[1] * matrixB.Y[1] + matrixA.Y[2] * matrixB.Z[1];
            newMatrix.Y[2] = matrixA.Y[0] * matrixB.X[2] + matrixA.Y[1] * matrixB.Y[2] + matrixA.Y[2] * matrixB.Z[2];
            
            newMatrix.Z[0] = matrixA.Z[0] * matrixB.X[0] + matrixA.Z[1] * matrixB.Y[0] + matrixA.Z[2] * matrixB.Z[0];
            newMatrix.Z[1] = matrixA.Z[0] * matrixB.X[1] + matrixA.Z[1] * matrixB.Y[1] + matrixA.Z[2] * matrixB.Z[1];
            newMatrix.Z[2] = matrixA.Z[0] * matrixB.X[2] + matrixA.Z[1] * matrixB.Y[2] + matrixA.Z[2] * matrixB.Z[2];
            return newMatrix;
        }



        public Vector2 Transform(Vector2 point)
        {
            return Transform(point.X, point.Y); 
        }

        public Vector2 Transform(double itemx, double itemy)
        {
            Vector2 newpoint2 = new Vector2();
            newpoint2.X = X[0] * itemx + Y[0] * itemy + Z[0] * 1;
            newpoint2.Y = X[1] * itemx + Y[1] * itemy + Z[1] * 1;
            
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
    }

}
