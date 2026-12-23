using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Logistics;

namespace Pulsar4X.Storage;

/// <summary>
/// Cargo drop pods 1219: ordinary cargo packed into expendable drop pods while it was loaded onto a ship (the "Pack in drop pods" box of
/// Create Transfer). One unit is a pack of <see cref="UnitsPerPack"/> units of <see cref="Contents"/> and its share of the pod shell
/// (<see cref="DropPodPacking"/>): it weighs a tenth more than the goods or
/// upward, by the destination it was packed for (<see cref="DropPods.ShellShare"/>), and takes their hold space plus padding and the
/// shell's own (<see cref="DropPodPacking.PackVolumeM3"/>), never none. It always rides in the general cargo hold,
/// whatever hold the goods themselves need (fuel in drop pods is crates, not tankage).
/// <para>
/// It goes down like any drop pod (<see cref="DropPods"/>): from low orbit, one way, onto a colony with no Spaceport. Wherever it
/// reaches a colony (dropped, or through a Spaceport) it unpacks there into the goods (<see cref="DropPods.Unpack"/>) and the shells
/// are expended; dropped ones become scrap (<see cref="DropPods.ScrapShells"/>). Between ships it stays packed. A colony never holds packed cargo, so it is never lifted back up.
/// </para>
/// It has an id of its own, one per goods item and shell mass in a store (<see cref="For"/>), so it never merges with the open goods,
/// nor a load packed for Mars with one packed for Luna.
/// </summary>
public sealed class PackedCargo : ICargoable
{
    [JsonProperty] public int ID { get; private set; }

    /// <summary>The goods inside: the faction's library object, or the component instance.</summary>
    [JsonProperty] public ICargoable Contents { get; private set; } = null!;

    /// <summary>Units of <see cref="Contents"/> in one pack.</summary>
    [JsonProperty] public long UnitsPerPack { get; private set; }

    [JsonProperty] public string Name { get; private set; } = "";
    [JsonProperty] public long MassPerUnit { get; private set; }
    [JsonProperty] public double VolumePerUnit { get; private set; }

    public string CargoTypeID => CoreIds.GeneralStorage;

    public string UniqueID => "drop-pod-" + Contents.UniqueID;

    /// <summary>The goods' mass in one pack, kg (the rest of <see cref="MassPerUnit"/> is the pod shell).</summary>
    [JsonIgnore] public long ContentKgPerPack => UnitsPerPack * Contents.MassPerUnit;

    [JsonConstructor]
    PackedCargo()
    {
    }

    /// <summary>The pod shell on one pack, kg: the drop pod parts it took.</summary>
    [JsonIgnore] public long ShellKg => MassPerUnit - ContentKgPerPack;

    public PackedCargo(ICargoable contents, double shellShare = DropPodPacking.ShellShare)
    {
        ID = Game.GetEntityID();
        Contents = contents;
        UnitsPerPack = DropPodPacking.UnitsPerPack(contents.MassPerUnit);
        MassPerUnit = ContentKgPerPack + DropPodPacking.ShellKgPerPack(contents.MassPerUnit, shellShare);
        VolumePerUnit = DropPodPacking.PackVolumeM3(contents.MassPerUnit, contents.VolumePerUnit, shellShare);
        Name = contents.Name + " (packed)";
    }

    /// <summary>
    /// True when <paramref name="item"/> can be packed into drop pods: ordinary goods and ship components. Not colonists or prefab
    /// facilities (drop pods already), not the drop pod parts themselves, not a colony installation, not stored energy, a sealed
    /// shipment or something already packed.
    /// </summary>
    public static bool CanPack(ICargoable? item)
    {
        if (item == null || item.MassPerUnit <= 0 || item is PackedCargo or SpeciesCargo or ShipmentCargo or SealedLineCargo)
            return false;
        if (item.CargoTypeID is CoreIds.PassengerStorage or "battery-storage" || item.UniqueID == DropPodPacking.PartsId)
            return false;
        if (DropPods.DesignOf(item) is { } design)
            return !design.HasAttribute<DropPodAtb>() && !design.ComponentMountType.HasFlag(ComponentMountType.PlanetInstallation);
        return true;
    }

    /// <summary>A packed item <paramref name="store"/> already holds for <paramref name="contents"/>, or null.</summary>
    public static PackedCargo? In(CargoStorageDB store, ICargoable contents) => All(store, contents.ID).FirstOrDefault();

    /// <summary>The packed items <paramref name="store"/> holds for the goods with id <paramref name="contentsId"/>, one for each shell mass.</summary>
    public static List<PackedCargo> All(CargoStorageDB store, int contentsId)
        => store.TypeStores.TryGetValue(CoreIds.GeneralStorage, out var general)
            ? general.Cargoables.Values.OfType<PackedCargo>().Where(packed => packed.Contents.ID == contentsId).ToList()
            : new List<PackedCargo>();

    /// <summary>
    /// The item to pack <paramref name="contents"/> as for <paramref name="store"/>, with a shell of <paramref name="shellShare"/>: the
    /// one it already holds with that shell, or a new one.
    /// </summary>
    public static PackedCargo For(CargoStorageDB store, ICargoable contents, double shellShare)
    {
        long shell = DropPodPacking.ShellKgPerPack(contents.MassPerUnit, shellShare);
        return All(store, contents.ID).Find(packed => packed.ShellKg == shell) ?? new PackedCargo(contents, shellShare);
    }
}
