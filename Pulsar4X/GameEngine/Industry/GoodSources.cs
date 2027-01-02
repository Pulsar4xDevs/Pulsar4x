using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Industry;

/// <summary>
/// The good inspector's page (<see cref="GoodInfoView"/>): every way to get a good and everything that takes it, one hop each
/// way. Read from the faction's own data, so a mod's recipes and facilities are in it without being listed here. Changes nothing.
/// </summary>
public static class GoodSources
{
    /// <summary>
    /// The page of <paramref name="goodId"/> (a mineral, material, recipe, part or ship design). With a <paramref name="place"/>
    /// of the faction it also gives the stock, lines and rates there. Null when the faction's data has no such good.
    /// </summary>
    public static GoodInfoView? For(Game game, FactionInfoDB info, Entity? place, string goodId)
    {
        var data = info.Data;
        info.IndustryDesigns.TryGetValue(goodId, out var design);
        var good = data.CargoGoods.GetAny(goodId) ?? data.LockedCargoGoods.GetAny(goodId) ?? design as ICargoable;
        // A container template with no design yet still has a page, for what it holds.
        var template = good == null && design == null ? Template(data, goodId) : null;
        if (good == null && design == null && template == null)
            return null;
        if (template != null)
            return TemplatePage(info, template);

        var sources = Recipes(game, info, place, goodId)
            .Concat(Mines(game, info, place, goodId))
            .Concat(ColonyPlants(game, info, place, goodId))
            .Concat(Offers(info, place, goodId))
            .OrderBy(Rank).ThenByDescending(s => s.PerDay).ThenBy(s => s.Kind).ThenBy(s => s.Name, StringComparer.Ordinal)
            .ToList();
        if (place != null && sources.Count > 0 && Rank(sources[0]) <= OfferedRank)
            sources[0] = sources[0] with { Best = true };

        string description = (good ?? (object)design!) switch
        {
            Mineral m => m.Description,
            ProcessedMaterial m => m.Description,
            ComponentDesign c => c.Description,
            _ => "",
        };
        bool locked = data.LockedCargoGoods.Contains(goodId);
        return new GoodInfoView(goodId, Name(info, goodId), description ?? "")
        {
            PlaceId = place?.Id,
            PlaceName = place?.GetName(place.FactionOwnerID) ?? "",
            Stock = Held(info, place, goodId),
            Locked = locked,
            UnlockedBy = locked ? UnlockedBy(data, goodId) : "",
            Sources = sources,
            UsedIn = Uses(game, info, goodId),
            StoredIn = good != null ? StoredIn(info, good.CargoTypeID) : null,
            Container = design is ComponentDesign part && part.TryGetAttribute<CargoStorageAtb>(out var store)
                ? Container(info, store.StoreTypeID) : null,
        };
    }

    // ---- Storage --------------------------------------------------------------------------------------------------------

    /// <summary>The page of a container template: its name, description and what it holds.</summary>
    static GoodInfoView TemplatePage(FactionInfoDB info, ComponentTemplateBlueprint template)
    {
        bool locked = info.Data.LockedComponentTemplates.ContainsKey(template.UniqueID);
        string description = template.Formulas != null && template.Formulas.TryGetValue("Description", out var text) ? text.Trim('\'') : "";
        return new GoodInfoView(template.UniqueID, template.Name, description)
        {
            Locked = locked,
            UnlockedBy = locked ? UnlockedBy(info.Data, template.UniqueID) : "",
            StoredIn = StoredIn(info, template.CargoTypeID),
            Container = StoreTypeOf(template) is { } storeType ? Container(info, storeType) : null,
        };
    }

    static ComponentTemplateBlueprint? Template(FactionDataStore data, string id)
        => data.ComponentTemplates.TryGetValue(id, out var t) ? t
            : data.LockedComponentTemplates.TryGetValue(id, out t) ? t : null;

