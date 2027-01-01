using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Industry;
using Pulsar4X.Modding;

namespace Pulsar4X.Storage;

/// <summary>
/// The room a fuel takes in a tank comes from the material it is made of, so cargo and the damage scenes agree: every good of the
/// fuel store gets its <see cref="Pulsar4X.Blueprints.ProcessedMaterialBlueprint.VolumePerUnit"/> from its PartMat's density, or from
/// its parts' when it is a mix.
/// </summary>
internal static class FuelVolumes
{
    /// <summary>
    /// Sets the fuels' volumes from the data merged so far. <see cref="ModLoader"/> calls it after each mod and scenario, so the last
    /// call has everything, whatever file or mod the fuel and its PartMat came from. A fuel with no PartMat (a mod's) keeps its own volume.
    /// </summary>
    internal static void Derive(ModDataStore data)
    {
        foreach (var fuel in data.ProcessedMaterials.Values.Where(m => m.CargoTypeID == CoreIds.FuelStorage))
            if (VolumePerKg(fuel, data) is { } volume)
                fuel.VolumePerUnit = fuel.MassPerUnit * volume;
    }

    /// <summary>m^3 of a kilogram: of the good's PartMat, or of its parts side by side (they add their volumes). Null when a density is not given.</summary>
    internal static double? VolumePerKg(ProcessedMaterial good, ModDataStore data)
    {
        if (good.Composition is not { Count: > 0 } mix)
            return DensityOf(good.PartMatUniqueID, data) is { } density ? 1 / density : null;
        double volume = 0, parts = mix.Values.Sum();
        if (!(parts > 0))
            return null;
        foreach (var (id, fraction) in mix)
        {
            if (DensityOf(id, data) is not { } density)
                return null;
            volume += fraction / parts / density;
        }
        return volume;
    }

    static double? DensityOf(string? partMatId, ModDataStore data)
        => partMatId != null && data.ParticleMaterials.TryGetValue(partMatId, out var partMat) && partMat.Density > 0 ? partMat.Density : null;
}
