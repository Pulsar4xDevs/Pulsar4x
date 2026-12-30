using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>
/// Units and groups that the game data had before the starter roster took their place, made from the parts that are still there, with hulls
/// wrapped round them: for tests that need a medic, a towed gun or another tank, which a player would have to design.
/// </summary>
static class RetiredRoster
{
    static readonly GroundCustomHullSpec Thin = new() { Material = "steel", FrontMm = 1.5, SidesMm = 1.5, RearMm = 1.5, RoofMm = 1.5, BellyMm = 1.5, FrontSlopeDeg = 15 };
    static readonly GroundCustomHullSpec Shield = Thin with { Style = GroundHullStyle.Casemate, Material = "armour-steel", FrontMm = 8, FrontSlopeDeg = 0 };
    static readonly GroundCustomHullSpec Skin = new() { Material = "steel", FrontMm = 1.2, SidesMm = 1.2, RearMm = 1.2, RoofMm = 1.2, BellyMm = 1.2 };

    static readonly string[] Armoured = { "helmet", "rifle-plates", "fragment-vest", "uniform" }, Suited = { "helmet", "rifle-plates", "fragment-vest", "sealed-suit" };

    static IEnumerable<string> Times(int count, string part) => Enumerable.Repeat(part, count);

    static readonly (string Id, string Name, IEnumerable<string> Parts)[] Soldiers =
    {
        ("rifle-soldier-armoured", "Rifle soldier in body armour", Armoured.Concat(new[] { "rifle", "rifle-magazines", "smoke-grenades" })),
        ("machine-gunner", "Machine gunner", Armoured.Concat(new[] { "light-machine-gun", "light-machine-gun-belts", "field-glasses", "smoke-grenades" })),
        ("forward-observer", "Forward observer", Armoured.Concat(new[] { "rifle", "rifle-magazines", "forward-observer-kit" })),
        ("assault-trooper", "Assault trooper", Suited.Concat(new[] { "rifle", "rifle-magazines", "breaching-kit", "smoke-grenades" })),
        ("laser-trooper", "Laser trooper", Suited.Concat(new[] { "laser-rifle", "laser-power-pack", "smoke-grenades" })),
        ("missile-gunner", "Missile gunner", Armoured.Concat(new[] { "guided-missile-launcher", "guided-missiles" })),
        ("medic", "Medic", Armoured.Concat(new[] { "medical-kit", "smoke-grenades" })),
        ("mechanic", "Mechanic", Armoured.Append("field-toolkit")),
    };

    static readonly (string Id, string Name, GroundCustomHullSpec Hull, IEnumerable<string> Parts)[] Vehicles =
    {
        ("light-scout-tank", "Light scout tank", new() { FrontMm = 40, SidesMm = 25, RearMm = 20, RoofMm = 12, BellyMm = 12 }, Times(3, "crewman").Concat(Times(2, "tank-track"))
            .Concat(new[] { "autocannon-30mm", "tank-engine", "large-fuel-tank", "shell-box-30mm-ap", "shell-box-30mm-he", "coaxial-machine-gun", "machine-gun-belts", "scout-optics", "smoke-dischargers" })),
        ("heavy-tank", "Heavy tank", new() { FrontMm = 180, SidesMm = 80, RearMm = 60, RoofMm = 30, BellyMm = 30 }, Times(4, "crewman").Concat(Times(2, "tank-track")).Concat(Times(2, "shell-rack-105mm-sabot"))
            .Concat(new[] { "tank-gun-105mm", "tank-engine", "large-fuel-tank", "shell-rack-105mm-he", "coaxial-machine-gun", "machine-gun-belts", "smoke-dischargers" })),
        ("anti-tank-gun", "Anti-tank gun", Shield, Times(4, "crewman").Concat(Times(2, "gun-wheel")).Concat(Times(2, "shell-box-75mm")).Append("gun-75mm")),
        ("field-howitzer", "Field howitzer", Shield, Times(4, "crewman").Concat(Times(2, "gun-wheel")).Concat(Times(6, "shell-box-105mm-howitzer")).Append("howitzer-105mm")),
        ("field-howitzer-smoke", "Field howitzer with smoke shells", Shield, Times(4, "crewman").Concat(Times(2, "gun-wheel")).Concat(Times(4, "shell-box-105mm-howitzer")).Concat(Times(2, "shell-box-105mm-smoke")).Append("howitzer-105mm")),
        ("troop-truck", "Troop truck", Thin, Times(2, "truck-axle").Concat(Times(2, "troop-bench")).Concat(new[] { "truck-engine", "small-fuel-tank", "crewman" })),
        ("ambulance", "Ambulance", Thin, Times(2, "truck-axle").Concat(Times(2, "crewman")).Concat(new[] { "truck-engine", "small-fuel-tank", "field-hospital" })),
        ("recovery-truck", "Recovery truck", Thin, Times(2, "truck-axle").Concat(Times(2, "crewman")).Concat(new[] { "truck-engine", "small-fuel-tank", "recovery-rig", "supply-rack" })),
        ("anti-air-gun-truck", "Anti-aircraft gun truck", Thin, Times(2, "truck-axle").Concat(Times(2, "crewman")).Concat(Times(3, "shell-box-30mm-he")).Concat(new[] { "anti-air-gun-30mm", "truck-engine", "small-fuel-tank", "shell-box-30mm-ap", "air-search-radar" })),
        ("attack-rotorcraft", "Attack rotorcraft", Skin, Times(2, "crewman").Concat(Times(2, "rocket-load-70mm"))
            .Concat(new[] { "aircraft-cannon-30mm", "rocket-pod", "turboshaft-engine", "main-rotor", "shell-box-30mm-ap", "shell-box-30mm-he" })),
        ("lift-gunship", "Lift gunship", Skin, Times(3, "crewman").Concat(Times(4, "lift-thruster")).Concat(Times(2, "rocket-load-70mm"))
            .Concat(new[] { "aircraft-cannon-30mm", "rocket-pod", "air-to-ground-missile-rack", "rocket-turbopump", "shell-box-30mm-ap", "shell-box-30mm-he", "air-to-ground-missiles" })),
        ("recon-jet", "Reconnaissance jet", Skin, Times(2, "swept-wing").Concat(new[] { "crewman", "jet-engine", "jet-exhaust", "recon-camera-suite" })),
        ("lift-interceptor", "Lift interceptor", Skin, Times(2, "crewman").Concat(Times(4, "lift-thruster")).Concat(Times(2, "air-to-air-missiles"))
            .Concat(new[] { "fighter-cannon-30mm", "air-to-air-missile-rack", "rocket-turbopump", "shell-box-30mm-he", "shell-box-30mm-ap" })),
        ("lift-scout", "Lift scout", Skin, Times(2, "crewman").Concat(Times(4, "lift-thruster")).Concat(new[] { "rocket-turbopump", "recon-camera-suite" })),
    };

