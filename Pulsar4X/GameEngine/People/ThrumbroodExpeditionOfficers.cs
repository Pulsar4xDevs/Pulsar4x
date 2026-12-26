using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Pulsar4X.Engine;
using Pulsar4X.Fleets;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.People;

/// <summary>
/// Officer setup for the Thrumbrood expedition (the "Thrumbrood Expeditionary Fleet" of UEC Guardian, Sentinel, Vigilant,
/// Resolute and Pathfinder). That fleet was put together outside the scenario files, so it only exists in saves such as
/// ThrumbroodDiscovery.sav. When such a save loads and none of the expedition's captains has any skill points yet, this gives
/// each captain some Command and differing Nav, gives the Pathfinder captain Survey, seats the Guardian's captain as the
/// fleet's Flag Officer with Command and Nav of at least 25, and adds one free navy officer with Command and Nav of at least
/// 25 whose Caution is the opposite of the Flag Officer's (one Bold, one Cautious), so both doctrines can be tried.
/// Once the officers have skills (or a Flag Officer sits) nothing is changed again.
/// </summary>
public static class ThrumbroodExpeditionOfficers
{
    public const string FleetName = "Thrumbrood Expeditionary Fleet";
    public const string SpareOfficerName = "Rhea Dallin";

    /// <summary>Ship name ending, Command, Nav, Survey.</summary>
    static readonly (string Ship, int Command, int Nav, int Survey)[] Captains =
    {
        ("Guardian", 30, 28, 0),    // flagship; its captain becomes the Flag Officer
        ("Sentinel", 12, 20, 0),
        ("Vigilant", 8, 14, 0),
        ("Resolute", 15, 6, 0),
        ("Pathfinder", 10, 10, 22),
    };

    const string FlagShip = "Guardian";

    /// <summary>A portrait seed whose Caution is Cautious (or Bold), searching up from <paramref name="from"/>.</summary>
    public static int SeedFor(bool cautious, int from = 1)
    {
        for (int seed = from; seed < from + 100000; seed++)
        {
            var d = OfficerDoctrine.FromSeed(seed);
            if (cautious ? d.Cautious : d.Bold)
                return seed;
        }
        throw new InvalidOperationException("No portrait seed gives the wanted Caution.");
    }

    /// <summary>Applies the setup to every matching fleet in the game. Returns how many fleets were set up.</summary>
    public static int AfterLoad(Game game)
    {
        int done = 0;
        foreach (var manager in game.GlobalManagerDictionary.Values)
        {
            foreach (var fleet in manager.GetAllEntitiesWithDataBlob<FleetDB>().ToList())
            {
                if (!fleet.TryGetDataBlob<NameDB>(out var name) || name.DefaultName != FleetName)
                    continue;
                if (Apply(game, fleet))
                    done++;
            }
        }
        return done;
    }

    static CommanderDB Db(Entity person)
    {
        if (!person.TryGetDataBlob<CommanderDB>(out var db)) throw new KeyNotFoundException(nameof(CommanderDB));
        return db;
    }

    static string ShipName(Entity ship) => ship.TryGetDataBlob<NameDB>(out var n) ? n.DefaultName ?? "" : "";

    static Entity? CaptainOf(Entity ship)
    {
        if (ship.TryGetDataBlob<ShipInfoDB>(out var info) && info.CommanderID >= 0
            && ship.Manager!.TryGetEntityById(info.CommanderID, out var captain) && captain.HasDataBlob<CommanderDB>())
            return captain;
        return null;
    }

    public static bool Apply(Game game, Entity fleet)
    {
        var ships = FleetChildDuty.Descendants(fleet).Where(s => s.HasDataBlob<ShipInfoDB>()).ToList();
        var byKey = new Dictionary<string, Entity>();
        foreach (var (key, _, _, _) in Captains)
        {
            var ship = ships.FirstOrDefault(s => ShipName(s).EndsWith(key, StringComparison.OrdinalIgnoreCase));
            if (ship == null)
                return false;
            byKey[key] = ship;
        }

        var captains = Captains.Select(c => CaptainOf(byKey[c.Ship])).ToList();
        if (captains.Any(c => c == null))
            return false;

        // Only an expedition whose officers have never had skills: anything played or already set up is left alone.
        if (captains.Any(c => Db(c!).Skills.Values.Any(v => v > 0)))
            return false;

        var flagShip = byKey[FlagShip];
        if (!flagShip.TryGetDataBlob<FlagBridgeDB>(out var flag))
            return false;
        if (flag.FlagOfficerID >= 0)
            return false;

        for (int i = 0; i < Captains.Length; i++)
        {
            var db = Db(captains[i]!);
            SetSkill(db, SkillDomain.Command, Captains[i].Command);
            SetSkill(db, SkillDomain.Nav, Captains[i].Nav);
            SetSkill(db, SkillDomain.Survey, Captains[i].Survey);
        }

        // The Flag Officer: the flagship's captain, who stays captain too (the Flag Bridge is a second seat beside the captain).
        var flagOfficer = CaptainOf(flagShip)!;
        var flagDb = Db(flagOfficer);
        flag.FlagOfficerID = flagOfficer.Id;

        // Keep the Flag Officer's own Caution when it is already Bold or Cautious, otherwise make them Bold (same face).
        var flagDoctrine = flagDb.Doctrine ?? OfficerDoctrine.FromSeed(Portraits.SeedOf(flagOfficer));
        bool flagCautious;
        if (flagDoctrine.Bold || flagDoctrine.Cautious)
            flagCautious = flagDoctrine.Cautious;
        else
        {
            // Keep their face: only the Caution axis moves, to the middle of the Bold band.
            var bold = flagDoctrine.Clone();
            bold.Caution = 1f / 6;
            flagDb.Doctrine = bold;
            flagCautious = false;
        }

        // One free officer with the opposite Caution.
        int factionId = fleet.FactionOwnerID;
        bool spareExists = game.GlobalManagerDictionary.Values
            .SelectMany(m => m.GetAllEntitiesWithDataBlob<CommanderDB>())
            .Any(p => p.FactionOwnerID == factionId && Db(p).Name == SpareOfficerName);
        if (!spareExists)
        {
            int seed = SeedFor(cautious: !flagCautious);
            var spareDB = new CommanderDB(SpareOfficerName, 6, DataStructures.CommanderTypes.Navy)
            {
                PortraitSeed = seed,
                Doctrine = OfficerDoctrine.FromSeed(seed),
                CommissionedOn = game.TimePulse.GameGlobalDateTime - TimeSpan.FromDays(365.25 * 10),
                RankedOn = game.TimePulse.GameGlobalDateTime - TimeSpan.FromDays(365),
            };
            SetSkill(spareDB, SkillDomain.Command, 28);
            SetSkill(spareDB, SkillDomain.Nav, 30);
            CommanderFactory.Create(fleet.Manager, factionId, spareDB);
        }
        return true;
    }

    static void SetSkill(CommanderDB db, SkillDomain domain, int points)
    {
        if (points <= 0)
            return;
        db.Skills[domain] = points;
        db.Experience = db.Skills.Values.Sum();
    }
}
