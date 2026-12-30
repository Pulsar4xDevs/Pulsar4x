using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Ships.Hulls;

/// <summary>A place on a part where another meets it, metres in the part's own frame. <see cref="Up"/> is what the other is levelled by.</summary>
public sealed record HullPoint(string Id, Vec3d Position, Vec3d Normal, Vec3d Up)
{
    public static HullPoint Of(string id, Vec3d position, Vec3d normal)
    {
        normal = normal.Normalized();
        // Level, or for one that points straight up or down, across.
        var up = Math.Abs(normal.Z) < 0.9 ? new Vec3d(0, 0, 1) : new Vec3d(0, -Math.Sign(normal.Z), 0);
        return new HullPoint(id, position, normal, (up - normal * up.Dot(normal)).Normalized());
    }
}

/// <summary>What a component design is on a ship built from hull sections: a section, a part that goes inside one, or a part that stands on the skin.</summary>
public static class HullParts
{
    /// <summary>The sides a component can stand on the hull by (<see cref="Api.ShipHullNode.Point"/>).</summary>
    public const string Belly = "belly", Fore = "fore", Aft = "aft", Root = "root";

    public static bool IsSection(ComponentDesign design) => design.HasAttribute<HullSectionAtb>();

    public static bool IsThruster(ComponentDesign design) => design.HasAttribute<NewtonionThrustAtb>();

    /// <summary>A component that goes inside a hull section, by its template's Shape.Placement: tanks, bridges, quarters, reactors. The rest stand on the skin.</summary>
    public static bool GoesInside(ComponentDesign design, ModDataStore? data)
        => !IsSection(design) && LayoutRules.ClassifyKind(ShipDesignLayout.SlotInput("part", design, data)) == LayoutMountKind.Internal;

    /// <summary>A solar array that closes round a section as a collar, its panels standing out all round.</summary>
    public static bool IsCollar(ComponentDesign design) => SolarArrayModel.Of(design) is { Array.Panels: > 1 };

    /// <summary>The part's own length, width and height, metres.</summary>
    public static Vec3d SizeOf(ComponentDesign design, ModDataStore? data)
    {
        if (SolarArrayModel.Of(design) is { } array)
            return array.SizeM;
        var (length, width, height) = ShipDesignLayout.OwnSizeOf(design, data);
        return new Vec3d(length, width, height);
    }

    /// <summary>
    /// The sides a component can stand by on <paramref name="face"/> of a section, the usual one first. On the side of the hull a sensor looks
    /// straight out and a panel stands on its edge; everything else lies along the ship. On an end face it points the way it would fore,
    /// and an engine fires aft.
    /// </summary>
    public static IReadOnlyList<HullPoint> Grips(ComponentDesign design, string face, ModDataStore? data)
    {
        var half = SizeOf(design, data) * 0.5;
        Vec3d fore = Vec3d.Fore, up = new(0, 0, 1);
        var belly = new HullPoint(Belly, -up * half.Z, -up, fore);
        var foreEnd = new HullPoint(Fore, fore * half.X, fore, up);
        var aftEnd = new HullPoint(Aft, -fore * half.X, -fore, up);
        if (IsThruster(design))
            return face == SectionShape.Side ? new[] { belly, foreEnd } : new[] { foreEnd, belly };
        var array = SolarArrayModel.Of(design);
        if (array is { Array.Panels: 1 } || array == null && ShipDesignLayout.CategoryOf(design) == CoreCategory.Solar)
        {
            // Its chord lies along the ship.
            double hub = array?.HubM.Y - array?.HubDiameterM / 2 ?? -half.Y;
            return new[] { new HullPoint(Root, new Vec3d(0, hub, 0), new Vec3d(0, -1, 0), fore), aftEnd, foreEnd };
        }
        if (array != null)
            return new[] { aftEnd, foreEnd };
        bool looksOut = ShipDesignLayout.IsScanner(design, ShipDesignLayout.CategoryOf(design));
        return looksOut || face != SectionShape.Side ? new[] { aftEnd, belly, foreEnd } : new[] { belly, aftEnd, foreEnd };
    }

    /// <summary>Whether it is a round body, that fills a round hull (its shape's form is a cylinder).</summary>
    public static bool IsRound(ComponentDesign design, ModDataStore? data)
        => ShipDesignLayout.ShapeOf(design, data) is var shape && (shape.Form == Shapes.ZoneForm.Cylinder || shape.Form == null && IsThruster(design));
}
