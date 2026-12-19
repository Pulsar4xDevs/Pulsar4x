using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Storage;

namespace Pulsar4X.Weapons;

/// <summary>
/// The damage-engine scene for a strike on a colony: the colony's whole side cut (<see cref="ColonySceneBuilder"/>), every
/// installation standing on regolith and bedrock, with the columns that were struck carrying the slot of the installation
/// each was struck on (see docs/plans/space-to-ground-combat.md).
/// <para>Frame: X east along the street, Y up, the ground's surface at Y = 0; a strike comes down (-Y), drifting along X.
/// The scene stands in the body's gravity and air (<see cref="ColonySceneBuilder.Environment"/>).
/// Big blocks on coarse cells: the engine refines round each hit.</para>
/// <para>The ground blocks (<see cref="RegolithSlot"/>, <see cref="RockSlot"/>) are not installations: their health is not kept.</para>
/// </summary>
public sealed class ColonyStrikeSite
{
    public const string SliceId = ColonySceneBuilder.SideSliceId;
    public const string RegolithSlot = ColonySceneBuilder.RegolithSlot;
    public const string RockSlot = ColonySceneBuilder.RockSlot;

    /// <summary>Limits of <see cref="BuildingSize"/>, the size an aimed shot must land in.</summary>
    public const double MinSideM = 3;
    public const double MaxWidthM = 16;
    public const double MaxHeightM = 10;
    /// <summary>How far up the incoming line the entry point sits above the struck facility's top, metres.</summary>
    public const double StandoffM = 20;

    public ColonySideCut Cut { get; }
    public ShipScene Scene { get; }
    /// <summary>Every installation slot the scene's blocks carry, with its health now.</summary>
    public IReadOnlyDictionary<string, float> Health { get; }

    readonly IReadOnlyDictionary<string, string> _names;

    ColonyStrikeSite(ColonySideCut cut, ShipScene scene, IReadOnlyDictionary<string, float> health, IReadOnlyDictionary<string, string> names)
    {
        Cut = cut;
        Scene = scene;
        Health = health;
        _names = names;
    }

    /// <summary>
    /// The size an aimed shot must land in (<see cref="GroundStrike.PickTarget"/>), not the facility in the scene, which is the
    /// layout footprint. From <paramref name="volumeM3"/>: height the cube root (held to <see cref="MinSideM"/>..<see cref="MaxHeightM"/>),
    /// width the square footprint that holds the volume at that height (held to <see cref="MinSideM"/>..<see cref="MaxWidthM"/>).
    /// </summary>
    public static (double WidthM, double HeightM) BuildingSize(double volumeM3)
    {
        double v = volumeM3 > 0 && double.IsFinite(volumeM3) ? volumeM3 : MinSideM * MinSideM * MinSideM;
        double h = Math.Clamp(Math.Cbrt(v), MinSideM, MaxHeightM);
        double w = Math.Clamp(Math.Sqrt(v / h), MinSideM, MaxWidthM);
        return (w, h);
    }

    /// <summary>
    /// The strike scene of <paramref name="colony"/>. Each column holding a slot of <paramref name="struck"/> carries that slot
    /// (the first named, when one column holds several struck installations), so the engine's health for it is that
    /// installation's; the other columns carry their first installation's slot.
    /// </summary>
    public static ColonyStrikeSite Build(Entity colony, IEnumerable<string> struck)
    {
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            throw new ArgumentException("The colony has no installations.", nameof(colony));
        var data = colony.Manager?.Game?.StartingGameData ?? new ModDataStore();
        var cut = ColonySideCut.Of(ColonyLayoutBuilder.Build(instances, data));
        var slotOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var slot in struck)
        {
            if (cut.Find(slot) is { } found)
                slotOf.TryAdd(found.Cell.SlotIds[0], slot);
        }
        colony.TryGetDataBlob<CargoStorageDB>(out var cargo);
        var scene = ColonySceneBuilder.Build(cut, data, cargo, "colony:" + colony.Id, slotOf, ColonySceneBuilder.Environment(colony, cut),
            ColonySceneBuilder.RegolithAt(colony));
        var health = new Dictionary<string, float>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var block in scene.Slices[0].Blocks)
        {
            if (!health.ContainsKey(block.SlotId) && instances.BySlot.TryGetValue(block.SlotId, out var installation))
            {
                health[block.SlotId] = installation.HealthPercent;
                names[block.SlotId] = installation.Design.Name;
            }
        }
        return new ColonyStrikeSite(cut, scene, health, names);
    }

    /// <summary>
    /// <paramref name="hit"/> aimed at the installation in <paramref name="slotId"/>, <paramref name="lateralM"/> east of its
    /// column's middle (held on the column), coming in along its own <see cref="ImpactGeometry.Direction"/> from
    /// <see cref="StandoffM"/> up the line above the facility's top. A blast enters at its burst point, its
    /// <see cref="BlastHit.StandoffM"/> up the line. An installation not in the cut is aimed at the street's middle.
    /// </summary>
    public DamageEvent Aim(DamageEvent hit, string slotId, double lateralM)
    {
        var dir = hit.Impact.Direction;
        if (dir == Vec3d.Zero)
            dir = new Vec3d(0, -1, 0);
        double x = 0, top = Cut.TopM;
        if (Cut.Find(slotId) is { } found)
        {
            double half = found.Lot.Lot.Footprint.LengthM / 2;
            x = found.Cell.CentreX + Math.Clamp(lateralM, -half, half);
            top = found.Lot.Elevation.TopM;
        }
        double up = hit is BlastHit blast ? Math.Max(0.5, blast.StandoffM) : StandoffM;
        var entry = new Vec3d(x - dir.X * up, top - dir.Y * up, 0);
        return hit with { Impact = new ImpactGeometry(SliceId, entry, dir) };
    }

    /// <summary>A slot's name in the replay's slot table.</summary>
    public string SlotName(string slot) => slot switch
    {
        RegolithSlot => "Regolith",
        RockSlot => "Bedrock",
        _ => _names.TryGetValue(slot, out var name) ? name : slot,
    };
}
