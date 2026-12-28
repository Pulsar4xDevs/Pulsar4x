using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Thrumbrood;
using Pulsar4X.Weapons;

namespace Pulsar4X.Salvage;

/// <summary>What <see cref="Wrecks.Take"/> takes first.</summary>
public enum WreckTakeOrder
{
    /// <summary>A salvage module (spec item 5): intact parts whole, then damaged and destroyed parts as raw materials, then the hull. Never cargo.</summary>
    Salvage,
    /// <summary>Decay above the system cap (spec item 7): scrap, then parts lightest first, then the hull, then cargo. Nothing is recovered.</summary>
    Decay,
    /// <summary>
    /// A Thrumbrood creature eating (docs/plans/thrumbrood-combat-plan.md slice D): scrap, then the hull, then parts lightest first
    /// (a part eaten to the end is returned whole in <see cref="WreckTake.Parts"/>), then, on a creature's wreck only, its stores'
    /// biomass and chitin. Other cargo is left for salvors. Nothing goes into a hold: the caller feeds the creature.
    /// </summary>
    Eat,
}

/// <summary>What <see cref="Wrecks.Take"/> took.</summary>
public sealed class WreckTake
{
    /// <summary>Intact parts taken whole (each went into the salvor's hold as a component at its health).</summary>
    public List<WreckPart> Parts { get; } = new();

    /// <summary>Raw materials recovered, units by cargo id.</summary>
    public Dictionary<string, long> Resources { get; } = new(StringComparer.Ordinal);

    /// <summary>Mass taken off the wreck, kg.</summary>
    public double TakenKg { get; set; }

    /// <summary>Budget left over: the next part needs more than was given, kg.</summary>
    public double LeftKg { get; set; }

    /// <summary>Why the take stopped early (the hold is full), or null.</summary>
    public string? Stopped { get; set; }
}

/// <summary>
/// Wrecks (docs/plans/wrecks-salvage-spec.md): when a ship is wrecked, how a wreck is made from it, what is taken from it, how it is
/// shot at, how it cools and when it is removed. A wreck is a new neutral entity: the dead ship entity is destroyed as before.
/// </summary>
public static class Wrecks
{
    public const string HoldFull = "The hold is full.";

    public static bool IsWreck(Entity entity) => entity != null && entity.IsValid && entity.HasDataBlob<WreckDB>();

    public static bool IsLifeboat(Entity entity) => entity != null && entity.IsValid && entity.HasDataBlob<LifeboatDB>();

    // ---------------- when a ship is wrecked (spec item 1) ----------------

    /// <summary>What a ship had before a damage result: a bridge, power, crew bunks. The wreck triggers compare with it.</summary>
    public readonly record struct ShipState(bool Bridge, bool Power, int Berths);

    /// <summary>True for a part that supplies power: a generator (reactor, fuel cell, solar panel) or a battery.</summary>
    public static bool IsPowerSupply(ComponentDesign design)
        => design.HasAttribute<EnergyGenerationAtb>() || design.HasAttribute<EnergyStoreAtb>() || design.HasAttribute<EnergySolarGenerationAtb>();

    public static ShipState StateOf(Entity ship)
    {
        var mounted = ShipCrew.Mounted(ship);
        return new ShipState(
            mounted.Any(m => ShipCrew.IsBridge(m.design)),
            mounted.Any(m => IsPowerSupply(m.design)),
            ShipCrew.Berths(mounted));
    }

