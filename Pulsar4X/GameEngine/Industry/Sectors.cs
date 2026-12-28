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
/// <para>A line in orbit that is not a shipyard is a zero-G line (<see cref="IsZeroGLine"/>): the Zero-G Module, and a sector's
/// workshop on a station (<see cref="Pulsar4X.Ships.Stations.IsWorkshop"/>). A recipe says what weightlessness does for it
/// (<see cref="Pulsar4X.Blueprints.ProcessedMaterialBlueprint.ZeroG"/>): "required" ones run nowhere else; "bonus" ones run there at
/// <see cref="ZeroGPoints"/> x points, on top of the sector factors, with <see cref="ZeroGScrap"/> x the process scrap, and what is
/// not scrapped is extra product. The Zero-G Module runs only those two kinds; a sector's workshop runs ordinary recipes too.</para>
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

    public const string ZeroGBonus = "bonus";
    public const string ZeroGRequired = "required";
    public const double ZeroGPoints = 1.25;
    public const double ZeroGScrap = 0.5;

    /// <summary>A recipe's zero-G tag, "bonus" or "required"; null for ground work and for anything that is not a recipe.</summary>
    public static string? ZeroGOf(IConstructableDesign? design)
        => design is ProcessedMaterial { ZeroG: ZeroGBonus or ZeroGRequired } m ? m.ZeroG : null;

    /// <summary>True for a weightless workshop: a line in orbit that builds no ships.</summary>
    public static bool IsZeroGLine(IndustryAbilityDB.ProductionLine line) => line.Orbital && !IndustryTools.IsShipyardLine(line);

    /// <summary>
    /// A line on the ground takes all but the recipes that need weightlessness. In orbit a sector's workshop takes every recipe, and a
    /// line with no sector (the Zero-G Module) only those that gain from it.
    /// </summary>
    public static bool TakesZeroG(IndustryAbilityDB.ProductionLine line, string? zeroG)
        => IsZeroGLine(line) ? zeroG != null || !string.IsNullOrEmpty(line.Sector) : zeroG != ZeroGRequired;

    /// <summary>True when the line runs the recipe better than the ground does: a "bonus" recipe on a zero-G line.</summary>
    public static bool HasZeroGBonus(IndustryAbilityDB.ProductionLine line, IConstructableDesign design)
        => ZeroGOf(design) == ZeroGBonus && IsZeroGLine(line);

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

    /// <summary>
    /// Job points per line point: 1.5 for a specialist's own sector, 0.5 for its other recipes, 1 on a generalist; times 1.25 for a
    /// zero-G bonus recipe on a zero-G line.
    /// </summary>
    public static double PointFactor(IndustryAbilityDB.ProductionLine line, IConstructableDesign design)
    {
        double zeroG = HasZeroGBonus(line, design) ? ZeroGPoints : 1;
        if (string.IsNullOrEmpty(line.Sector))
            return zeroG;
        return zeroG * (SectorOf(design) == line.Sector ? SpecialistPoints : OffSectorPoints);
    }

    /// <summary>Energy share per job point: 0.8 for a specialist's own sector, else 1.</summary>
    public static double EnergyFactor(IndustryAbilityDB.ProductionLine line, IConstructableDesign design)
        => !string.IsNullOrEmpty(line.Sector) && SectorOf(design) == line.Sector ? SpecialistEnergy : 1;

    /// <summary>
    /// Kilograms of process scrap one batch of the recipe gives: ScrapShare x the input mass, rounded down; half the share with the
    /// zero-G bonus.
    /// </summary>
    public static long ProcessScrapKg(ProcessedMaterial recipe, Func<string, long> massOf, bool zeroGBonus = false)
    {
        if (recipe.ScrapShare is not double share || share <= 0 || recipe.ResourceCosts == null)
            return 0;
        double input = recipe.ResourceCosts.Sum(kv => kv.Value * (double)massOf(kv.Key));
        return (long)Math.Floor(input * share * (zeroGBonus ? ZeroGScrap : 1) + 1e-9);
    }

    /// <summary>
    /// Units of product a batch gains with the zero-G bonus: what the scrap it saves makes at the recipe's own yield. Nearly all of it
    /// for a frame; none for a recipe that keeps a kilogram of a tonne (fusion fuel).
    /// </summary>
    public static long ZeroGExtraUnits(ProcessedMaterial recipe, Func<string, long> massOf)
    {
        long saved = ProcessScrapKg(recipe, massOf) - ProcessScrapKg(recipe, massOf, zeroGBonus: true);
        if (saved <= 0)
            return 0;
        double input = recipe.ResourceCosts.Sum(kv => kv.Value * (double)massOf(kv.Key));
        return (long)Math.Round(saved * recipe.OutputAmount / input);
    }

    /// <summary>
    /// Adds a finished batch's by-products and process scrap (blended by the inputs' mass shares). What does not fit is lost.
    /// With the zero-G bonus there is less scrap, and the mass saved is more of the product (<see cref="ZeroGExtraUnits"/>).
    /// </summary>
    internal static void AddByProducts(Entity colony, CargoStorageDB storage, ProcessedMaterial recipe, bool zeroGBonus = false)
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
        long scrapKg = ProcessScrapKg(recipe, MassOf, zeroGBonus);
        if (zeroGBonus && ZeroGExtraUnits(recipe, MassOf) is > 0 and var extra)
            storage.AddCargoByUnit(recipe, extra);
        if (scrapKg <= 0 || goods.GetAny(BlendMath.ScrapId) is not { MassPerUnit: > 0 } scrap)
            return;
        var mix = recipe.ResourceCosts.ToDictionary(kv => kv.Key, kv => kv.Value * (double)MassOf(kv.Key));
        Blends.Add(storage, scrap, scrapKg / scrap.MassPerUnit, BlendMath.Cap(ScrapRecycling.MeltParts(info, mix)));
    }
}
