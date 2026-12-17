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
}

/// <summary>
/// A ship design as a 3D model for the system map, ship frame (+X nose, +Y port, +Z out of the plan), the same frame and
/// origin as <see cref="ShipView.HullOutlineM"/>. <see cref="Coarse"/> for a ship a few dozen pixels long, <see cref="Fine"/>
/// closer in. A triangle's part is <see cref="Hull"/> or an <see cref="ExternalPartKind"/> (a part that shows outside the
/// hull). <see cref="HullColour"/> is the armour's colour on the map (its <c>MapColour</c> in mod data), before any tint.
/// </summary>
public sealed record ShipMapModel(Mesh3D Coarse, Mesh3D Fine, byte HullR, byte HullG, byte HullB)
{
    /// <summary>The part of a hull triangle.</summary>
    public const byte Hull = 255;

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
}

/// <summary>
/// A shuttlebay laid across the ship (a door on each side), in a model's frame (metres): the bay's centre
/// (<paramref name="X"/>, <paramref name="Y"/>, <paramref name="Z"/>), its length along the ship, width across it and height,
/// <paramref name="DoorY"/> the hull's outer face beside it (|Y| of the doors), its volume (m³) and its design's transfer rate (kg/s).
/// </summary>
public sealed record ShuttleBay(double X, double Y, double Z, double LengthM, double WidthM, double HeightM, double DoorY, double VolumeM3,
    double RateKgS);

/// <summary>
/// One engine's exhaust nozzle, in a model's frame (metres): the centre of its lip (<paramref name="X"/>, <paramref name="Y"/>,
/// <paramref name="Z"/>), the unit direction the exhaust leaves along (<paramref name="AftX"/>, <paramref name="AftY"/>,
/// <paramref name="AftZ"/>, away from the ship), and the lip's radius.
/// </summary>
public sealed record EngineNozzle(double X, double Y, double Z, double AftX, double AftY, double AftZ, double RadiusM);