    /// <summary>Every faction of a game can build all ground kit: for tests that are not about research.</summary>
    public static void TeachAll(Game game)
    {
        foreach (var faction in game.Factions.Values)
            if (faction.TryGetDataBlob<FactionInfoDB>(out var info))
                foreach (var need in GroundTech.AllNeeds(game.StartingGameData))
                {
                    info.Data.Unlock(need.Tech);
                    while (info.Data.Techs[need.Tech].Level < need.Level)
                        info.Data.IncrementTechLevel(need.Tech);
                }
    }

    public static IEnumerable<string> VehicleIds => Vehicles.Select(v => v.Id);

    static readonly (string Id, string Name, (string Design, int Count)[] Members)[] Groups =
    {
        ("attack-rotorcraft-flight", "attack rotorcraft flight", new[] { ("attack-rotorcraft", 3) }),
        ("lift-gunship-flight", "lift gunship flight", new[] { ("lift-gunship", 2) }),
        ("recon-jet-flight", "reconnaissance jet", new[] { ("recon-jet", 1) }),
        ("lift-interceptor-flight", "lift interceptor flight", new[] { ("lift-interceptor", 2) }),
        ("lift-scout-flight", "lift scout", new[] { ("lift-scout", 1) }),
        ("anti-air-gun-section", "anti-aircraft gun section", new[] { ("anti-air-gun-truck", 2) }),
        ("rifle-section-armoured", "armoured rifle section", new[] { ("rifle-soldier-armoured", 10) }),
        ("anti-tank-gun-team", "anti-tank gun", new[] { ("anti-tank-gun", 1) }),
        ("supported-rifle-section", "supported rifle section", new[] { ("rifle-soldier-armoured", 8), ("machine-gunner", 2) }),
        ("forward-observer-team", "forward observer team", new[] { ("forward-observer", 4) }),
        ("field-howitzer-battery", "field howitzer battery", new[] { ("field-howitzer", 3), ("supply-truck", 1) }),
        ("smoke-howitzer-battery", "howitzer battery with smoke shells", new[] { ("field-howitzer-smoke", 3), ("supply-truck", 1) }),
        ("assault-section", "assault section", new[] { ("assault-trooper", 10) }),
        ("laser-section", "laser section", new[] { ("laser-trooper", 10) }),
        ("guided-missile-team", "guided missile team", new[] { ("missile-gunner", 3), ("rifle-soldier-armoured", 3) }),
        ("troop-truck-group", "troop truck group", new[] { ("troop-truck", 2) }),
        ("rifle-section-medic", "rifle section with a medic", new[] { ("rifle-soldier-armoured", 9), ("medic", 1) }),
        ("tank-squad-recovery", "tank squad with a recovery truck", new[] { ("tank", 3), ("recovery-truck", 1) }),
        ("medical-team", "medical team", new[] { ("medic", 4), ("ambulance", 1) }),
        ("repair-team", "repair team", new[] { ("mechanic", 4), ("recovery-truck", 2) }),
    };

    /// <summary>Adds them all, as if a mod had them.</summary>
    public static void AddTo(ModDataStore data)
    {
        foreach (var (id, name, parts) in Soldiers)
            data.GroundDesigns.Add(id, new GroundDesignBlueprint { UniqueID = id, Name = name, Species = "species-human", Components = parts.ToList() });
        foreach (var (id, name, hull, parts) in Vehicles)
            data.GroundDesigns.Add(id, new GroundDesignBlueprint { UniqueID = id, Name = name, Components = parts.ToList(), CustomHull = new() { Spec = hull } });
        foreach (var (id, name, members) in Groups)
            data.GroundGroups.Add(id, new GroundGroupBlueprint { UniqueID = id, Name = name, Members = members.ToDictionary(m => m.Design, m => m.Count) });
        GroundCustomHull.MakeStock(data);
    }
}