    /// <summary>
    /// The cargo storage type a template's <see cref="CargoStorageAtb"/> gives, read from its formula's first quoted id
    /// (<c>AtbConstrArgs('fluid-storage', ...)</c> or <c>UniqueID('general-storage')</c>); null when it stores nothing.
    /// </summary>
    static string? StoreTypeOf(ComponentTemplateBlueprint template)
    {
        if (Attribute(template, typeof(CargoStorageAtb))?.PropertyFormula is not { } formula)
            return null;
        int open = formula.IndexOf('\'');
        int close = open < 0 ? -1 : formula.IndexOf('\'', open + 1);
        return close > open ? formula.Substring(open + 1, close - open - 1) : null;
    }

    static string CargoTypeName(FactionDataStore data, string id)
        => data.CargoTypes.TryGetValue(id, out var type) || data.LockedCargoTypes.TryGetValue(id, out type) ? type.Name : id;

    static GoodStorageView? StoredIn(FactionInfoDB info, string? cargoTypeId)
    {
        if (string.IsNullOrEmpty(cargoTypeId))
            return null;
        var data = info.Data;
        var containers = new List<GoodLinkView>();
        foreach (var (template, locked) in data.ComponentTemplates.Values.Select(t => (t, false))
                     .Concat(data.LockedComponentTemplates.Values.Select(t => (t, true))))
            if (StoreTypeOf(template) == cargoTypeId)
                containers.Add(new GoodLinkView(template.UniqueID, template.Name, 0)
                {
                    Locked = locked,
                    UnlockedBy = locked ? UnlockedBy(data, template.UniqueID) : "",
                });
        // The faction's own designs of those containers, named as the player named them.
        foreach (var design in info.ComponentDesigns.Values)
            if (!design.IsDeleted && design.TryGetAttribute<CargoStorageAtb>(out var store) && store.StoreTypeID == cargoTypeId
                && containers.All(c => c.GoodId != design.UniqueID))
                containers.Add(new GoodLinkView(design.UniqueID, design.Name, 0));
        return new GoodStorageView(cargoTypeId, CargoTypeName(data, cargoTypeId))
        {
            Containers = containers.OrderBy(c => c.Locked).ThenBy(c => c.Name, StringComparer.CurrentCulture).ToList(),
        };
    }

    /// <summary>Every good the faction knows, locked ones too, whose cargo type is <paramref name="storeTypeId"/>.</summary>
    static GoodContainerView Container(FactionInfoDB info, string storeTypeId)
    {
        var data = info.Data;
        var holds = new Dictionary<string, GoodLinkView>(StringComparer.Ordinal);
        foreach (var (library, locked) in new[] { (data.CargoGoods, false), (data.LockedCargoGoods, true) })
            foreach (var item in library.GetAll().Values)
            {
                if (item.CargoTypeID != storeTypeId || item is ComponentDesign { IsDeleted: true } || holds.ContainsKey(item.UniqueID))
                    continue;
                holds[item.UniqueID] = new GoodLinkView(item.UniqueID, item.Name, 0)
                {
                    Locked = locked,
                    UnlockedBy = locked ? UnlockedBy(data, item.UniqueID) : "",
                };
            }
        return new GoodContainerView(storeTypeId, CargoTypeName(data, storeTypeId))
        {
            Holds = holds.Values.OrderBy(h => h.Name, StringComparer.CurrentCulture).ToList(),
        };
    }

    const int OfferedRank = 2;

    /// <summary>What the place can do now with its inputs in stock, what it can do, what it can bring in, the rest, and what is locked.</summary>
    static int Rank(GoodSourceView source)
        => source.Locked ? 4
            : source.RunsHere ? source.Inputs.All(i => i.Held >= i.Amount) ? 0 : 1
            : source.Kind is GoodSourceKind.Colony or GoodSourceKind.Market ? OfferedRank : 3;

    // ---- Recipes --------------------------------------------------------------------------------------------------------

