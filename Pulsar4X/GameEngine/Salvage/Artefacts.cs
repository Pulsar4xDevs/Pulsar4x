using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Salvage;

/// <summary>
/// ADA-354: a body's precursor ruins, rolled once, the first time any faction finishes a crust survey of it
/// (<see cref="Artefacts.OnCrustSurveyed"/>). <see cref="Site"/> is null when the roll found nothing.
/// </summary>
public class ArtefactDB : BaseDataBlob
{
    [JsonProperty] public ArtefactSite? Site { get; set; }

    [JsonConstructor]
    public ArtefactDB() { }

    public ArtefactDB(ArtefactDB other)
    {
        Site = other.Site == null ? null : new ArtefactSite(other.Site);
    }

    public override object Clone() => new ArtefactDB(this);
}

/// <summary>Precursor ruins buried in a body's crust: the parts still in it (one entry a part), and the factions whose crust survey found it.</summary>
public class ArtefactSite
{
    [JsonProperty] public string Name { get; set; } = "";
    [JsonProperty] public List<ComponentDesign> Parts { get; set; } = new();
    [JsonProperty] public HashSet<int> FoundBy { get; set; } = new();

    [JsonConstructor]
    public ArtefactSite() { }

    public ArtefactSite(ArtefactSite other)
    {
        Name = other.Name;
        Parts = new List<ComponentDesign>(other.Parts);
        FoundBy = new HashSet<int>(other.FoundBy);
    }
}

/// <summary>
/// ADA-354: rare planetary artefacts, after Aurora's ruins. A planet or moon (not a giant, an asteroid or a comet) holds precursor ruins
/// with <see cref="Chance"/>, rolled when the first crust survey of it is finished. A faction whose crust survey finishes there finds
/// them. A ship of that faction with a working salvage module, in orbit round the body, digs the ruins' parts out into its hold at the
/// modules' rate (<see cref="SalvageOps.RateOf"/>), as it strips a wreck. The parts are precursor designs, foreign to every faction:
/// studying one teaches the faction to build that design only (<see cref="ReverseEngineering"/>, ADA-350), or a refit installs it.
/// The precursor designs are made on the Game Master faction from ship-part templates, with the templates' default sizes.
/// </summary>
public static class Artefacts
{
    /// <summary>Share of crust-surveyed planets and moons that hold ruins.</summary>
    public const double Chance = 0.05;

    public const int MinParts = 2;
    public const int MaxParts = 5;

    public const string NoneFound = "Your surveys found no ruins here: finish a crust survey of the body first.";
    public const string NotInOrbit = "The ship must be in orbit round the body, or alongside it within its salvage range.";
    public const string NothingLeft = "The ruins have been dug out.";
    public const string CoreDestroyed = "Weapons have destroyed the guidance core: there is nothing left to cut out.";

    static bool HasCrust(BodyType type) => type is BodyType.Terrestrial or BodyType.DwarfPlanet or BodyType.Moon;

    /// <summary>
    /// Called for each crust survey level a faction finishes on <paramref name="body"/>. At <see cref="GeoSurveyLevels.CrustLevel"/>
    /// the body's ruins are rolled (once, from the system's random numbers) and, if there are any, the faction finds them: the game
    /// log's report, and on officer comms the surveying ship's captain (a fleet's flagship), or the administrator of the colony whose
    /// survey station found them (<paramref name="surveyor"/>; the administrator when null).
    /// </summary>
    public static void OnCrustSurveyed(Entity body, int factionId, byte level, DateTime at, Entity? surveyor = null)
    {
        if (level != GeoSurveyLevels.CrustLevel || !body.TryGetDataBlob<SystemBodyInfoDB>(out var info) || !HasCrust(info.BodyType))
            return;
        var db = body.TryGetDataBlob<ArtefactDB>(out var rolled) ? rolled : Roll(body, body.Manager.RNG);
        if (db.Site == null || !db.Site.FoundBy.Add(factionId))
            return;
        body.Manager.Game.Events.Publish(Event.Create(EventType.SalvageReport, at,
            $"The crust survey of {body.GetName(factionId)} found {db.Site.Name}: {db.Site.Parts.Count} buried parts. "
            + "A ship with a salvage module in orbit can dig them out.",
            factionId, body.Manager.ManagerID, body.Id));
        if (!body.Manager.Game.Factions.TryGetValue(factionId, out var faction))
            return;
        string finding = $"The crust survey turned up {db.Site.Name}: {db.Site.Parts.Count} buried parts of a make nobody here knows. "
                         + "A ship with a salvage module in orbit could dig them out for our engineers.";
        string key = $"ruins:{body.Id}";
        var ship = surveyor;
        if (ship != null && ship.TryGetDataBlob<FleetDB>(out var fleet) && fleet.FlagShipID >= 0
            && ship.Manager!.TryGetGlobalEntityById(fleet.FlagShipID, out var flagship))
            ship = flagship;
        if (ship != null && ship.IsValid && ship.HasDataBlob<ShipInfoDB>())
            CommsBriefings.SurveyDiscovery(faction, ship, body, finding, at, key);
        else
            FactionComms.PostFromAdministrator(faction, CommsCategory.Discovery, $"Survey report: {body.GetName(factionId)}", finding, at,
                colony: surveyor != null && surveyor.HasDataBlob<ColonyInfoDB>() ? surveyor : null, focus: body, dedupeKey: key);
    }

