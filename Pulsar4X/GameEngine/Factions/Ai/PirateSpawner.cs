using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>
    /// Occasional pirates (Q10, Q11; proposal 5.9). Quiet for the first <see cref="FactionAiSettings.PirateFirstDay"/> days, then a
    /// roll every <see cref="FactionAiSettings.PirateEveryDays"/> from the game seed and the roll number (no wall clock, no shared
    /// stream), at most <see cref="FactionAiSettings.PirateMaxAlive"/> alive, and never within
    /// <see cref="FactionAiSettings.PirateFactionHeadroom"/> of the 32-faction mask. A pirate is a placed faction blueprint: one
    /// stock gunship with a captain near a body of a system that has a computer colony, Hostile both ways, and the Pirate profile.
    /// </summary>
    public static class PirateSpawner
    {
        public const string NamePrefix = "Free Corsairs";
        public const string PirateSpecies = "species-human";

        /// <summary>Why the last roll did not spawn (for the tests and the dev panel).</summary>
        public static string LastRefusal { get; private set; } = "";

        internal static void Tick(Game game, DateTime now)
        {
            if (!FactionAiSettings.PiratesEnabled)
                return;
            var state = State(game);
            double day = (now - state.GameStart).TotalDays;
            if (day < FactionAiSettings.PirateFirstDay)
                return;
            int roll = (int)Math.Floor((day - FactionAiSettings.PirateFirstDay) / FactionAiSettings.PirateEveryDays);
            if (roll < state.NextRoll)
                return;
            state.NextRoll = roll + 1;
            var random = new Pcg32Random(SeedTree.Derive(SeedTree.Root(game.Settings.MasterSeed), "pirate-spawn", roll));
            if (random.NextDouble() >= FactionAiSettings.PirateChance)
            {
                LastRefusal = "roll";
                return;
            }
            TrySpawn(game, now, random, out _);
        }

        /// <summary>Where the roll count lives: on the space master faction, so it is saved with the game.</summary>
        static PirateStateDB State(Game game)
        {
            var master = game.GameMasterFaction;
            if (!master.TryGetDataBlob<PirateStateDB>(out var state))
            {
                state = new PirateStateDB { GameStart = game.TimePulse.GameGlobalDateTime };
                master.SetDataBlob(state);
            }
            return state;
        }

        /// <summary>Pirate factions alive now.</summary>
        public static int Alive(Game game)
            => game.Factions.Values.Count(f => f.IsValid && f.TryGetDataBlob<FactionAiDB>(out var db) && db.Kind == FactionAiProfileKind.Pirate);

        /// <summary>Q10: a new faction may be made only well inside the faction mask (live count and the mask index both).</summary>
        public static bool CapAllows(Game game, out string reason)
        {
            int limit = Game.MaxFactions - FactionAiSettings.PirateFactionHeadroom;
            if (game.Factions.Count >= limit)
            {
                reason = $"faction cap: {game.Factions.Count} factions, pirates stop at {limit}";
                return false;
            }
            if (game.NextFactionMaskIndex >= limit)
            {
                reason = $"faction mask: index {game.NextFactionMaskIndex}, pirates stop at {limit}";
                return false;
            }
            reason = "";
            return true;
        }

        /// <summary>Spawns one pirate faction now if the cap, the alive limit and the data allow. The seeded stream picks the place.</summary>
        public static Entity? TrySpawn(Game game, DateTime now, Random random, out string reason)
        {
            if (Alive(game) >= FactionAiSettings.PirateMaxAlive)
            {
                reason = LastRefusal = "pirates already about";
                return null;
            }
            if (!CapAllows(game, out reason))
            {
                LastRefusal = reason;
                return null;
            }
            var data = game.StartingGameData;
            if (data?.ShipDesigns == null || !data.ShipDesigns.TryGetValue(FactionAiSettings.PirateShipDesignId, out var design))
            {
                reason = LastRefusal = "no pirate ship design in the data";
                return null;
            }
            var species = data.Species.ContainsKey(PirateSpecies) ? PirateSpecies : data.Species.Keys.OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault();
            var system = game.Systems
                .Where(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Any(c => FactionAi.HasBrain(game, c.FactionOwnerID)))
                .OrderBy(s => s.ID, StringComparer.Ordinal)
                .ToList();
            if (system.Count == 0 || species == null)
            {
                reason = LastRefusal = "no system with a computer colony";
                return null;
            }
            var where = system[random.Next(system.Count)];
            var bodies = where.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                .Where(b => b.IsValid && b.HasDataBlob<NameDB>())
                .OrderBy(b => b.Id)
                .ToList();
            var asteroids = bodies.Where(b => (b.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB) ? systemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).BodyType == BodyType.Asteroid).ToList();
            var pool = asteroids.Count > 0 ? asteroids : bodies;
            if (pool.Count == 0)
            {
                reason = LastRefusal = "no body to hide at";
                return null;
            }
            var body = pool[random.Next(pool.Count)];
            int number = State(game).Spawned + 1;
            string name = number == 1 ? NamePrefix : $"{NamePrefix} {number}";

            if (!body.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
            var blueprint = new FactionBlueprint
            {
                UniqueID = "pirate-" + number,
                Name = name,
                Abbreviation = "FC" + number,
                Species = species,
                Stance = "Hostile",
                System = where.ID,
                Body = nameDB.DefaultName,
                StartingFunds = 0,
                ComponentDesigns = design.Components.Select(c => c.Id).Distinct(StringComparer.Ordinal).ToList(),
                ShipDesigns = new List<string> { design.UniqueID },
                Fleets = new List<FactionBlueprint.FleetBlueprint>
                {
                    new()
                    {
                        Name = name + " Raiders",
                        Ships = new List<FactionBlueprint.ShipBlueprint>
                        {
                            new()
                            {
                                DesignId = design.UniqueID,
                                Name = name + " Cutlass",
                                Cargo = new List<FactionBlueprint.CargoBlueprint>
                                {
                                    new() { Id = FactionAiSettings.PirateFuelId, Amount = FactionAiSettings.PirateFuel, Type = "byVolume" },
                                },
                            },
                        },
                    },
                },
                AiProfile = nameof(FactionAiProfileKind.Pirate),
            };
            var pirate = FactionFactory.PlaceFaction(game, data, blueprint);
            if (pirate == null)
            {
                reason = LastRefusal = "the pirate could not be placed";
                return null;
            }
            State(game).Spawned = number;
            reason = LastRefusal = "";
            var concerned = where.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Select(c => c.FactionOwnerID).Distinct().OrderBy(i => i).ToList();
            if (!body.TryGetDataBlob<NameDB>(out var bodyNameDB)) throw new KeyNotFoundException(nameof(NameDB));
            game.Events.Publish(Event.Create(EventType.PirateSighted, now,
                $"Pirates: {name} raiders seen near {bodyNameDB.DefaultName}.", pirate.Id, where.ID, null, concerned));
            return pirate;
        }
    }

    /// <summary>The pirate rolls so far, on the space master faction (saved).</summary>
    public class PirateStateDB : BaseDataBlob
    {
        public DateTime GameStart;
        public int NextRoll;
        public int Spawned;

        public PirateStateDB() { }

        public PirateStateDB(PirateStateDB db)
        {
            GameStart = db.GameStart;
            NextRoll = db.NextRoll;
            Spawned = db.Spawned;
        }

        public override object Clone() => new PirateStateDB(this);
    }
}