    static IEnumerable<GoodSourceView> Recipes(Game game, FactionInfoDB info, Entity? place, string goodId)
    {
        // What sifting gives depends on the crust, so with no colony to ask it is listed for every mineral it can give.
        bool sifted = place == null && info.Data.CargoGoods.IsMineral(goodId) && goodId != Spice.MineralId
            && goodId != CoreRoles.Id(game, CoreIdKind.CargoGood, ColonyNeeds.WaterId);
        foreach (var (design, locked) in Designs(info))
        {
            // Oxygen and the like are goods with no recipe of their own: no line takes them.
            if (string.IsNullOrEmpty(design.IndustryTypeID))
                continue;
            var gives = Gives(info, place, design);
            bool own = design.UniqueID == goodId;
            bool anyCrust = sifted && Sifting.IsSifting(design) && !design.ResourceCosts.ContainsKey(goodId);
            if (!own && !gives.ContainsKey(goodId) && !anyCrust)
                continue;

            var (facilities, closed, tech) = Facilities(info, t => Runs(t, design));
            var source = new GoodSourceView(own ? GoodSourceKind.Recipe : GoodSourceKind.ByProduct, design.Name)
            {
                Facilities = facilities,
                Inputs = design.ResourceCosts.Select(c => Link(info, place, c.Key, c.Value)).ToList(),
                AlsoGives = gives.Where(g => g.Key != goodId).Select(g => Link(info, place, g.Key, g.Value)).ToList(),
                PerBatch = gives.GetValueOrDefault(goodId),
                Points = design.IndustryPointCosts,
                Where = anyCrust ? "Gives the minerals of the crust where it is done." : "",
                Locked = locked || closed,
                UnlockedBy = locked ? UnlockedBy(info.Data, design.UniqueID) : tech,
            };
            yield return locked ? source : OnLine(place, design, source, gives.Count > 0);
        }
    }

    /// <summary>The recipe on the place's own line, the one the industry head would pick (<see cref="ColonyAutomation.LineFor"/>).</summary>
    static GoodSourceView OnLine(Entity? place, IConstructableDesign design, GoodSourceView source, bool givesAnything)
    {
        if (place == null || !givesAnything || !place.TryGetDataBlob<IndustryAbilityDB>(out var industry)
            || ColonyAutomation.LineFor(industry, new IndustryJob(design)) is not { } lineId)
            return source;
        var line = industry.ProductionLines[lineId];
        if (design is ShipDesign ship && SurfaceLimits.OverSlip(place, line, ship.MassPerUnit))
            return source with { Where = $"Over the slip of {line.Name}." };
        double points = ColonyAutomation.Rate(line, design);
        return source with
        {
            RunsHere = true,
            // The line is there, whatever the faction may still build.
            Locked = false,
            UnlockedBy = "",
            Where = line.Name,
            PerDay = design.IndustryPointCosts > 0 ? points / design.IndustryPointCosts * source.PerBatch : 0,
            LineId = lineId,
            DesignId = design.UniqueID,
            SiteOnly = design is ComponentDesign part && LocalConstructionJob.IsSiteOnly(part),
        };
    }

    /// <summary>Everything the faction can make, then the recipes it has not unlocked. Obsolete designs are left out.</summary>
    static IEnumerable<(IConstructableDesign Design, bool Locked)> Designs(FactionInfoDB info)
        => info.IndustryDesigns.Values.Where(d => d.ResourceCosts != null && !ObsoleteDesigns.IsObsolete(d)).Select(d => (d, false))
            .Concat(info.Data.LockedCargoGoods.GetMaterialsList()
                .Where(m => m.ResourceCosts != null && !info.IndustryDesigns.ContainsKey(m.UniqueID)).Select(m => ((IConstructableDesign)m, true)));

