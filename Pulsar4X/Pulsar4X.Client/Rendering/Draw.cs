using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Drawing helpers class, inverts Y on drawcalls
    /// </summary>
    public static class DrawTools
    {

        /// <summary>
        /// Rotates a given point to a given angle.
        /// </summary>
        /// <returns>The point.</returns>
        /// <param name="point">Point.</param>
        /// <param name="angle">Angle.</param>
        public static Vector2 RotatePoint(Vector2 point, double angle)
        {
            Vector2 newPoint = new Vector2()
            {
                X = (point.X * Math.Cos(angle)) - (point.Y * Math.Sin(angle)),
                Y = (point.X * Math.Sin(angle)) + (point.Y * Math.Cos(angle))
            };
            return newPoint;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="point"></param>
        /// <param name="angle">in radians</param>
        /// <param name="orgin">rotate around this point</param>
        /// <returns></returns>
        public static Vector2 RotatePointAround(Vector2 point, double angle, Vector2 orgin)
        {

            var tmtx = Matrix2d.IDTranslate(-orgin.X, -orgin.Y);
            var rotmtx = Matrix2d.IDRotate(-angle);
            var tmtx2 = Matrix2d.IDTranslate(orgin.X, orgin.Y);

            var mtx = tmtx * rotmtx * tmtx2;
            return mtx.Transform(point);
        }
    }

    /*
    FIXME: Improve this.
    Maybe SDL_Vertex and SDL_RenderGeometry would be useful here?
    https://wiki.libsdl.org/SDL3/SDL_RenderGeometry
    */
    public interface IShape
    {
        bool Contains(System.Drawing.PointF point);
    }

    // TODO: Rename to "Polygon"
    /// <summary>
    /// A collection of points and a single color.
    /// </summary>
    public class Shape : IShape
    {
        public SDL.Color Color;    //could change due to entity changes.
        public Vector2[] Points = null!; //relative to the IconPosition. could change with entity changes.

        /// <summary>
        /// Even-odd (crossing number) point-in-polygon test. A ray is cast from
        /// <paramref name="point"/> towards -X; each polygon edge it crosses flips
        /// inside/outside. An edge counts when it spans the ray's Y with a half-open
        /// rule (one end strictly below, the other at or above), so a vertex lying
        /// exactly on the ray is counted once, and horizontal edges never count.
        /// </summary>
        public bool Contains(System.Drawing.PointF point)
        {
            bool inside = false;
            int count = Points.Length;
            for (int cur = 0, prev = count - 1; cur < count; prev = cur++)
            {
                Vector2 a = Points[cur];
                Vector2 b = Points[prev];

                bool spansRay = a.Y < point.Y
                    ? b.Y >= point.Y
                    : b.Y < point.Y && a.Y >= point.Y;
                if (!spansRay)
                    continue;

                // Where the edge's line meets y = point.Y: walk from a towards b by the
                // fraction t of the vertical distance.
                double t = (point.Y - a.Y) / (b.Y - a.Y);
                double crossingX = a.X + t * (b.X - a.X);
                if (crossingX < point.X)
                    inside = !inside;
            }
            return inside;
        }
    }

    public class ComplexShape
    {
        public Vector2 StartPoint;
        public Vector2[]? Points;
        public SDL.Color[]? Colors;
        public (int pointIndex, int colourIndex)[]? ColourChanges; //at Points[item1] we change to Colors[item2]
        public bool Scales;

    }

    internal class ElementItem
    {
        internal string? NameString;
        internal double DataItem;
        internal string DataString = "";
        internal ComplexShape? Shape;
        internal SDL.Color[]? Colour;
        internal SDL.Color[]? HighlightColour;
        internal bool IsEnabled = false;
        internal bool ShowLines = false;

        internal void SetHighlight(bool isHighlighted)
        {
            if(Shape == null) return;

            if (isHighlighted)
                Shape.Colors = HighlightColour;
            else
                Shape.Colors = Colour;
        }
    }

}
