using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client
{


    /// <summary>
    /// 2D affine transform as a 3x3 matrix (row vectors: X, Y, Z = translation).
    /// A struct of nine doubles: matrices are built per icon per frame, and as a class holding
    /// three arrays this was the client's largest source of garbage.
    /// <c>new Matrix()</c> is the identity; <c>default(Matrix)</c> is all zeros, so don't use that.
    /// </summary>
    public struct Matrix
    {
        // Row X, row Y, row Z (translation).
        double x0, x1, x2;
        double y0, y1, y2;
        double z0, z1, z2;

        public Matrix()
        {
            x0 = 1; x1 = 0; x2 = 0;
            y0 = 0; y1 = 1; y2 = 0;
            z0 = 0; z1 = 0; z2 = 1;
        }

        /// <summary>A linear map (no translation): a point (x, y) goes to (x * x0 + y * y0, x * x1 + y * y1).</summary>
        public static Matrix FromLinear(double x0, double x1, double y0, double y1)
        {
            return new Matrix { x0 = x0, x1 = x1, y0 = y0, y1 = y1 };
        }

        public static Matrix IDScale(double scaleX, double scaleY)
        {
            return new Matrix { x0 = scaleX, y1 = scaleY };
        }

        public static Matrix IDTranslate(double translateX, double tranlsateY)
        {
            return new Matrix { z0 = translateX, z1 = tranlsateY };
        }

        public static Matrix IDMirror(bool x, bool y)
        {
            Matrix matrix = new Matrix();
            if (y)
                matrix.x0 = -1;
            if (x)
                matrix.y1 = -1;

            return matrix;
        }


        public static Matrix IDRotate(double radians)
        {
            double cos = Math.Cos(radians);
            double sin = Math.Sin(radians);
            return new Matrix
            {
                x0 = cos, x1 = -sin,
                y0 = sin, y1 = cos,
            };
        }

        public static Matrix IDRotate90Deg()
        {
            return new Matrix { x0 = 0, x1 = -1, y0 = 1, y1 = 0 };
        }

        public static Matrix IDRotate180Deg()
        {
            return new Matrix { x0 = -1, y1 = -1 };
        }

        public static Matrix IDRotate270Deg()
        {
            return new Matrix { x0 = 0, x1 = 1, y0 = -1, y1 = 0 };
        }

        public static Matrix operator *(Matrix matrixA, Matrix matrixB)
        {
            Matrix a = matrixA, b = matrixB;
            return new Matrix
            {
                x0 = a.x0 * b.x0 + a.x1 * b.y0 + a.x2 * b.z0,
                x1 = a.x0 * b.x1 + a.x1 * b.y1 + a.x2 * b.z1,
                x2 = a.x0 * b.x2 + a.x1 * b.y2 + a.x2 * b.z2,

                y0 = a.y0 * b.x0 + a.y1 * b.y0 + a.y2 * b.z0,
                y1 = a.y0 * b.x1 + a.y1 * b.y1 + a.y2 * b.z1,
                y2 = a.y0 * b.x2 + a.y1 * b.y2 + a.y2 * b.z2,

                z0 = a.z0 * b.x0 + a.z1 * b.y0 + a.z2 * b.z0,
                z1 = a.z0 * b.x1 + a.z1 * b.y1 + a.z2 * b.z1,
                z2 = a.z0 * b.x2 + a.z1 * b.y2 + a.z2 * b.z2,
            };
        }



        public Orbital.Vector2 TransformToVector2(double itemx, double itemy)
        {
            Orbital.Vector2 newpoint2 = new Orbital.Vector2();
            newpoint2.X = x0 * itemx + y0 * itemy + z0 * 1;
            newpoint2.Y = x1 * itemx + y1 * itemy + z1 * 1;
            return newpoint2;
        }
        public Orbital.Vector2 TransformToVector2(Orbital.Vector2 vector)
        {
            Orbital.Vector2 newpoint2 = new Orbital.Vector2();
            newpoint2.X = x0 * vector.X + y0 * vector.Y + z0 * 1;
            newpoint2.Y = x1 * vector.X + y1 * vector.Y + z1 * 1;
            return newpoint2;
        }
        public Orbital.Vector2[] TransformToVector2(ICollection<Orbital.Vector2> vectors)
        {
            Orbital.Vector2[] newpoints = new Orbital.Vector2[vectors.Count];
            int i = 0;
            foreach (var point in vectors)
            {
                newpoints[i] = new Orbital.Vector2()
                {
                    X = x0 * point.X + y0 * point.Y + z0 * 1,
                    Y = x1 * point.X + y1 * point.Y + z1 * 1,
                };
                i++;
            }
            return newpoints;
        }

        public SDL.Point TransformToSDL_Point(double itemx, double itemy)
        {
            /*
            SDL.SDL_Point newPoint = new SDL.SDL_Point();
            var newPointd = TransformD(itemx, itemy);
            newPoint.x = (int)newPointd.X;
            newPoint.y = (int)newPointd.Y;
            return newPoint;
            */
            SDL.Point newPoint = new SDL.Point();
            newPoint.X = (int)(x0 * itemx + y0 * itemy + z0 * 1);
            newPoint.Y = (int)(x1 * itemx + y1 * itemy + z1 * 1);
            return newPoint;


        }

        public SDL.Point[] TransformToSDL_Point(ICollection<SDL.Point> points)
        {
            SDL.Point[] newPoints = new SDL.Point[points.Count];
            int i = 0;
            foreach (var item in points)
            {
                newPoints[i] = TransformToSDL_Point(item.X, item.Y);
                i++;
            }
            return newPoints;
        }

        public SDL.Point[] TransformToSDL_Point(ICollection<Orbital.Vector2> points)
        {
            SDL.Point[] newPoints = new SDL.Point[points.Count];
            int i = 0;
            foreach (var item in points)
            {
                newPoints[i] = TransformToSDL_Point(item.X, item.Y);
                i++;
            }
            return newPoints;
        }

        public Vector2 TransformD(Vector2 point)
        {
            return TransformD(point.X, point.Y);
        }

        public Vector2 TransformD(double itemx, double itemy)
        {
            Vector2 newpoint2 = new Vector2();
            newpoint2.X = x0 * itemx + y0 * itemy + z0 * 1;
            newpoint2.Y = x1 * itemx + y1 * itemy + z1 * 1;
            return newpoint2;
        }

        public Vector2[] Transform(ICollection<Vector2> points)
        {
            Vector2[] newPoints = new Vector2[points.Count];
            int i = 0;
            foreach (var item in points)
            {
                newPoints[i] = TransformD(item);
                i++;
            }
            return newPoints;
        }
    }
}