    /// <summary>Rolls the body's ruins (<see cref="Chance"/>) and keeps the result on it.</summary>
    public static ArtefactDB Roll(Entity body, Random rng)
    {
        var db = new ArtefactDB();
        if (rng.NextDouble() < Chance)
            db.Site = MakeSite(body, rng);
        body.SetDataBlob(db);
        return db;
    }

    /// <summary>
    /// Ruins of <see cref="MinParts"/> to <see cref="MaxParts"/> parts, each a precursor design (<see cref="PrecursorDesign"/>) of a
    /// ship-part template picked by <paramref name="rng"/>; null when no template could be made into a design.
    /// </summary>
    public static ArtefactSite? MakeSite(Entity body, Random rng)
    {
        var game = body.Manager.Game;
        var master = game.GameMasterFaction;
        if (!master.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        var templates = data.ComponentTemplates.Values.Concat(data.LockedComponentTemplates.Values)
            .Where(t => t.MountType.HasFlag(ComponentMountType.ShipComponent) && t.ComponentType != ReverseEngineering.OrganComponentType)
            .Select(t => t.UniqueID).Distinct().OrderBy(id => id, StringComparer.Ordinal).ToList();
        if (templates.Count == 0)
            return null;
        var site = new ArtefactSite { Name = "precursor ruins on " + body.GetDefaultName() };
        int count = rng.Next(MinParts, MaxParts + 1);
        for (int tries = 0; site.Parts.Count < count && tries < count * 4; tries++)
        {
            var design = PrecursorDesign(master, templates[rng.Next(templates.Count)]);
            if (design != null)
                site.Parts.Add(design);
        }
        return site.Parts.Count == 0 ? null : site;
    }

    /// <summary>
    /// The Game Master's precursor design of <paramref name="templateId"/> at its default sizes, made once and kept on its design list;
    /// null when the template cannot be designed. <paramref name="prefix"/> starts its name ("Alien " for the doom asteroid's
    /// guidance core, <see cref="DoomAsteroid.DoomAsteroidScan.RevealCore"/>). <paramref name="massKg"/>, when set, is its Mass
    /// property instead of the default (the core's power plant).
    /// </summary>
    public static ComponentDesign? PrecursorDesign(Entity master, string templateId, string prefix = "Precursor ", double? massKg = null)
    {
        if (!master.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!info.Data.ComponentTemplates.TryGetValue(templateId, out var template) && !info.Data.LockedComponentTemplates.TryGetValue(templateId, out template))
            return null;
        string name = prefix + template.Name;
        var made = info.InternalComponentDesigns.Values.FirstOrDefault(d => d.TemplateID == templateId && d.Name == name);
        if (made != null)
            return made;
        try
        {
            info.Data.Unlock(templateId);
            if (!master.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
            var designer = new ComponentDesigner(info.Data.ComponentTemplates[templateId], info.Data, factionTechDB)
            {
                Name = name,
            };
            if (massKg != null)
                designer.ComponentDesignProperties["Mass"].SetValueFromInput(massKg.Value);
            return designer.CreateDesign(master);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The ruins on <paramref name="body"/> that <paramref name="factionId"/> has found, or null.</summary>
    public static ArtefactSite? FoundSite(Entity body, int factionId)
        => body.TryGetDataBlob<ArtefactDB>(out var db) && db.Site is { } site && site.FoundBy.Contains(factionId) ? site : null;

    /// <summary>
    /// Why <paramref name="ship"/> cannot dig at the ruins on <paramref name="body"/>, or null when it can: in orbit round the body, or
    /// alongside it within its salvage range (a small rock such as the doom asteroid has no orbit worth the name).
    /// </summary>
    public static string? RecoverRefusal(Entity ship, Entity body)
    {
        if (!ship.HasDataBlob<ShipInfoDB>())
            return SalvageOps.NotAShip;
        if (body.TryGetDataBlob<DoomAsteroid.DoomsdayAsteroidDB>(out var doom) && doom.AlienCoreDestroyed)
            return CoreDestroyed;
        if (FoundSite(body, ship.FactionOwnerID) is not { } site)
            return NoneFound;
        if (site.Parts.Count == 0)
            return NothingLeft;
        if (SalvageOps.SalvageRangeOf(ship) <= 0)
            return SalvageOps.NoSalvageModule;
        return ship.GetSOIParentEntity() == body || SalvageOps.InRange(ship, body, SalvageOps.SalvageRangeOf(ship)) ? null : NotInOrbit;
    }

    /// <summary>Gives the ship a salvage job at the ruins on <paramref name="body"/>; the daily pass digs (<see cref="Work"/>). Null when started.</summary>
    public static string? StartRecovery(Entity ship, Entity body)
    {
        if (RecoverRefusal(ship, body) is { } refusal)
            return refusal;
        ship.SetDataBlob(new SalvageJobDB { WreckId = body.Id, Artefact = true });
        return null;
    }

    /// <summary>
    /// <paramref name="days"/> of digging: the modules' rate times the days (plus work carried over) pays for whole parts, first
    /// first, into the ship's hold. A full hold or the ship out of orbit pauses the job with a reason; dug out, the job ends. Returns
    /// the parts recovered.
    /// </summary>
    public static int Work(Entity ship, SalvageJobDB job, double days)
    {
        if (ship.Manager == null || !ship.Manager.TryGetEntityById(job.WreckId, out var body))
        {
            SalvageOps.StopSalvage(ship);
            return 0;
        }
        if (RecoverRefusal(ship, body) is { } refusal)
        {
            job.WaitReason = refusal;
            if (refusal == NothingLeft || refusal == NoneFound || refusal == CoreDestroyed)
                SalvageOps.StopSalvage(ship);
            return 0;
        }
        var site = FoundSite(body, ship.FactionOwnerID)!;
        double budget = job.CarryKg + SalvageOps.RateOf(ship) * days;
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        int recovered = 0;
        job.WaitReason = "";
        while (site.Parts.Count > 0 && budget >= site.Parts[0].MassPerUnit)
        {
            var design = site.Parts[0];
            if (hold == null || hold.AddCargoByUnit(new ComponentInstance(design), 1) < 1)
            {
                job.WaitReason = "The hold is full.";
                break;
            }
            budget -= design.MassPerUnit;
            site.Parts.RemoveAt(0);
            recovered++;
        }
        job.CarryKg = site.Parts.Count > 0 ? Math.Min(budget, site.Parts[0].MassPerUnit) : 0;
        if (recovered > 0 && ship.TryGetDataBlob<MassVolumeDB>(out var mass))
            mass.UpdateMassTotal();
        string name = ship.GetDefaultName();
        if (recovered > 0)
            Report(ship, body, $"{name} dug {recovered} buried part{(recovered == 1 ? "" : "s")} out of the {site.Name}: study one to build it.");
        if (site.Parts.Count == 0)
        {
            Report(ship, body, $"{name} has dug out the {site.Name}.");
            SalvageOps.StopSalvage(ship);
        }
        return recovered;
    }

    static void Report(Entity ship, Entity body, string text)
        => ship.Manager.Game.Events.Publish(Event.Create(EventType.SalvageReport, ship.StarSysDateTime, text, ship.FactionOwnerID, ship.Manager.ManagerID, body.Id));
}
