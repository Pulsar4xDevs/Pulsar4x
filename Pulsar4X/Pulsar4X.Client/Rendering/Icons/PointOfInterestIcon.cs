using System;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client;
public class PointOfInterestIcon : Icon
{
    public PointOfInterestIcon(IPosition positionDB, bool chartListed = false) : base(positionDB)
    {
        BasicShape(chartListed);
        OnPhysicsUpdate();
    }

    void BasicShape(bool chartListed)
    {
        //For now we're just going to use a simple cheveron to represent ships, make something fancier in the future
        //by somone who has some design mojo.
        byte r = 115;
        byte g = 115;
        byte b = 115;
        byte a = 165;
        Vector2[] points = {
            new Vector2() { X = 0, Y = 5 },
            new Vector2() { X = 5, Y = 0 },
            new Vector2() { X = 0, Y = -5 },
            new Vector2() { X = -5, Y = 0 },
            new Vector2() { X = 0, Y = 5 }
        };

        SDL.Color colour = new SDL.Color() { R = r, G = g, B = b, A = a };
        Shapes.Add(new Shape() { Points = points, Color = colour });
        if (!chartListed)
            return;

        Vector2[] mark = {
            new Vector2() { X = 7, Y = 9 },
            new Vector2() { X = 11, Y = 9 },
            new Vector2() { X = 11, Y = 5 },
            new Vector2() { X = 7, Y = 5 },
            new Vector2() { X = 7, Y = 9 }
        };
        SDL.Color gold = new SDL.Color() { R = 212, G = 175, B = 55, A = 220 };
        Shapes.Add(new Shape() { Points = mark, Color = gold });
    }

    public override void OnFrameUpdate(Matrix matrix, Camera camera)
    {

        var mirrorMatrix = Matrix.IDMirror(true, false);
        var scaleMatrix = Matrix.IDScale(Scale, Scale);
        var rotateMatrix = Matrix.IDRotate(Heading - Math.PI * 0.5);//because the icons were done facing up, but angles are referenced from the right

        var shipMatrix = mirrorMatrix * scaleMatrix * rotateMatrix;

        var pos = camera.ViewCoordinateV2_m(WorldPosition_m);
        ViewScreenPos = new SDL.Point { X = Camera.SaturateToInt(pos.X), Y = Camera.SaturateToInt(pos.Y) };

        DrawShapes = new Shape[this.Shapes.Count];
        for (int i = 0; i < Shapes.Count; i++)
        {
            var shape = Shapes[i];
            Vector2[] drawPoints = new Vector2[shape.Points.Length];
            for (int i2 = 0; i2 < shape.Points.Length; i2++)
            {
                var tranlsatedPoint = shipMatrix.TransformD(shape.Points[i2].X, shape.Points[i2].Y);
                drawPoints[i2] = new Vector2() { X = pos.X + tranlsatedPoint.X, Y = pos.Y + tranlsatedPoint.Y };
            }
            DrawShapes[i] = new Shape() { Points = drawPoints, Color = shape.Color };
        }
    }
}