    /// <summary>
    /// Why the ship is wrecked now, or null when it fights on. A crewed ship (it had a bridge) is wrecked when its last bridge is
    /// destroyed, when all its power supply (generators and batteries) is destroyed, or when no one is left aboard. An automated
    /// ship is wrecked when all its power supply is destroyed. Any ship is wrecked when its last part is gone.
    /// </summary>
    public static string? WreckReason(Entity ship, ShipState before)
    {
        if (!ship.HasDataBlob<ShipInfoDB>() || !ship.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return null;
        if (instances.AllComponents.Count == 0)
            return "its last part was destroyed";
        var now = StateOf(ship);
        if (before.Power && !now.Power)
            return "all its power supply was destroyed";
        if (before.Bridge && !now.Bridge)
            return "its last bridge was destroyed";
        // Troops keep a ship going, those that have boarded it too.
        if (before.Bridge && ship.TryGetDataBlob<ShipCrewDB>(out var crew) && crew.Aboard <= 0 && Pulsar4X.GroundCombat.ShipBoarding.TroopsAboard(ship) == 0)
            return "all its crew are dead";
        return null;
    }

    /// <summary>
    /// Crew lost with destroyed crew quarters: the share of the crew that bunked in them (the berths lost over the berths before).
    /// Returns how many died. The captain is an officer in the bridge's cabins and is not counted.
    /// </summary>
    public static int KillCrewInLostQuarters(Entity ship, ShipState before)
    {
        if (before.Berths <= 0 || !ship.TryGetDataBlob<ShipCrewDB>(out var db))
            return 0;
        int berths = ShipCrew.Berths(ShipCrew.Mounted(ship));
        if (berths >= before.Berths)
            return 0;
        int crew = ShipCrew.CrewAboard(ship);
        int killed = berths <= 0 ? crew : (int)Math.Round(crew * (before.Berths - berths) / (double)before.Berths);
        killed = Math.Clamp(killed, 0, crew);
        if (killed > 0)
            db.Aboard -= killed;
        return killed;
    }

    // ---------------- making the wreck ----------------

    /// <summary>
    /// The ship is wrecked: makes its wreck (and lifeboats when its crew must leave), drops every fire control's lock on it, and
    /// destroys the ship (<see cref="ShipFactory.DestroyShip"/>; its cargo is already in the wreck, so no crates). Returns the
    /// wreck, or null when the ship has no orbit to leave one on (it is then only destroyed). Only combat deaths and a creature
    /// that starves come here: scrapping and recycling call <see cref="ShipFactory.DestroyShip"/> and leave nothing.
    /// </summary>
    public static Entity? WreckAndDestroy(Entity ship, string reason, bool fire = false)
    {
        // Whichever end of a tow it is, the other goes on without it: the wreck drifts on an orbit of its own.
        Pulsar4X.Towing.Tow.Release(ship, ship.StarSysDateTime, "it was wrecked.");
        Entity? wreck = null;
        try
        {
            wreck = FromShip(ship, fire);
        }
        catch (Exception e)
        {
            // A wreck that cannot be made must not keep the ship alive.
            ship.Manager?.Game?.Events.Publish(Event.Create(EventType.EngineError, ship.StarSysDateTime,
                "Wreck of " + ship.GetDefaultName() + " not made: " + e.Message, null, ship.Manager?.ManagerID, ship.Id));
        }
        DropTargetsOn(ship);
        if (ship.TryGetDataBlob<ThrumbroodDB>(out _))
            ThrumbroodBody.ForgetBody(ship);
        var manager = ship.Manager;
        string name = ship.GetDefaultName();
        int owner = ship.FactionOwnerID;
        var at = ship.StarSysDateTime;
        ShipFactory.DestroyShip(ship);
        manager?.Game?.Events.Publish(Event.Create(EventType.ShipWrecked, at,
            $"{name} was wrecked: {reason}." + (wreck != null ? " Its wreck drifts on its orbit." : ""),
            owner, manager.ManagerID, wreck?.Id));
        return wreck;
    }

    /// <summary>Every fire control in the ship's system that aims at it lets go (spec item 2: automatic targets drop a wrecked ship).</summary>
    public static void DropTargetsOn(Entity ship)
    {
        if (ship.Manager == null)
            return;
        foreach (var entity in ship.Manager.GetAllEntitiesWithDataBlob<ComponentInstancesDB>())
        {
            if (!entity.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            foreach (var part in componentInstancesDB.AllComponents.Values)
                if (part.HasAblity<FireControlAbilityState>() && part.GetAbilityState<FireControlAbilityState>() is { } fc && fc.Target?.Id == ship.Id)
                    fc.SetTarget(null!);
        }
    }

    /// <summary>
    /// Makes the wreck of <paramref name="ship"/> (spec item 2): a neutral entity on the ship's orbit with its design, its parts
    /// and their health (destroyed slots at 0), its hull, its cargo and fuel (moved off the ship), its crew if they stay aboard,
    /// and its heat. The crew who must leave go into lifeboats. Revealed to the former owner and to every faction that had the ship
    /// as a contact. Returns null when the ship has no orbit to leave a wreck on.
    /// </summary>
    public static Entity? FromShip(Entity ship, bool fire = false)
    {
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var info) || info.Design == null
            || !CargoCrates.CanThrowCrates(ship, out var parent, out var manager)
            || !CargoCrates.TryGetFrame(ship, parent, out var position, out var velocity))
            return null;
        var design = info.Design;
        var now = ship.StarSysDateTime;
        string name = ship.TryGetDataBlob<NameDB>(out var names) ? names.OwnersName : "ship";
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));

        var wreck = new WreckDB
        {
            Design = design,
            FormerOwnerId = ship.FactionOwnerID,
            FormerShipName = name,
            DiedAt = now,
            HeatAt = now,
            Organic = ship.HasDataBlob<ThrumbroodDB>(),
        };
        foreach (var part in instances.AllComponents.Values.OrderBy(p => p.SlotId, StringComparer.Ordinal))
            if (part.Design != null)
                wreck.Parts.Add(new WreckPart(part.SlotId ?? "", part.Design, Math.Clamp(part.HealthPercent, 0f, 1f)));
        // Slots of the design no longer mounted were destroyed in the fight: their scrap is left.
        if (design.Components != null)
            for (int row = 0; row < design.Components.Count; row++)
                for (int n = 0; n < design.Components[row].count; n++)
                {
                    string slot = ShipFactory.SlotIdFor(design.Components, row, n);
                    if (!instances.BySlot.ContainsKey(slot))
                        wreck.Parts.Add(new WreckPart(slot, design.Components[row].design, 0));
                }

        double partsMass = design.Components?.Sum(c => (double)c.design.MassPerUnit * c.count) ?? 0;
        wreck.DesignHullMassKg = Math.Max(0, design.MassPerUnit - partsMass);
        wreck.PlateHealth = new Dictionary<string, float>(ShipArmor.DamagedPlates(ship));
        double lost = 0;
        if (wreck.PlateHealth.Count > 0)
        {
            try
            {
                lost = ShipArmor.ArmorDamageFraction(ship, ShipSceneBuilder.Build(ship));
            }
            catch (Exception)
            {
                // No scene: fall back to the damaged share of the plates by count.
                lost = wreck.PlateHealth.Values.Sum(h => 1 - Math.Clamp(h, 0, 1)) / Math.Max(1, wreck.PlateHealth.Count);
            }
        }
        wreck.HullMassKg = wreck.DesignHullMassKg * Math.Clamp(1 - lost, 0, 1);

        // Crew (spec item 3): with working power the life support runs, so the survivors stay aboard; otherwise they take to the boats.
        int people = ship.TryGetDataBlob<ShipCrewDB>(out var crewDb) ? ShipCrew.CrewAboard(ship) : 0;
        bool lifeSupport = instances.AllComponents.Values.Any(p => p.Design != null && IsPowerSupply(p.Design) && p.IsWorking);
        if (people > 0 && lifeSupport)
        {
            wreck.CrewAboard = people;
            wreck.CrewFactionId = ship.FactionOwnerID;
        }
        wreck.Active = wreck.CrewAboard > 0;
        wreck.Heat = Math.Min(1, WreckRules.FreshHeat + (lifeSupport ? WreckRules.ActiveHeat : 0) + (fire || OnFire(ship) ? WreckRules.FireHeat : 0));

        // Cargo and fuel of the surviving holds and tanks move into the wreck's own store.
        var store = new CargoStorageDB { TransferRate = 0, TransferRangeDv_mps = 0 };
        double cargoMass = 0;
        if (ship.TryGetDataBlob<CargoStorageDB>(out var cargo))
        {
            foreach (var (typeId, type) in cargo.TypeStores.ToList())
                foreach (var id in type.CurrentStoreInUnits.Where(kv => kv.Value > 0).Select(kv => kv.Key).OrderBy(k => k).ToList())
                {
                    if (!type.Cargoables.ContainsKey(id))
                        continue;
                    var item = type.Cargoables[id];
                    long units = cargo.RemoveCargoByUnit(item, type.CurrentStoreInUnits[id]);
                    if (units <= 0)
                        continue;
                    if (!store.TypeStores.ContainsKey(item.CargoTypeID))
                        store.TypeStores.Add(item.CargoTypeID, new TypeStore(0));
                    var to = store.TypeStores[item.CargoTypeID];
                    to.MaxVolume += item.VolumePerUnit * units;
                    to.FreeVolume += item.VolumePerUnit * units;
                    store.AddCargoByUnitUnbounded(item, units);
                    cargoMass += item.MassPerUnit * units;
                }
        }

        double mass = Math.Max(1, wreck.HullMassKg + wreck.Parts.Sum(p => p.MassKg) + cargoMass);
        wreck.InitialMassKg = mass;
        var orbit = CargoCrates.MakeOrbit(parent, mass, position, velocity, now);
        if (orbit == null)
            return null;

        var entity = Entity.Create();
        entity.FactionOwnerID = Game.NeutralFactionId;
        manager.AddEntity(entity, new List<BaseDataBlob>
        {
            wreck,
            store,
            MassVolumeDB.NewFromMassAndVolume(mass, Math.Max(1, design.VolumePerUnit)),
            new PositionDB(position, parent),
            new NameDB("Wreck of " + name),
            new ActionQueueDB(),
            new SensorProfileDB { Reflectivity = WreckRules.WreckAlbedo },
        });
        entity.SetDataBlob(orbit);
        SetHeatEmission(entity, wreck);

        var seenBy = WitnessesOf(ship);
        Reveal(manager, seenBy, entity);
        if (people > 0 && wreck.CrewAboard == 0)
            Lifeboats(ship, parent, manager, position, velocity, people, seenBy);
        return entity;
    }

    /// <summary>True while the ship's damage state says a fire still burns aboard.</summary>
    static bool OnFire(Entity ship) => ship.TryGetDataBlob<ShipDamageStateDB>(out var state) && state.ChangesOverTime;

    /// <summary>The former owner, and every faction that has the ship as a sensor contact now (spec item 4: they saw it die).</summary>
    static HashSet<int> WitnessesOf(Entity ship)
    {
        var game = ship.Manager.Game;
        var factions = new HashSet<int> { ship.FactionOwnerID };
        foreach (var id in game.Factions.Keys)
            if (ship.Manager.HasSensorContact(id, ship.Id))
                factions.Add(id);
        return factions;
    }

    static void Reveal(EntityManager manager, IEnumerable<int> factions, Entity entity)
    {
        foreach (int id in factions)
            if (id != Game.NeutralFactionId && manager.Game.Factions.ContainsKey(id))
                manager.ShowNeutralEntityToFaction(id, entity.Id);
    }

    /// <summary>The crew who must leave a wreck take to the lifeboats: one small neutral body on the ship's orbit (spec item 3).</summary>
    static Entity? Lifeboats(Entity ship, Entity parent, EntityManager manager, Vector3 position, Vector3 velocity, int people, IEnumerable<int> seenBy)
    {
        double mass = people * WreckRules.LifeboatKgPerPerson;
        // The boats push off a little way from the wreck.
        var offset = position.Length() > 0 ? position * (50 / position.Length()) : new Vector3(50, 0, 0);
        var orbit = CargoCrates.MakeOrbit(parent, mass, position + offset, velocity, ship.StarSysDateTime);
        if (orbit == null)
            return null;
        string name = ship.TryGetDataBlob<NameDB>(out var names) ? names.OwnersName : "ship";
        var boat = Entity.Create();
        boat.FactionOwnerID = Game.NeutralFactionId;
        manager.AddEntity(boat, new List<BaseDataBlob>
        {
            new LifeboatDB { Crew = people, FactionId = ship.FactionOwnerID, ShipName = name, LaunchedAt = ship.StarSysDateTime },
            MassVolumeDB.NewFromMassAndVolume(mass, Math.Max(1, people)),
            new PositionDB(position + offset, parent),
            new NameDB($"Lifeboats of {name} ({people} crew)"),
            new ActionQueueDB(),
            new SensorProfileDB(),
        });
        boat.SetDataBlob(orbit);
        // Warm bodies and a beacon: about a kilowatt of heat per person.
        if (!boat.TryGetDataBlob<SensorProfileDB>(out var profile)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        profile.EmittedEMSpectra.Add(new EMData { SourceEntity = boat, WaveForm = InfraredOf(WreckRules.HeatTemperatureK), Magnitude = people * 1000.0 });
        Reveal(manager, seenBy, boat);
        return boat;
    }

    // ---------------- heat (spec item 4) ----------------

    static EMWaveForm InfraredOf(double kelvin)
    {
        double peak = SensorTools.StarPeakWavelengthNm(kelvin - 273.15);
        return new EMWaveForm(peak * 0.5, peak, peak * 3);
    }

    /// <summary>The wreck's infrared from its heat: heat × mass × <see cref="WreckRules.HeatWattsPerKg"/>; nothing when cold.</summary>
    internal static void SetHeatEmission(Entity entity, WreckDB wreck)
    {
        if (!entity.TryGetDataBlob<SensorProfileDB>(out var profile))
            return;
        profile.EmittedEMSpectra.Clear();
        if (wreck.Heat <= 0)
            return;
        double mass = entity.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.MassDry : wreck.InitialMassKg;
        profile.EmittedEMSpectra.Add(new EMData { SourceEntity = entity, WaveForm = InfraredOf(WreckRules.HeatTemperatureK), Magnitude = wreck.Heat * mass * WreckRules.HeatWattsPerKg });
    }

    /// <summary>The heat after <paramref name="days"/>: halves every <see cref="WreckRules.ColdHalfLifeDays"/> (or
    /// <see cref="WreckRules.ActiveHalfLifeDays"/> while its power runs), and is 0 once under <see cref="WreckRules.ColdHeat"/>.</summary>
    public static double Cooled(double heat, bool active, double days)
    {
        double half = active ? WreckRules.ActiveHalfLifeDays : WreckRules.ColdHalfLifeDays;
        double after = heat * Math.Pow(0.5, Math.Max(0, days) / half);
        return after < WreckRules.ColdHeat ? 0 : after;
    }

    /// <summary>Brings the wreck's heat up to <paramref name="now"/> and sets its emission.</summary>
    public static void Cool(Entity entity, DateTime now)
    {
        if (!entity.TryGetDataBlob<WreckDB>(out var wreck)) throw new KeyNotFoundException(nameof(WreckDB));
        wreck.Active = wreck.Active && wreck.CrewAboard > 0;
        double days = (now - wreck.HeatAt).TotalDays;
        if (days > 0)
        {
            wreck.Heat = Cooled(wreck.Heat, wreck.Active, days);
            wreck.HeatAt = now;
        }
        SetHeatEmission(entity, wreck);
    }

    // ---------------- what is left ----------------

    /// <summary>Mass of the wreck's cargo and fuel, kg.</summary>
    public static double CargoMassKg(Entity entity)
    {
        if (!entity.TryGetDataBlob<CargoStorageDB>(out var store))
            return 0;
        double kg = 0;
        foreach (var type in store.TypeStores.Values)
            foreach (var (id, units) in type.CurrentStoreInUnits)
                if (units > 0 && type.Cargoables.TryGetValue(id, out var item))
                    kg += units * item.MassPerUnit;
        return kg;
    }

    /// <summary>Mass of the wreck now, kg: hull left, parts (destroyed ones as their scrap), cargo.</summary>
    public static double MassKg(Entity entity)
    {
        if (!entity.TryGetDataBlob<WreckDB>(out var wreck)) throw new KeyNotFoundException(nameof(WreckDB));
        return wreck.HullMassKg + wreck.Parts.Sum(p => p.MassKg) + CargoMassKg(entity);
    }

    /// <summary>Sets the wreck's mass after something was taken (its volume stays the design's).</summary>
    public static void Refresh(Entity entity)
    {
        double mass = Math.Max(1, MassKg(entity));
        if (entity.TryGetDataBlob<MassVolumeDB>(out var mv))
            entity.SetDataBlob(MassVolumeDB.NewFromMassAndVolume(mass, Math.Max(1, mv.Volume_m3)));
        if (!entity.TryGetDataBlob<WreckDB>(out var wreckDB)) throw new KeyNotFoundException(nameof(WreckDB));
        SetHeatEmission(entity, wreckDB);
    }

    /// <summary>True when nothing is left to salvage: no parts, no hull, no cargo, no one aboard.</summary>
    public static bool IsSpent(Entity entity)
    {
        if (!entity.TryGetDataBlob<WreckDB>(out var wreck)) throw new KeyNotFoundException(nameof(WreckDB));
        return wreck.Parts.Count == 0 && wreck.HullMassKg < 1 && wreck.CrewAboard == 0 && CargoMassKg(entity) <= 0;
    }

    /// <summary>Removes a wreck with nothing left and no transfer under way. Returns true when it was removed.</summary>
    public static bool RemoveIfSpent(Entity entity, string why = "was stripped bare")
    {
        if (!IsWreck(entity) || entity.HasDataBlob<CargoTransferDB>() || !IsSpent(entity))
            return false;
        if (entity.TryGetDataBlob<CargoStorageDB>(out var store) && store.EscroItems.Count > 0)
            return false;
        BreakUp(entity, why);
        return true;
    }

    /// <summary>The wreck goes: its cargo is thrown clear as crates (as a destroyed ship's is), any crew aboard die, and those who could see it are told.</summary>
    public static void BreakUp(Entity entity, string why)
    {
        if (!entity.TryGetDataBlob<WreckDB>(out var wreck)) throw new KeyNotFoundException(nameof(WreckDB));
        var manager = entity.Manager;
        if (CargoMassKg(entity) > 0)
            CargoCrates.DropAllCargo(entity);
        var watchers = manager?.Game?.Factions.Keys.Where(f => manager.GetFilteredEntities(EntityFilter.Neutral, f).Any(e => e.Id == entity.Id)).ToList() ?? new List<int>();
        string text = $"The wreck of {wreck.FormerShipName} {why}." + (wreck.CrewAboard > 0 ? $" {wreck.CrewAboard} crew aboard were lost." : "");
        foreach (int f in watchers)
            manager!.Game.Events.Publish(Event.Create(EventType.WreckBrokenUp, entity.StarSysDateTime, text, f, manager.ManagerID, entity.Id));
        entity.Destroy();
    }

    // ---------------- taking from a wreck (salvage, decay; later the Thrumbrood) ----------------

    /// <summary>Build composition of one part (or any design) as the former owner built it: its resources, parts expanded, as mass shares.</summary>
    public static Dictionary<string, double> CompositionOf(Entity wreckEntity, Pulsar4X.Interfaces.IConstructableDesign design)
    {
        var game = wreckEntity.Manager.Game;
        if (!wreckEntity.TryGetDataBlob<WreckDB>(out var wreck)) throw new KeyNotFoundException(nameof(WreckDB));
        var info = game.Factions.TryGetValue(wreck.FormerOwnerId, out var owner) && owner.TryGetDataBlob<FactionInfoDB>(out var i) ? i : null;
        return Pulsar4X.Industry.ScrapRecycling.CompositionOf(info, design);
    }

    /// <summary>Raw materials of the whole hull (armour and supports), by cargo id: the hull scrap's composition.</summary>
    static Dictionary<string, double> HullResources(WreckDB wreck, Func<string, ICargoable?> find)
    {
        var design = wreck.Design;
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        double supportKg = Math.Min(design.SupportMassKg, wreck.DesignHullMassKg);
        double armourKg = Math.Max(0, wreck.DesignHullMassKg - supportKg);
        void Add(string? id, double kg)
        {
            if (string.IsNullOrEmpty(id) || kg <= 0 || find(id) is not { MassPerUnit: > 0 } good)
                return;
            result[id] = result.GetValueOrDefault(id) + kg / good.MassPerUnit;
        }
        Add(design.Armor.type?.ResourceID, armourKg);
        // The support material is the only material cost a hull has of its own.
        var support = design.MaterialCosts.Keys.FirstOrDefault(id => id != design.Armor.type?.ResourceID && find(id) != null);
        Add(support, supportKg);
        return result;
    }

    /// <summary>Finds a cargo id in the first faction's goods that has it.</summary>
    static Func<string, ICargoable?> GoodsOf(params FactionInfoDB?[] infos)
        => id =>
        {
            foreach (var info in infos)
                if (info != null && info.Data.CargoGoods.Contains(id))
                    return info.Data.CargoGoods.GetAny(id);
            return null;
        };

    /// <summary>
    /// Takes up to <paramref name="kg"/> from the wreck in <paramref name="order"/>, the one call salvage, decay and (later) the
    /// Thrumbrood share. With a <paramref name="salvor"/>, what is taken goes into its holds (intact parts as components at their
    /// health, the rest as scrap with its build composition, industry-water slice 3) and the take stops when they are full. Without one, it is lost. The wreck's
    /// mass is refreshed; a spent wreck is not removed here (<see cref="RemoveIfSpent"/>).
    /// </summary>
    public static WreckTake Take(Entity wreckEntity, double kg, WreckTakeOrder order, Entity? salvor = null)
    {
        if (!wreckEntity.TryGetDataBlob<WreckDB>(out var wreck)) throw new KeyNotFoundException(nameof(WreckDB));
        var take = new WreckTake();
        double budget = Math.Max(0, kg);
        var hold = salvor != null && salvor.TryGetDataBlob<CargoStorageDB>(out var h) ? h : null;
        var salvorInfo = salvor?.GetFactionOwner?.TryGetDataBlob<FactionInfoDB>(out var si) == true ? si : null;
        var ownerInfo = wreckEntity.Manager.Game.Factions.TryGetValue(wreck.FormerOwnerId, out var o) && o.TryGetDataBlob<FactionInfoDB>(out var oi) ? oi : null;
        var find = GoodsOf(salvorInfo, ownerInfo);

        // Stores scrap (kg, rounded down) with its composition when it fits; false (and nothing stored) when it does not.
        // With no scrap good known to the salvor or the former owner the scrap is lost.
        var scrapGood = find(Pulsar4X.Industry.ScrapRecycling.ScrapId);
        bool StoreScrap(double kg, IReadOnlyDictionary<string, double> composition)
        {
            long units = scrapGood is { MassPerUnit: > 0 } ? (long)Math.Floor(kg / scrapGood.MassPerUnit + 1e-9) : 0;
            if (hold == null || units <= 0)
                return true;
            if (hold.GetFreeUnitSpace(scrapGood!) < units)
                return false;
            Blends.Add(hold, scrapGood!, units, composition);
            take.Resources[scrapGood!.UniqueID] = take.Resources.GetValueOrDefault(scrapGood.UniqueID) + units;
            return true;
        }

        if (order == WreckTakeOrder.Salvage)
        {
            // 1. Intact parts whole, best first.
            foreach (var part in wreck.Parts.Where(p => p.Intact).OrderByDescending(p => p.Health).ThenBy(p => p.SlotId, StringComparer.Ordinal).ToList())
            {
                if (part.Design.MassPerUnit > budget)
                {
                    take.LeftKg = budget;
                    Finish();
                    return take;
                }
                if (hold != null)
                {
                    var instance = new ComponentInstance(part.Design) { HealthPercent = part.Health };
                    if (hold.GetFreeUnitSpace(instance) < 1 || hold.AddCargoByUnit(instance, 1) < 1)
                        return Stop();
                }
                budget -= part.Design.MassPerUnit;
                take.TakenKg += part.Design.MassPerUnit;
                take.Parts.Add(part);
                wreck.Parts.Remove(part);
            }
            // 2. Damaged and destroyed parts as raw materials.
            foreach (var part in wreck.Parts.Where(p => !p.Intact).OrderByDescending(p => p.Health).ThenBy(p => p.SlotId, StringComparer.Ordinal).ToList())
            {
                double cost = part.MassKg;
                if (cost > budget)
                {
                    take.LeftKg = budget;
                    Finish();
                    return take;
                }
                if (!StoreScrap(cost * WreckRules.SalvageScrapShare, CompositionOf(wreckEntity, part.Design)))
                    return Stop();
                budget -= cost;
                take.TakenKg += cost;
                wreck.Parts.Remove(part);
            }
            // 3. The hull, as its materials.
            if (wreck.HullMassKg > 0 && budget > 0 && wreck.DesignHullMassKg > 0)
            {
                double cut = Math.Min(budget, wreck.HullMassKg);
                double before = wreck.HullMassKg, after = before - cut;
                if (after < 1)
                    after = 0;
                var hullMix = HullResources(wreck, find).ToDictionary(kv => kv.Key, kv => kv.Value * (double)(find(kv.Key)?.MassPerUnit ?? 1));
                if (!StoreScrap((before - after) * WreckRules.SalvageScrapShare, Pulsar4X.Api.BlendMath.Cap(hullMix)))
                    return Stop();
                budget -= before - after;
                take.TakenKg += before - after;
                wreck.HullMassKg = after;
            }
        }
        else if (order == WreckTakeOrder.Eat)
        {
            // 1. Scrap: what is left of the destroyed parts.
            foreach (var part in wreck.Parts.Where(p => p.Health <= 0).OrderBy(p => p.SlotId, StringComparer.Ordinal).ToList())
            {
                if (budget <= 0)
                    break;
                double m = part.MassKg;
                if (m <= budget)
                {
                    budget -= m;
                    take.TakenKg += m;
                    wreck.Parts.Remove(part);
                    continue;
                }
                part.ScrapShare = (float)Math.Max(0, part.ScrapShare * (1 - budget / m));
                take.TakenKg += budget;
                budget = 0;
            }
            // 2. The hull.
            if (budget > 0 && wreck.HullMassKg > 0)
            {
                double cut = Math.Min(budget, wreck.HullMassKg);
                wreck.HullMassKg -= cut;
                if (wreck.HullMassKg < 1)
                    wreck.HullMassKg = 0;
                budget -= cut;
                take.TakenKg += cut;
            }
            // 3. The parts, lightest first. A part being eaten is that much lighter, and no better than what is left of it; eaten to
            //    the end, it is returned whole.
            foreach (var part in wreck.Parts.Where(p => p.Health > 0).OrderBy(p => p.Design.MassPerUnit).ThenBy(p => p.SlotId, StringComparer.Ordinal).ToList())
            {
                if (budget <= 0)
                    break;
                double left = part.MassKg;
                if (left <= budget)
                {
                    budget -= left;
                    take.TakenKg += left;
                    take.Parts.Add(part);
                    wreck.Parts.Remove(part);
                    continue;
                }
                part.EatenKg += budget;
                part.Health = (float)Math.Clamp(1 - part.EatenKg / part.Design.MassPerUnit, 1e-6, part.Health);
                take.TakenKg += budget;
                budget = 0;
            }
            // 4. A creature's wreck: its stores' biomass and chitin are food too.
            if (budget > 0 && wreck.Organic && wreckEntity.TryGetDataBlob<CargoStorageDB>(out var store)
                && wreckEntity.Manager.Game.Factions.TryGetValue(wreck.FormerOwnerId, out var brood)
                && brood.TryGetDataBlob<ThrumbroodFactionDB>(out var broodDB))
            {
                var food = new[] { broodDB.Settings.BiomassId, broodDB.Settings.ChitinId };
                foreach (var type in store.TypeStores.Values.ToList())
                    foreach (var (id, units) in type.CurrentStoreInUnits.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key).ToList())
                    {
                        if (budget <= 0 || !type.Cargoables.TryGetValue(id, out var item) || !food.Contains(item.UniqueID) || item.MassPerUnit <= 0)
                            continue;
                        long n = Math.Min(units, (long)Math.Ceiling(budget / item.MassPerUnit));
                        long removed = store.RemoveCargoByUnit(item, n);
                        budget -= removed * item.MassPerUnit;
                        take.TakenKg += removed * item.MassPerUnit;
                    }
            }
        }
        else
        {
            // Decay: scrap first, then parts lightest first (a part partly gone loses health), then the hull, then cargo.
            foreach (var part in wreck.Parts.OrderBy(p => p.Health > 0 ? 1 : 0).ThenBy(p => p.MassKg).ThenBy(p => p.SlotId, StringComparer.Ordinal).ToList())
            {
                if (budget <= 0)
                    break;
                double m = part.MassKg;
                if (m <= budget)
                {
                    budget -= m;
                    take.TakenKg += m;
                    wreck.Parts.Remove(part);
                    continue;
                }
                // Partly worn away: a working part loses health (down to scrap), scrap loses its share.
                if (part.Health > 0)
                    part.Health = Math.Max(0, part.Health - (float)(budget / part.Design.MassPerUnit));
                else
                    part.ScrapShare = (float)Math.Max(0, part.ScrapShare * (1 - budget / m));
                take.TakenKg += budget;
                budget = 0;
            }
            if (budget > 0 && wreck.HullMassKg > 0)
            {
                double cut = Math.Min(budget, wreck.HullMassKg);
                wreck.HullMassKg -= cut;
                if (wreck.HullMassKg < 1)
                    wreck.HullMassKg = 0;
                budget -= cut;
                take.TakenKg += cut;
            }
            if (budget > 0 && wreckEntity.TryGetDataBlob<CargoStorageDB>(out var store))
            {
                foreach (var type in store.TypeStores.Values.ToList())
                    foreach (var (id, units) in type.CurrentStoreInUnits.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key).ToList())
                    {
                        if (budget <= 0 || !type.Cargoables.TryGetValue(id, out var item) || item.MassPerUnit <= 0)
                            continue;
                        long n = Math.Min(units, (long)Math.Ceiling(budget / item.MassPerUnit));
                        long removed = store.RemoveCargoByUnit(item, n);
                        budget -= removed * item.MassPerUnit;
                        take.TakenKg += removed * item.MassPerUnit;
                    }
            }
        }
        Finish();
        return take;

        WreckTake Stop()
        {
            take.Stopped = HoldFull;
            take.LeftKg = budget;
            Finish();
            return take;
        }

        void Finish()
        {
            if (take.TakenKg > 0)
                Refresh(wreckEntity);
        }
    }

    // ---------------- shooting at a wreck (spec item 2) ----------------

    /// <summary>
    /// Hits on a wreck (a player's or AI's forced fire): their energy cuts away <see cref="WreckRules.ShotJoulesPerKg"/> per kg,
    /// shared between the hull and a part picked by the system's random stream, by mass. A part shot to nothing is left as scrap.
    /// When no hull and no working part are left the wreck breaks up. Returns what it did, in a ship's terms: a destroyed wreck is
    /// <see cref="DamageApplication.ShipDestroyed"/>.
    /// </summary>
    public static DamageApplication Hit(Entity wreckEntity, IReadOnlyList<Pulsar4X.Damage.Abstractions.DamageEvent> events)
    {
        var empty = Pulsar4X.Damage.Abstractions.DamageResult.Empty("wreck");
        if (!IsWreck(wreckEntity))
            return new DamageApplication(empty, 0, 0, 0, false);
        if (!wreckEntity.TryGetDataBlob<WreckDB>(out var wreck)) throw new KeyNotFoundException(nameof(WreckDB));
        double kg = events.Sum(e => Math.Max(0, e.IncomingEnergyJ)) / WreckRules.ShotJoulesPerKg;
        int damaged = 0, destroyed = 0;
        var live = wreck.Parts.Where(p => p.Health > 0).ToList();
        double liveMass = live.Sum(p => (double)p.Design.MassPerUnit);
        double total = wreck.HullMassKg + liveMass;
        if (kg > 0 && total > 0)
        {
            double toHull = kg * wreck.HullMassKg / total;
            wreck.HullMassKg = Math.Max(0, wreck.HullMassKg - toHull);
            if (wreck.HullMassKg < 1)
                wreck.HullMassKg = 0;
            double toParts = kg - toHull;
            while (toParts > 0 && live.Count > 0)
            {
                var part = live[wreckEntity.Manager.RNGNext(live.Count)];
                double left = part.Health * (double)part.Design.MassPerUnit;
                double cut = Math.Min(left, toParts);
                part.Health = (float)Math.Max(0, (left - cut) / part.Design.MassPerUnit);
                toParts -= cut;
                damaged++;
                if (part.Health <= 0)
                {
                    part.Health = 0;
                    destroyed++;
                    live.Remove(part);
                }
            }
        }
        // A crew still aboard is killed by what kills the wreck, and loses its share of the parts.
        bool gone = wreck.HullMassKg <= 0 && wreck.Parts.All(p => p.Health <= 0);
        if (gone)
        {
            BreakUp(wreckEntity, "was shot to pieces");
            return new DamageApplication(empty, damaged, 0, destroyed, true);
        }
        Refresh(wreckEntity);
        return new DamageApplication(empty, damaged, 0, destroyed, false);
    }
}