    /// <summary>Units one finished batch gives, by good id: the product, by-products, sifted minerals, scrap and what scrap melts down to.</summary>
    static Dictionary<string, long> Gives(FactionInfoDB info, Entity? place, IConstructableDesign design)
    {
        if (design is not ProcessedMaterial recipe)
            return new Dictionary<string, long> { [design.UniqueID] = 1 };
        var gives = new Dictionary<string, long>();
        if (Sifting.IsSifting(recipe))
        {
            if (place != null)
                gives = Sifting.Returns(place, recipe);
        }
        else if (ScrapRecycling.IsRecycling(recipe))
        {
            if (info.Data.CargoGoods.GetAny(ScrapRecycling.InputId(recipe)) is { } input)
            {
                var mix = place != null && place.TryGetDataBlob<CargoStorageDB>(out var storage) ? Blends.Of(storage, input) : Blends.Default(input);
                var (returns, residueKg, _) = ScrapRecycling.Split(mix, recipe);
                gives = returns.Where(r => r.Value > 0).ToDictionary(r => r.Key, r => r.Value / MassOf(r.Key));
                if (residueKg > 0)
                    gives[ScrapRecycling.ResidueId] = residueKg / MassOf(ScrapRecycling.ResidueId);
            }
        }
        else if (recipe.OutputAmount > 0)
            gives[recipe.UniqueID] = recipe.OutputAmount;

        foreach (var (id, units) in recipe.ByProducts ?? new Dictionary<string, long>())
            gives[id] = gives.GetValueOrDefault(id) + units;
        if (Sectors.ProcessScrapKg(recipe, MassOf) is > 0 and var scrap)
            gives[ScrapRecycling.ScrapId] = gives.GetValueOrDefault(ScrapRecycling.ScrapId) + scrap / MassOf(ScrapRecycling.ScrapId);
        return gives;

        long MassOf(string id) => info.Data.CargoGoods.GetAny(id) is { MassPerUnit: > 0 } g ? g.MassPerUnit : 1;
    }

    // ---- Mines ----------------------------------------------------------------------------------------------------------

    static IEnumerable<GoodSourceView> Mines(Game game, FactionInfoDB info, Entity? place, string goodId)
    {
        if (MineRates.Resolve(info.Data, goodId) is not { } mineral || mineral.UniqueID != goodId)
            yield break;
        // A mine of an ore also brings up the ore's by-products.
        var ores = game.StartingGameData.Minerals.Values.Where(m => m.ByProducts != null && m.ByProducts.ContainsKey(goodId))
            .Select(m => m.UniqueID).Append(goodId).ToHashSet(StringComparer.Ordinal);
        foreach (var layer in MiningHelper.Layers)
        {
            var (facilities, closed, tech) = Facilities(info, t => Digs(t, layer, ores));
            if (facilities.Length == 0)
                continue;
            long rate = 0;
            if (place != null && place.TryGetDataBlob<MiningDB>(out var mining))
                mining.ActualRate(layer)?.TryGetValue(mineral.ID, out rate);
            yield return new GoodSourceView(GoodSourceKind.Mining, layer switch
            {
                DepositLayer.Mantle => "Mantle mining",
                DepositLayer.Seabed => "Seabed mining",
                _ => "Crust mining",
            })
            {
                Facilities = facilities,
                Where = rate > 0 ? "" : "Needs a deposit in the ground.",
                RunsHere = rate > 0,
                PerDay = rate,
                Locked = closed && rate <= 0,
                UnlockedBy = rate > 0 ? "" : tech,
            };
        }
        if (goodId == Spice.MineralId && game.StartingGameData.GroundComponents != null)
        {
            var rigs = game.StartingGameData.GroundComponents.Values.Where(p => p.HarvestKgPerDay > 0).ToList();
            if (rigs.Count > 0)
            {
                var tech = info.Data.Techs.TryGetValue(Spice.TechId, out var known) ? known
                    : info.Data.LockedTechs.TryGetValue(Spice.TechId, out var lockedTech) ? lockedTech : null;
                bool researched = tech != null && tech.Level > 0;
                yield return new GoodSourceView(GoodSourceKind.Mining, "Ground harvesting")
                {
                    Facilities = string.Join(", ", rigs.Select(p => p.Name).Distinct().OrderBy(n => n, StringComparer.CurrentCulture)),
                    Where = "A ground army with a harvester gathers it from the deposit, out of battle. Without a spice processor it gets half as much.",
                    Locked = !researched,
                    UnlockedBy = researched ? "" : tech?.Name ?? "",
                };
            }
        }
        var (miners, minersClosed, minersTech) = Facilities(info, t => Attribute(t, typeof(AsteroidMinerAtb)) != null);
        if (miners.Length > 0 && goodId != Spice.MineralId)
            yield return new GoodSourceView(GoodSourceKind.Mining, "Asteroid mining")
            {
                Facilities = miners,
                Where = "A ship mines it from an asteroid that has it.",
                Locked = minersClosed,
                UnlockedBy = minersTech,
            };
    }

