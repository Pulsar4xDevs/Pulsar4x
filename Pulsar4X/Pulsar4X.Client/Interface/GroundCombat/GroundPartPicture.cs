using System;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// The weapon or engine of the kit designer in 3D, with the mouse on it. The model is made again only for another shape, and painted only when that or
/// the camera has changed.
/// </summary>
internal sealed class GroundPartPicture : IDisposable
{
    internal static readonly Vector3 PartColour = new(0.47f, 0.52f, 0.40f);

    readonly GroundRaster3D _raster = new();
    readonly GroundRasterTexture _texture = new("GroundPartPicture");
    readonly GroundModelCamera _camera = new();
    GroundPartShape? _shape;
    GroundModel3D _model = null!;
    (int, int, int) _painted;

    /// <summary>Test hooks: where on the screen it was last drawn, and how often it has made a model and painted one.</summary>
    internal Vector2 OriginForTest { get; private set; }
    internal int MadeForTest { get; private set; }
    internal int PaintedForTest { get; private set; }

    public void Display(GroundPartShape shape, Vector2 size)
    {
        int wide = Math.Max(1, (int)size.X), high = Math.Max(1, (int)size.Y);
        size = new Vector2(wide, high);
        if (shape != _shape)
        {
            // A slider leaves the view as it is; another sort of part is looked at afresh.
            bool afresh = _shape == null || (_shape.Kind, _shape.Carried) != (shape.Kind, shape.Carried);
            _shape = shape;
            _model = GroundModel3D.MakePart(shape);
            MadeForTest++;
            if (afresh)
                Open(_camera, shape);
        }
        _camera.Look(_model, size);

        var origin = OriginForTest = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##ground-part-picture", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle | ImGuiButtonFlags.MouseButtonRight);
        bool hovered = ImGui.IsItemHovered();
        var io = ImGui.GetIO();
        if (ImGui.IsItemActive() && io.MouseDelta != Vector2.Zero)
        {
            // As in the ground unit designer.
            if (ImGui.IsMouseDown(ImGuiMouseButton.Right))
                _camera.Orbit(io.MouseDelta);
            else
                _camera.Pan(io.MouseDelta);
        }
        if (hovered && io.MouseWheel != 0)
        {
            ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
            _camera.Zoom(io.MouseWheel);
        }
        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            Open(_camera, shape);

        if (_painted != (wide, high, _camera.Version))
        {
            _painted = (wide, high, _camera.Version);
            PaintedForTest++;
            Paint(_raster, _camera, _model, wide, high);
            _texture.Upload(_raster);
        }
        var dl = ImGui.GetWindowDrawList();
        _texture.Draw(dl, origin);
        dl.AddRect(origin, origin + size, Kit.U32(Kit.Line), 4);
    }

    /// <summary>With the muzzle to the right and a little from ahead. What hangs under an aircraft is seen from its side, or the rack would hide it.</summary>
    internal static void Open(GroundModelCamera camera, GroundPartShape shape) => camera.Open(shape.Carried ? -70 : -55, shape.Carried ? 18 : shape.Kind is GroundPartForm.Rack or GroundPartForm.Pod ? 3 : 24);

    internal static void Paint(GroundRaster3D raster, GroundModelCamera camera, GroundModel3D model, int wide, int high)
    {
        raster.Begin(camera, wide, high, true, () =>
        {
            foreach (var face in model.Faces)
            {
                var colour = GroundModel3D.Colour(face.Paint, PartColour);
                // As in a battle, but with the sun on the side that is looked at first.
                raster.Solid(face.A, face.B, face.C, face.Paint == GroundPaint.Lens ? colour : colour * (GroundRelief.Light(face.Normal * new Vector3(-1, -1, 1)) * 1.15f));
            }
        });
        raster.Paint();
    }

    public void Dispose() => _texture.Dispose();
}
