using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Storage;

namespace Pulsar4X.Industry;

/// <summary>Marks a facility as a sector specialist (plan §4.4): its production line gets <see cref="Sector"/>.</summary>
public class SectorAtb : IComponentDesignAttribute
{
    public string Sector { get; set; } = "";

    public SectorAtb() { }

    public SectorAtb(string sector)
    {
        Sector = sector ?? "";
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }
    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Sector";

    public string AtbDescription()
        => $"Specialist: {Sector} recipes at {Sectors.SpecialistPoints:0.#}x points and {Sectors.SpecialistEnergy:0.#}x energy; other recipes at {Sectors.OffSectorPoints:0.#}x points.";
}

/// <summary>
/// Sector specialists and recipe by-products (industry progression plan §4.3-4.5). A specialist line (a facility with a
/// <see cref="SectorAtb"/>) runs recipes of its sector at <see cref="SpecialistPoints"/> x points and <see cref="SpecialistEnergy"/> x
/// energy a job point, and anything else at <see cref="OffSectorPoints"/> x, so it never deadlocks a queue. A generalist line
/// (Refinery, Factory) runs every recipe at 1x. A finished batch adds its recipe's by-products and, for solid manufacturing,
/// its process scrap.
/// </summary>
public static class Sectors
{
    public const string Smelting = "smelting";
    public const string Chemical = "chemical";
    public const string Electronics = "electronics";
    /// <summary>Pressure vessels and precision assemblies (plan v3): the Precision Works.</summary>
    public const string Precision = "precision";
    /// <summary>Food, medical supplies and bioleached fertiliser (plan v3): Hydroponics and the Bio-lab.</summary>
    public const string Bio = "bio";
    /// <summary>Installations and Concrete (plan v3): the Construction Yard.</summary>
    public const string Construction = "construction";
    /// <summary>Explosives, missile parts and ordnance (plan v3): the Munitions Plant.</summary>
    public const string Munitions = "munitions";

    public const double SpecialistPoints = 1.5;
    public const double SpecialistEnergy = 0.8;
    public const double OffSectorPoints = 0.5;

    /// <summary>
    /// The sector of a job, or null: a recipe's own Sector tag; missile parts and assembled ordnance are munitions; an
    /// installation that is not also a ship component is construction.
    /// </summary>
    public static string? SectorOf(IConstructableDesign? design) => design switch
    {
        null => null,
        ProcessedMaterial m => string.IsNullOrEmpty(m.Sector) ? null : m.Sector,
        ComponentDesign c when c.ComponentMountType.HasFlag(ComponentMountType.Missile) => Munitions,
        Pulsar4X.Weapons.OrdnanceDesign => Munitions,
        // Cockpits, quarters and fuel tanks share the installation job type, but they are ship parts.
        ComponentDesign { IndustryTypeID: "installation-construction" } c when !c.ComponentMountType.HasFlag(ComponentMountType.ShipComponent) => Construction,
        _ => null,
    };

    /// <summary>Job points per line point: 1.5 for a specialist's own sector, 0.5 for its other recipes, 1 on a generalist.</summary>
    public static double PointFactor(IndustryAbilityDB.ProductionLine line, IConstructableDesign design)
    {
        if (string.IsNullOrEmpty(line.Sector))
            return 1;
        return SectorOf(design) == line.Sector ? SpecialistPoints : OffSectorPoints;
    }

    /// <summary>Energy share per job point: 0.8 for a specialist's own sector, else 1.</summary>
    public static double EnergyFactor(IndustryAbilityDB.ProductionLine line, IConstructableDesign design)
        => !string.IsNullOrEmpty(line.Sector) && SectorOf(design) == line.Sector ? SpecialistEnergy : 1;

    /// <summary>Kilograms of process scrap one batch of the recipe gives: ScrapShare x the input mass, rounded down.</summary>
    public static long ProcessScrapKg(ProcessedMaterial recipe, Func<string, long> massOf)
    {
        if (recipe.ScrapShare is not double share || share <= 0 || recipe.ResourceCosts == null)
            return 0;
        double input = recipe.ResourceCosts.Sum(kv => kv.Value * (double)massOf(kv.Key));
        return (long)Math.Floor(input * share + 1e-9);
    }

    /// <summary>
    /// Adds a finished batch's by-products and process scrap (blended by the inputs' mass shares). What does not fit is lost.
    /// </summary>
    internal static void AddByProducts(Entity colony, CargoStorageDB storage, ProcessedMaterial recipe)
    {
        if ((recipe.ByProducts == null || recipe.ByProducts.Count == 0) && (recipe.ScrapShare ?? 0) <= 0)
            return;
        var game = colony.Manager?.Game;
        if (game == null || !game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
            || !faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info))
            return;
        var goods = info.Data.CargoGoods;
        if (recipe.ByProducts != null)
            foreach (var (id, units) in recipe.ByProducts)
                if (units > 0 && goods.GetAny(id) is { } good)
                    storage.AddCargoByUnit(good, units);

        long MassOf(string id) => goods.GetAny(id) is { MassPerUnit: > 0 } g ? g.MassPerUnit : 1;
        long scrapKg = ProcessScrapKg(recipe, MassOf);
        if (scrapKg <= 0 || goods.GetAny(BlendMath.ScrapId) is not { MassPerUnit: > 0 } scrap)
            return;
        var mix = recipe.ResourceCosts.ToDictionary(kv => kv.Key, kv => kv.Value * (double)MassOf(kv.Key));
        Blends.Add(storage, scrap, scrapKg / scrap.MassPerUnit, BlendMath.Cap(ScrapRecycling.MeltParts(info, mix)));
    }
}