    static bool Digs(ComponentTemplateBlueprint template, DepositLayer layer, HashSet<string> ores)
    {
        if (Attribute(template, typeof(MineResourcesAtbDB)) is not { } atb)
            return false;
        var digs = atb.PropertyFormula.Contains("'mantle'") ? DepositLayer.Mantle
            : atb.PropertyFormula.Contains("'seabed'") ? DepositLayer.Seabed : DepositLayer.Crust;
        // The minerals are the options of a mine's Mineral Type ("'iron'"), or the keys of a fixed rate list.
        return digs == layer && template.Properties.Any(p => p.DataDict != null
            && p.DataDict.Any(o => ores.Contains(o.Key) || ores.Contains(o.Value.Trim('\''))));
    }

    // ---- Water, air and what people leave ---------------------------------------------------------------------------------

    static IEnumerable<GoodSourceView> ColonyPlants(Game game, FactionInfoDB info, Entity? place, string goodId)
    {
        if (goodId == CoreRoles.Id(game, CoreIdKind.CargoGood, ColonyNeeds.WaterId))
        {
            foreach (var (kind, name, needs) in new[]
                     {
                         (WaterPlantKind.Pump, "Pumped water", "Needs open water."),
                         (WaterPlantKind.Ice, "Melted ice", "Needs ice in the crust."),
                         (WaterPlantKind.Moisture, "Water from the air", "Needs water vapour in the air."),
                         (WaterPlantKind.Treatment, "Treated waste water", "Needs waste water."),
                     })
            {
                double perDay = place != null && WaterSector.Works(place, kind) ? WaterSector.Capacity(place, kind) : 0;
                if (kind == WaterPlantKind.Treatment)
                    perDay *= WaterSector.Recovery(info.Data);
                var source = Plant(GoodSourceKind.Water, name, WaterPlant(kind), perDay, needs);
                if (kind == WaterPlantKind.Treatment)
                    source = source with { Inputs = new[] { Link(info, place, WaterSector.WasteWaterId, 1) } };
                if (source.Facilities.Length > 0)
                    yield return source;
            }
        }
        if (AirSeparation.Products.FirstOrDefault(p => p.Value == goodId).Key is { } gas)
        {
            long perDay = place == null ? 0 : AirSeparation.Yield(place, AirSeparation.Capacity(place)).GetValueOrDefault(goodId);
            var source = Plant(GoodSourceKind.Air, "Air separation", t => Attribute(t, typeof(AtmosphereProcessorAtb)) != null, perDay,
                $"Needs {gas} in the air.");
            if (source.Facilities.Length > 0)
                yield return source;
        }
        if (goodId == Fertiliser.Id)
        {
            double perDay = place == null ? 0 : WaterSector.Capacity(place, WaterPlantKind.Treatment) * Fertiliser.BiosolidsShare;
            yield return Plant(GoodSourceKind.ByProduct, "Biosolids", WaterPlant(WaterPlantKind.Treatment), perDay, "Left over from treating waste water.")
                with { Inputs = new[] { Link(info, place, WaterSector.WasteWaterId, 1) } };
        }
        if (goodId == WaterSector.WasteWaterId)
            yield return new GoodSourceView(GoodSourceKind.ByProduct, "People and farms")
            {
                Where = "Water they use becomes waste water.",
                RunsHere = place != null && ColonyNeeds.WaterPerDay(place) > 0,
            };

        GoodSourceView Plant(GoodSourceKind kind, string name, Func<ComponentTemplateBlueprint, bool> does, double perDay, string needs)
        {
            var (facilities, closed, tech) = Facilities(info, does);
            bool runs = perDay > 0;
            return new GoodSourceView(kind, name)
            {
                Facilities = facilities, Where = runs ? "" : needs, RunsHere = runs, PerDay = perDay, Locked = closed && !runs, UnlockedBy = runs ? "" : tech,
            };
        }

        static Func<ComponentTemplateBlueprint, bool> WaterPlant(WaterPlantKind kind)
            => t => Attribute(t, typeof(WaterPlantAtb))?.PropertyFormula.StartsWith($"AtbConstrArgs({(int)kind},", StringComparison.Ordinal) == true;
    }

