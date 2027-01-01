using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.Salvage;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// Slice H (docs/plans/thrumbrood-combat-plan.md): the organic Shape of each organ, in place of the mechanical Shape block of the
/// basemod template its attribute comes from (<see cref="ThrumbroodSettings.OrganTemplates"/>). Each organ keeps that template's
/// placement and envelope, so the body's layout (slice B: where an organ sits, which face it touches, the carapace round it) is as
/// before; only the zones change: rounded sacs, domed tubes, pits and membranes (two zones each, Welded as a machine's are).
/// The shapes live in engine code, not basemod templates: a start that unlocks every template would otherwise offer organs to the
/// players' designers. An organ with no entry here (none today) falls back to the default box.
/// </summary>
public static class ThrumbroodShapes
{
    /// <summary>The organic shape of an organ's design (its <see cref="ComponentDesign.TemplateName"/> is the organ id), or null.</summary>
    public static ComponentShapeSpec? Of(ComponentDesign design)
        => ReverseEngineering.IsOrgan(design) && ByOrgan.TryGetValue(design.TemplateName, out var shape) ? shape : null;

    /// <summary>Organ id → shape. Placement and envelope as the template in OrganTemplates (mandibles and brood-sac, which have none: inside, 1.2).</summary>
    public static readonly IReadOnlyDictionary<string, ComponentShapeSpec> ByOrgan = new Dictionary<string, ComponentShapeSpec>
    {
        // solarArray: on the surface, port and starboard
        ["solar-skin"] = Shape(ShapeExposure.Surface, ShapeFaces.Port | ShapeFaces.Starboard, 0, 0.25, 0.05, ZoneForm.Cuboid,
            Zone("membrane", ZoneOp.Disc, 0, 1, 1, null),
            Zone("veins", ZoneOp.Rect, 0.45, 0.1, 1, null)),
        ["solar-fins"] = Shape(ShapeExposure.Surface, ShapeFaces.Port | ShapeFaces.Starboard, 0, 0.25, 0.05, ZoneForm.Cuboid,
            Zone("fin-membrane", ZoneOp.Disc, 0, 1, 1, null),
            Zone("fin-rays", ZoneOp.Rect, 0, 0.15, 0.6, null)),
        // ion-engine: through the hull, aft
        ["ion-drive"] = Shape(ShapeExposure.External, ShapeFaces.Aft, 0, 1.5, null, ZoneForm.Sphere,
            Zone("siphon", ZoneOp.Bell, 0, 0.35, 0.6, ZoneForm.Bell),
            Zone("bladder", ZoneOp.Disc, 0.3, 0.7, 1, ZoneForm.Sphere)),
        // plasma-engine: through the hull, aft, aspect 3.0
        ["plasma-drive"] = Shape(ShapeExposure.External, ShapeFaces.Aft, 0, 3.0, null, ZoneForm.Cylinder,
            Zone("plasma-nozzle", ZoneOp.Bell, 0, 0.25, 0.85, ZoneForm.Bell),
            Zone("pinch-sac", ZoneOp.Disc, 0.25, 0.75, 0.9, ZoneForm.Sphere)),
        // battery-bank: inside
        ["energy-store"] = Shape(ShapeExposure.Internal, ShapeFaces.None, 0, 1.5, 0.6, ZoneForm.Sphere,
            Zone("sac-wall", ZoneOp.Shell, 0, 1, 1, ZoneForm.Sphere, thickness: 0.1),
            Zone("electrocytes", ZoneOp.Disc, 0.1, 0.8, 0.8, ZoneForm.Sphere)),
        // no template: the default box's place, inside
        ["mandibles"] = Shape(ShapeExposure.Internal, ShapeFaces.None, 0, 1.2, null, ZoneForm.Cylinder,
            Zone("jaw-muscle", ZoneOp.Disc, 0, 0.6, 1, ZoneForm.Sphere),
            Zone("jaws", ZoneOp.Rect, 0.55, 0.45, 0.7, ZoneForm.Cylinder, domed: true)),
        // passive-sensor: through the hull, fore, 120°
        ["sensor-pits"] = Shape(ShapeExposure.External, ShapeFaces.Fore, 120, 1.0, null, ZoneForm.Cylinder,
            Zone("nerve-knot", ZoneOp.Disc, 0, 0.6, 0.8, ZoneForm.Sphere),
            Zone("pit", ZoneOp.Disc, 0.6, 0.4, 1, ZoneForm.Cylinder, dish: true)),
        // general-cargo-hold: inside, with its side doors (the creature's own wall opens)
        ["gut"] = Shape(ShapeExposure.Internal, ShapeFaces.None, 0, 1.5, 0.8, ZoneForm.Sphere,
            Zone("gut-wall", ZoneOp.Shell, 0, 1, 1, ZoneForm.Sphere, thickness: 0.08),
            Zone("contents", ZoneOp.Disc, 0.08, 0.84, 0.84, ZoneForm.Sphere, contents: "cargo"),
            sideDoors: true),
        // railgun: through the hull, fore and sides, 180°
        ["spine-launcher"] = Shape(ShapeExposure.External, ShapeFaces.Fore | ShapeFaces.Port | ShapeFaces.Starboard, 180, 6.0, 0.6, ZoneForm.Cylinder,
            Zone("spine-sac", ZoneOp.Disc, 0, 0.35, 1, ZoneForm.Sphere),
            Zone("quill", ZoneOp.Rect, 0.3, 0.7, 0.35, ZoneForm.Cylinder, domed: true)),
        // point-defence-mount: through the hull, fore and sides, 270°
        ["heat-vents"] = Shape(ShapeExposure.External, ShapeFaces.Fore | ShapeFaces.Port | ShapeFaces.Starboard, 270, 3.0, 0.6, ZoneForm.Cylinder,
            Zone("gland", ZoneOp.Disc, 0, 0.45, 1, ZoneForm.Sphere),
            Zone("vent", ZoneOp.Rect, 0.4, 0.6, 0.45, ZoneForm.Cylinder, domed: true)),
        // no template (the marker organ): the default box's place, inside
        ["brood-sac"] = Shape(ShapeExposure.Internal, ShapeFaces.None, 0, 1.2, null, ZoneForm.Sphere,
            Zone("sac-wall", ZoneOp.Shell, 0, 1, 1, ZoneForm.Sphere, thickness: 0.08),
            Zone("brood", ZoneOp.Disc, 0.1, 0.8, 0.84, ZoneForm.Sphere)),
        // laser-weapon: through the hull, fore and sides, 270°
        ["resonance-crown"] = Shape(ShapeExposure.External, ShapeFaces.Fore | ShapeFaces.Port | ShapeFaces.Starboard, 270, 3.0, 0.6, ZoneForm.Cylinder,
            Zone("resonator", ZoneOp.Rect, 0, 0.6, 0.6, ZoneForm.Cylinder, domed: true),
            Zone("crown", ZoneOp.Disc, 0.55, 0.45, 1, ZoneForm.Sphere, round: true)),
        // jump-drive: inside
        ["jump-organ"] = Shape(ShapeExposure.Internal, ShapeFaces.None, 0, 1.5, 0.8, ZoneForm.Sphere,
            Zone("caul", ZoneOp.Shell, 0, 1, 1, ZoneForm.Sphere, thickness: 0.1),
            Zone("fold-node", ZoneOp.Disc, 0.2, 0.6, 0.8, ZoneForm.Sphere, round: true)),
        // reactor: inside
        ["reactor-organ"] = Shape(ShapeExposure.Internal, ShapeFaces.None, 0, 1.5, null, ZoneForm.Sphere,
            Zone("rind", ZoneOp.Shell, 0, 1, 1, ZoneForm.Sphere, thickness: 0.12),
            Zone("furnace", ZoneOp.Disc, 0.15, 0.7, 0.76, ZoneForm.Sphere)),
    };

    static ComponentShapeSpec Shape(ShapeExposure exposure, ShapeFaces faces, double clearArcDeg, double aspect, double? height, ZoneForm form,
        ShapeZone outer, ShapeZone inner, bool sideDoors = false)
        => new()
        {
            Envelope = new ShapeEnvelope { Aspect = aspect, Height = height },
            Placement = new ShapePlacement { Exposure = exposure, Faces = faces, ClearArcDeg = clearArcDeg, SideDoors = sideDoors },
            Form = form,
            Zones = new List<ShapeZone> { outer, inner },
        };

    static ShapeZone Zone(string id, ZoneOp op, double x, double w, double h, ZoneForm? form,
        double thickness = 0, string? contents = null, bool domed = false, bool dish = false, bool round = false)
        => new()
        {
            Id = id, Op = op, X = x, W = w, H = h, Form = form, Thickness = thickness, Contents = contents,
            Domed = domed, Dish = dish, Round = round,
        };
}
