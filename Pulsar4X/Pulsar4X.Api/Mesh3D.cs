using System.Collections.Generic;

namespace Pulsar4X.Api;

/// <summary>
/// A triangle mesh in a model's own frame, metres. <see cref="Points"/> are the corners as flat x, y, z;
/// <see cref="Triangles"/> three corner indices each, counter-clockwise seen from outside; <see cref="Normals"/> each
/// triangle's outward unit normal as flat x, y, z; <see cref="Parts"/> what each triangle belongs to (the model says).
/// </summary>
public sealed record Mesh3D(float[] Points, int[] Triangles, float[] Normals, byte[] Parts)
{
    public int TriangleCount => Triangles.Length / 3;

    /// <summary>Where each triangle's three corners are in its texture (six numbers a triangle, u and v), when the model has its own
    /// texture coordinates; null when it has none. NaN for a triangle without.</summary>
    public float[]? Uvs { get; init; }

    /// <summary>
    /// Each triangle's own colour (<see cref="MeshColour"/>), when some of the model's triangles have one; null when none has.
    /// 0 for a triangle drawn in its part's colour.
    /// </summary>
    public uint[]? Colours { get; init; }

    /// <summary>Which of the model's parts each triangle is of, from 1, beside <see cref="Colours"/>; 0 for none.</summary>
    public ushort[]? Modules { get; init; }
}

/// <summary>A triangle's own colour in <see cref="Mesh3D.Colours"/>: red, green and blue, and what kind of face it is.</summary>
public static class MeshColour
{
    /// <summary>A plain face of its own colour.</summary>
    public const uint Plain = 1u << 24;
    /// <summary>A face in the part's main colour: on the map it is drawn in the hull's colour (all but an engine's and a solar array's) and wears the livery.</summary>
    public const uint Body = 2u << 24;
    /// <summary>Beside <see cref="Body"/>: a darker or a paler shade of the part's main colour, which the map keeps as a shade of the hull's.</summary>
    public const uint Dark = 1u << 28, Pale = 2u << 28;
    /// <summary>
    /// Beside <see cref="Face"/>: a part's skin that detail stands on (windows, hatches, gauges). The map has no depth buffer and sorts each
    /// triangle by its depth, so it sorts such a face by its farthest corner: whatever is raised over it then always comes after it.
    /// </summary>
    public const uint Backed = 4u << 24;

    public static uint Of(float r, float g, float b, uint face) => face | (Byte(r) << 16) | (Byte(g) << 8) | Byte(b);
    /// <summary>What kind of face it is: <see cref="Plain"/> or <see cref="Body"/>.</summary>
    public static uint Face(uint colour) => colour & 0x03000000u;
    /// <summary>Whether a face is <see cref="Backed"/>.</summary>
    public static bool IsBacked(uint colour) => (colour & Backed) != 0;
    /// <summary>A <see cref="Body"/> face's shade: 0, <see cref="Dark"/> or <see cref="Pale"/>.</summary>
    public static uint Shade(uint colour) => colour & 0xF0000000u;
    public static (float R, float G, float B) Rgb(uint colour) => ((colour >> 16 & 255) / 255f, (colour >> 8 & 255) / 255f, (colour & 255) / 255f);
    static uint Byte(float v) => (uint)System.Math.Clamp(v * 255f + 0.5f, 0f, 255f);
}

/// <summary>
/// A ship design as a 3D model for the system map, ship frame (+X nose, +Y port, +Z out of the plan), the same frame and
/// origin as <see cref="ShipView.HullOutlineM"/>. <see cref="Coarse"/> for a ship a few dozen pixels long, <see cref="Fine"/>
/// closer in. A triangle's part is <see cref="Hull"/> or an <see cref="ExternalPartKind"/> (a part that shows outside the
/// hull). <see cref="HullColour"/> is the armour's colour on the map (its <c>MapColour</c> in mod data), before any tint.
/// </summary>
public sealed record ShipMapModel(Mesh3D Coarse, Mesh3D Fine, byte HullR, byte HullG, byte HullB)
{
    /// <summary>
    /// Between <see cref="Coarse"/> and <see cref="Fine"/>: the parts as in <see cref="Fine"/>, with less of their small detail. Null when
    /// the model has none.
    /// </summary>
    public Mesh3D? Mid { get; init; }

    /// <summary>The part of a hull triangle.</summary>
    public const byte Hull = 255;

    /// <summary>
    /// The part of a closed bay door's triangle (shuttlebay rework 1219): armour, drawn as the hull, set a little in from the skin.
    /// The map draws these unless the ship's shuttles are flying.
    /// </summary>
    public const byte DoorClosed = 247;