    // ---- Stock and offers -------------------------------------------------------------------------------------------------

    static IEnumerable<GoodSourceView> Offers(FactionInfoDB info, Entity? place, string goodId)
    {
        if (place == null || info.Data.CargoGoods.GetAny(goodId) is not { } good)
            yield break;
        var routes = Bottlenecks.For(place, good);
        if (routes.Surplus.Length > 0)
            yield return new GoodSourceView(GoodSourceKind.Colony, "Another colony") { Where = routes.Surplus + "." };
        if (routes.Offer.Length > 0)
            yield return new GoodSourceView(GoodSourceKind.Market, "On the market") { Where = routes.Offer + "." };
    }

    // ---- Used in ----------------------------------------------------------------------------------------------------------

    static List<GoodUseView> Uses(Game game, FactionInfoDB info, string goodId)
    {
        var uses = new List<GoodUseView>();
        foreach (var (design, locked) in Designs(info))
        {
            bool recipe = design is ProcessedMaterial;
            if (design.ResourceCosts.TryGetValue(goodId, out long amount) && amount > 0)
                uses.Add(new GoodUseView(design.UniqueID, design.Name, recipe ? "Recipe" : design is ShipDesign ? "Ship" : "Part", amount)
                {
                    PerBatch = recipe ? design.OutputAmount : 1,
                    Locked = locked,
                    UnlockedBy = locked ? UnlockedBy(info.Data, design.UniqueID) : "",
                });
            if (design is ComponentDesign part
                && ((part.TryGetAttribute<NewtonionThrustAtb>(out var engine) && engine.FuelType == goodId)
                    || (part.TryGetAttribute<EnergyGenerationAtb>(out var reactor) && reactor.FuelType == goodId)))
                uses.Add(new GoodUseView(part.UniqueID, part.Name, "Fuel", 0));
        }
        if (goodId == WaterSector.WasteWaterId)
            uses.Add(new GoodUseView(CoreRoles.Id(game, CoreIdKind.CargoGood, ColonyNeeds.WaterId), "Clean water", "Treatment", 0));
        if (goodId == Fertiliser.Id)
            uses.Add(new GoodUseView(CoreRoles.Id(game, CoreIdKind.CargoGood, ColonyNeeds.FoodId), "Food", "Farms", 0));
        if (ColonyNeeds.NeedIds.Any(role => CoreRoles.Id(game, CoreIdKind.CargoGood, role) == goodId)
            || game.StartingGameData.ProcessedMaterials.TryGetValue(goodId, out var tiered) && tiered.CivilianTier != null)
            uses.Add(new GoodUseView("", "A colony's people", "Need", 0));
        string[] order = { "Need", "Treatment", "Farms", "Fuel", "Recipe", "Part", "Ship" };
        return uses.OrderBy(u => u.Locked).ThenBy(u => Array.IndexOf(order, u.Kind)).ThenBy(u => u.Name, StringComparer.CurrentCulture).ToList();
    }

