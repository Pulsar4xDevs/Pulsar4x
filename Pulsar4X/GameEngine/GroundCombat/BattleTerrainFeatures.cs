using System.Collections.Generic;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>Which water, or lava, covers a cell of the ground, as <see cref="BattleTerrainMaker"/> made it.</summary>
public enum TerrainWater : byte
{
    None,
    River,
    Lake,
    Sea,
    /// <summary>A river or a lake that is frozen.</summary>
    Frozen,
    Lava,
}

/// <summary>The middle line of a river as it was laid, map metres, and its half width at the water line.</summary>
public sealed record TerrainRiver(IReadOnlyList<Vec2d> Centreline, double HalfWidthM, SurfaceKind Kind);

/// <summary>
/// A road of the map, map metres, cell by cell from where it comes in at <see cref="From"/> (on the edge of the map) to where it
/// goes, <see cref="To"/> (the objective). <see cref="Bridge"/> says, point by point, where it is over water.
/// </summary>
public sealed record TerrainRoad(IReadOnlyList<Vec2d> Points, IReadOnlyList<bool> Bridge, Vec2d From, Vec2d To);

/// <summary>
/// What <see cref="BattleTerrainMaker"/> knew while it made the ground and the cells alone do not keep: which water each cell is part of,
/// the rivers' middle lines and widths, and the roads as lines with their ends.
/// </summary>
public sealed record BattleTerrainFeatures(TerrainWater[] Water, IReadOnlyList<TerrainRiver> Rivers, IReadOnlyList<TerrainRoad> Roads);