    /// <summary>The part of an open bay door leaf's triangle: drawn as the hull while the ship's shuttles fly, instead of <see cref="DoorClosed"/>.</summary>
    public const byte DoorOpen = 246;

    /// <summary>Whether a triangle of <paramref name="part"/> is drawn with the doors <paramref name="doorsOpen"/>.</summary>
    public static bool Shown(byte part, bool doorsOpen) => part switch
    {
        DoorClosed => !doorsOpen,
        DoorOpen => doorsOpen,
        _ => true,
    };

    /// <summary>Whether a part is the hull or a door (both in the armour's colour).</summary>
    public static bool IsArmour(byte part) => part is Hull or DoorClosed or DoorOpen;

    /// <summary>
    /// The exhaust nozzles of the design's engines, ship frame like the meshes: where each plume leaves and which way it points.
    /// Empty when the design has none. The map draws a plume from each while the engines fire.
    /// </summary>
    public IReadOnlyList<EngineNozzle> Nozzles { get; init; } = System.Array.Empty<EngineNozzle>();

    /// <summary>
    /// The design's shuttlebays, ship frame like the meshes. Empty when it has none. The map's cargo shuttles leave and come back
    /// through their doors while the ship moves cargo.
    /// </summary>
    public IReadOnlyList<ShuttleBay> ShuttleBays { get; init; } = System.Array.Empty<ShuttleBay>();

    /// <summary>
    /// Shuttlebay rework 1219: where a visiting shuttle hovers to unload, ship frame: right outside each cargo hold's hatch
    /// (<see cref="DockingPoint.Fuel"/> false) and beside each fuel tank (true). Empty when the design has none.
    /// </summary>
    public IReadOnlyList<DockingPoint> DockingPoints { get; init; } = System.Array.Empty<DockingPoint>();
}

/// <summary>
/// A spot a visiting cargo shuttle hovers at to unload (<see cref="ShipMapModel.DockingPoints"/>), in a model's frame (metres): just
/// outside a cargo hatch or a fuel tank on the port (<paramref name="Side"/> +1) or starboard (-1) side.
/// </summary>
public sealed record DockingPoint(double X, double Y, double Z, int Side, bool Fuel)
{
    /// <summary>
    /// Refuelling job: a fuel point's refuelling node, where the hull's skin is beside the tank (signed, the point's side): the node is
    /// at (<see cref="X"/>, this, <see cref="Z"/>). Null for a cargo hatch's point (or when not known: the point's own Y).
    /// </summary>
    public double? HullY { get; init; }
}

/// <summary>
/// A shuttlebay laid across the ship (a door on each side), in a model's frame (metres): the bay's centre
/// (<paramref name="X"/>, <paramref name="Y"/>, <paramref name="Z"/>), its length along the ship, width across it and height,
/// <paramref name="DoorY"/> the hull's outer face beside it (|Y| of the doors), its volume (m³) and its design's transfer rate (kg/s).
/// Shuttlebay rework 1219: how many shuttles it carries and of which class (1 Light, 2 Standard, 3 Long-range; 0 for a bay with
/// no shuttles of its own, a colony crate), each shuttle's length, its doors' size, and the X of each door column along the ship.
/// </summary>
public sealed record ShuttleBay(double X, double Y, double Z, double LengthM, double WidthM, double HeightM, double DoorY, double VolumeM3,
    double RateKgS)
{
    public int ShuttleCount { get; init; }
    public int ShuttleClass { get; init; }
    /// <summary>A shuttle's length, metres (0: worked out from the bay's volume, as before).</summary>
    public double ShuttleLengthM { get; init; }
    public double DoorWidthM { get; init; }
    public double DoorHeightM { get; init; }
    /// <summary>Decks of shuttles (door leaves stacked in each door column).</summary>
    public int Decks { get; init; } = 1;
    /// <summary>The middle of each door column along the ship (X, model frame), aft to fore; empty: the bay's middle.</summary>
    public IReadOnlyList<double> DoorXs { get; init; } = System.Array.Empty<double>();
}

/// <summary>
/// One engine's exhaust nozzle, in a model's frame (metres): the centre of its lip (<paramref name="X"/>, <paramref name="Y"/>,
/// <paramref name="Z"/>), the unit direction the exhaust leaves along (<paramref name="AftX"/>, <paramref name="AftY"/>,
/// <paramref name="AftZ"/>, away from the ship), and the lip's radius.
/// </summary>
public sealed record EngineNozzle(double X, double Y, double Z, double AftX, double AftY, double AftZ, double RadiusM);
