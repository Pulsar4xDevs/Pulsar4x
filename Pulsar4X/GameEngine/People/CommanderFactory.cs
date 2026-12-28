using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Names;
using Pulsar4X.Technology;
using Pulsar4X.Api;

namespace Pulsar4X.People
{
    public static class CommanderFactory
    {
        public static Entity Create(EntityManager? manager, int factionID, CommanderDB commanderDB)
        {
            if(manager == null) throw new ArgumentNullException("manager cannot be null");

            // A commander made without dates (the starting scientist and admin, tests) joins today. Left at
            // DateTime.MinValue the Commanders window showed ~2049 "years of service".
            if (commanderDB.CommissionedOn == default)
                commanderDB.CommissionedOn = manager.StarSysDateTime;
            if (commanderDB.RankedOn == default)
                commanderDB.RankedOn = commanderDB.CommissionedOn;

            // One face for life: a hired candidate arrives with the seed they had as a candidate; anyone else draws one now.
            if (commanderDB.PortraitSeed == 0)
                commanderDB.PortraitSeed = manager.Game.NextPortraitSeed();
            commanderDB.Doctrine ??= OfficerDoctrine.FromSeed(commanderDB.PortraitSeed);

            var blobs = new List<BaseDataBlob>();
            var nameDB = new NameDB(commanderDB.ToString(), factionID, commanderDB.ToString());
            blobs.Add(nameDB);
            blobs.Add(commanderDB);
            blobs.Add(new BonusesDB());
            var entity = Entity.Create();
            entity.FactionOwnerID = factionID;
            manager.AddEntity(entity, blobs);

            var faction = manager.Game.Factions[factionID];
            if(faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB))
            {
                factionInfoDB.Commanders.Add(entity);
            }

            return entity;
        }

        public static CommanderDB CreateAcademyGraduate(Game game, Random? rng = null)
        {
            var commander = new CommanderDB()
            {
                Name = NameFactory.GetCommanderName(game, rng ?? game.RNG),
                Rank = 1,
                Type = CommanderTypes.Navy
            };

            return commander;
        }

        public static CommanderDB CreateShipCaptain(Game game)
        {
            var commander = new CommanderDB()
            {
                Name = NameFactory.GetCommanderName(game),
                Rank = 6,
                Type = CommanderTypes.Navy
            };

            return commander;
        }

        public static CommanderDB CreateScientist(Game game)
        {
            var scientist = new CommanderDB()
            {
                Name = NameFactory.GetCommanderName(game),
                Rank = 1,
                Type = CommanderTypes.Scientist
            };

            return scientist;
        }

        public static CommanderDB CreateAdmin(Game game)
        {
            var db = new CommanderDB()
            {
                Name = NameFactory.GetCommanderName(game),
                Rank = 1,
                Type = CommanderTypes.Civilian
            };
            return db;
        }

        public const int ScientistMinAge = 25;
        public const int ScientistMaxAge = 60;
        public const int ScientistMinLabs = 15;
        public const int ScientistMaxLabs = 30;
        public const float ScientistCategoryBonus = 1.1f;

        /// <summary>
        /// A lab scientist with a random name, age, favoured category and lab limit, all from the game's seeded random.
        /// Added to the faction's AllScientists. The caller houses it on the colony.
        /// </summary>
        public static Scientist CreateScientist(Entity faction, Entity location)
        {
            var game = faction.Manager!.Game;
            string name = NameFactory.GetCommanderName(game);
            int age = game.RNG.Next(ScientistMinAge, ScientistMaxAge + 1);
            string category = RandomTechCategory(game);
            byte maxLabs = (byte)game.RNG.Next(ScientistMinLabs, ScientistMaxLabs + 1);
            return CreateScientist(faction, location, name, age, category, maxLabs);
        }