    // ---- Names, facilities and techs ----------------------------------------------------------------------------------------

    static GoodLinkView Link(FactionInfoDB info, Entity? place, string id, long amount)
    {
        bool locked = info.Data.LockedCargoGoods.Contains(id);
        return new GoodLinkView(id, Name(info, id), amount)
        {
            Held = Held(info, place, id),
            Locked = locked,
            UnlockedBy = locked ? UnlockedBy(info.Data, id) : "",
        };
    }

    static string Name(FactionInfoDB info, string id)
        => info.IndustryDesigns.TryGetValue(id, out var design) ? design.Name
            : info.Data.GetName(id) is { Length: > 0 } name ? name : id;

    static long Held(FactionInfoDB info, Entity? place, string id)
    {
        var good = info.Data.CargoGoods.GetAny(id)
            ?? (info.IndustryDesigns.TryGetValue(id, out var design) ? design as ICargoable : null);
        return good != null && place != null && place.TryGetDataBlob<CargoStorageDB>(out var storage) ? storage.GetUnitsStoredByDesign(good) : 0;
    }

    /// <summary>
    /// The facilities that do a job, by template: the ones the faction can design, or, when there are none, the ones it
    /// cannot yet and the tech that opens one. No names when no facility in the game does it.
    /// </summary>
    static (string Names, bool Closed, string UnlockedBy) Facilities(FactionInfoDB info, Func<ComponentTemplateBlueprint, bool> does)
    {
        var open = info.Data.ComponentTemplates.Values.Where(does).ToList();
        if (open.Count > 0)
            return (Join(open), false, "");
        var closed = info.Data.LockedComponentTemplates.Values.Where(does).ToList();
        return (Join(closed), true, closed.Select(t => UnlockedBy(info.Data, t.UniqueID)).FirstOrDefault(t => t.Length > 0) ?? "");

        static string Join(List<ComponentTemplateBlueprint> templates)
            => string.Join(", ", templates.Select(t => t.Name).Distinct().OrderBy(n => n, StringComparer.CurrentCulture));
    }

    /// <summary>True when the template's production line runs the design. A shipyard builds only ships, a zero-G line only zero-G recipes.</summary>
    static bool Runs(ComponentTemplateBlueprint template, IConstructableDesign design)
    {
        if (Attribute(template, typeof(IndustryAtb))?.DataDict is not { } rates || !rates.ContainsKey(design.IndustryTypeID))
            return false;
        if (rates.ContainsKey(IndustryTools.ShipAssemblyIndustryType))
            return design.IndustryTypeID == IndustryTools.ShipAssemblyIndustryType;
        string? zeroG = Sectors.ZeroGOf(design);
        return Attribute(template, typeof(OrbitalAtb)) != null ? zeroG != null : zeroG != Sectors.ZeroGRequired;
    }

    static ComponentTemplatePropertyBlueprint? Attribute(ComponentTemplateBlueprint template, Type attribute)
        => template.Properties?.FirstOrDefault(p => p.AttributeType == attribute.FullName);

    /// <summary>The tech (and its level, when it has more than one) whose research opens the id; empty when none does.</summary>
    static string UnlockedBy(FactionDataStore data, string id)
    {
        foreach (var tech in data.Techs.Values.Concat(data.LockedTechs.Values).OrderBy(t => t.UniqueID, StringComparer.Ordinal))
            foreach (var (level, ids) in tech.Unlocks.OrderBy(u => u.Key))
                if (ids.Contains(id))
                    return tech.MaxLevel > 1 ? $"{tech.Name} {level}" : tech.Name;
        return "";
    }
}