        public static Scientist CreateScientist(Entity faction, Entity location, string name, int age, string category, byte maxLabs, int portraitSeed = 0)
        {
            var bonuses = new Dictionary<string, float>();
            if (!string.IsNullOrEmpty(category))
                bonuses.Add(category, ScientistCategoryBonus);

            Scientist sci = new Scientist();
            sci.Name = name;
            sci.Age = age;
            sci.MaxLabs = maxLabs;
            sci.Bonuses = bonuses;
            sci.PortraitSeed = portraitSeed != 0 ? portraitSeed : faction.Manager!.Game.NextPortraitSeed();

            if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTech)) throw new KeyNotFoundException(nameof(FactionTechDB));
            factionTech.AllScientists.Add((sci, location));

            return sci;
        }

        public const string DesignsTechCategory = CoreIds.DesignsTechCategory;

        /// <summary>
        /// The categories a scientist can be rolled into, sorted by id, with their roll weights (research categories
        /// plan, proposal 7). A category is in when at least one static tech in the game's data
        /// (<c>StartingGameData.Techs</c>; runtime design techs do not count) names it; its weight is the square root
        /// of that tech count. <see cref="DesignsTechCategory"/> is always in (design research is made at run time),
        /// with the mean weight of the other categories in the list. A defined category with no tech (the weapon
        /// categories until the damage rework) is not in. The research window and lab specialty list use the same ids.
        /// </summary>
        public static List<(string Id, double Weight)> TechCategoryRollWeights(Game game)
        {
            var counts = new Dictionary<string, int>();
            foreach (var tech in game.StartingGameData.Techs.Values)
            {
                if (string.IsNullOrEmpty(tech.Category) || !game.TechCategories.ContainsKey(tech.Category))
                    continue;
                counts.TryGetValue(tech.Category, out int count);
                counts[tech.Category] = count + 1;
            }

            var weights = new List<(string Id, double Weight)>();
            foreach (var (id, count) in counts)
            {
                if (id != DesignsTechCategory)
                    weights.Add((id, Math.Sqrt(count)));
            }
            if (game.TechCategories.ContainsKey(DesignsTechCategory))
                weights.Add((DesignsTechCategory, weights.Count > 0 ? weights.Average(w => w.Weight) : 1));
            weights.Sort((a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
            return weights;
        }

        /// <summary>
        /// One tech category id, drawn from <see cref="TechCategoryRollWeights"/> in id order with one
        /// <c>NextDouble</c>, so the same seed gives the same pick. With no rollable category it falls back to a
        /// uniform pick over every defined id.
        /// </summary>
        public static string RandomTechCategory(Game game, Random? rng = null)
        {
            rng ??= game.RNG;
            var weights = TechCategoryRollWeights(game);
            if (weights.Count == 0)
            {
                var ids = new List<string>(game.TechCategories.Keys);
                if (ids.Count == 0)
                    return "";
                ids.Sort(StringComparer.Ordinal);
                return ids[rng.Next(0, ids.Count)];
            }

            double roll = rng.NextDouble() * weights.Sum(w => w.Weight);
            foreach (var (id, weight) in weights)
            {
                if (roll < weight)
                    return id;
                roll -= weight;
            }
            return weights[^1].Id;
        }

        public static void DestroyCommander(Entity commanderToDestroy)
        {
            var game = commanderToDestroy.Manager.Game;
            var faction = game.Factions[commanderToDestroy.FactionOwnerID];

            if(faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB))
            {
                factionInfoDB.Commanders.Remove(commanderToDestroy);
            }

            game.Events.Publish(
                Event.Create(
                    EventType.CrewLosses,
                    commanderToDestroy.Manager.StarSysDateTime,
                    $"{commanderToDestroy.GetOwnersName()} has been killed",
                    commanderToDestroy.FactionOwnerID,
                    commanderToDestroy.Manager.ManagerID,
                    commanderToDestroy.Id
                ));

            // A dead commander leaves any industry, market or officer seat they held.
            GameEngine.People.IndustrySeat.ClearOnRemoval(commanderToDestroy);
            GameEngine.People.MarketSeat.ClearOnRemoval(commanderToDestroy);
            GameEngine.People.OfficerSeatsDB.ClearSeatsOf(game, commanderToDestroy.Id);

            commanderToDestroy.Destroy();
        }
    }
}
