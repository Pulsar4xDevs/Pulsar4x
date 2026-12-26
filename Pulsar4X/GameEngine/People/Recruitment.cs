using System;
using System.Collections.Generic;
using GameEngine.People;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Names;
using Pulsar4X.Technology;

namespace Pulsar4X.People
{
    public enum HireRole
    {
        Administrator,
        LabTechnician,
    }

    /// <summary>
    /// Turns free (unemployed) civilians into a shortlist of candidates. Each colony keeps a small pool that
    /// rolls over on the monthly population pass. A hire takes one person out of the population. Every roll
    /// uses the game's seeded random.
    /// </summary>
    public static class Recruitment
    {
        /// <summary>Below this many free (unemployed) civilians a colony has no candidates.</summary>
        public const long MinimumFreeCivilians = 500;
        public const int MaxPoolSize = 5;

        /// <summary>Pool size stays 1 from the minimum up to (but not including) this many free civilians, then +1 per order of magnitude, capped at MaxPoolSize.</summary>
        public const long PoolSizeSecondStep = 1_000_000;

        /// <summary>Each refresh removes 0 to MaxRemoved unpicked candidates and adds 1 to MaxAdded new ones.</summary>
        public const int MaxRemoved = 2;
        public const int MaxAdded = 2;

        /// <summary>1 from the free-civilian minimum until <see cref="PoolSizeSecondStep"/>, then +1 per order of magnitude, capped at MaxPoolSize. 0 below the minimum.</summary>
        public static int PoolSize(long freeCivilians)
        {
            if (freeCivilians < MinimumFreeCivilians)
                return 0;
            int size = 1;
            long step = PoolSizeSecondStep;
            while (freeCivilians >= step && size < MaxPoolSize)
            {
                size++;
                step *= 10;
            }
            return size;
        }

        public static long PopulationOf(Entity colony)
            => colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? NavalAcademyCourse.PopulationOf(info) : 0;

        /// <summary>Null when the colony has candidates or none have been rolled yet. Otherwise the sentence the UI shows.</summary>
        public static string? EmptyReason(Entity colony)
        {
            if (Workforce.Civilians(colony) < MinimumFreeCivilians)
                return "Fewer than " + MinimumFreeCivilians.ToString("N0") + " free civilians.";
            if (colony.TryGetDataBlob<CandidatePoolDB>(out var pool) && pool.Candidates.Count > 0)
                return null;
            if (pool == null || pool.LastRefresh == default)
                return "First candidates arrive with the next population update.";
            return "Next candidates on " + NextRefresh(colony, pool).ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture) + ".";
        }

        /// <summary>
        /// When the population pass that rolls candidates next runs: the system's scheduled run (read only), which
        /// follows a slowed background system, else the last roll plus the pass interval. Never before today.
        /// </summary>
        public static DateTime NextRefresh(Entity colony, CandidatePoolDB pool)
        {
            var now = colony.StarSysDateTime;
            DateTime next = pool.LastRefresh.AddDays(Pulsar4X.Colonies.PopulationProcessor.TickDays);
            if (colony.Manager?.ManagerSubpulses.HotLoopProcessorsNextRun.TryGetValue(typeof(ColonyInfoDB), out var scheduled) == true
                && scheduled is DateTime at && at > now)
                next = at;
            return next > now ? next : now;
        }

        /// <summary>
        /// The monthly roll. The first refresh fills the pool. Later ones remove a few unpicked candidates and
        /// add a few new ones, so the pool turns over gradually. Below the free-civilian minimum the pool is empty.
        /// </summary>
        public static void Refresh(Entity colony, DateTime now)
        {
            // The colony's system stream, not game.RNG: this runs from a system's processors, which can run on several
            // threads at once, and a shared stream would be drawn in a different order every run.
            var rng = colony.Manager!.RNG;
            if (!colony.TryGetDataBlob<CandidatePoolDB>(out var pool))
            {
                pool = new CandidatePoolDB();
                colony.SetDataBlob(pool);
            }

            bool first = pool.LastRefresh == default;
            pool.LastRefresh = now;
            pool.LastRemoved = 0;
            pool.LastAdded = 0;

            int size = PoolSize(Workforce.Civilians(colony));
            if (size == 0)
            {
                pool.LastRemoved = pool.Candidates.Count;
                pool.Candidates.Clear();
                return;
            }

            if (!first)
            {
                // Leave at least one standing so a refresh never replaces the whole pool.
                int remove = Math.Min(rng.Next(0, MaxRemoved + 1), Math.Max(0, pool.Candidates.Count - 1));
                for (int i = 0; i < remove; i++)
                    pool.Candidates.RemoveAt(rng.Next(0, pool.Candidates.Count));
                pool.LastRemoved = remove;
            }

            while (pool.Candidates.Count > size)
            {
                pool.Candidates.RemoveAt(rng.Next(0, pool.Candidates.Count));
                pool.LastRemoved++;
            }

            int add = first ? size : rng.Next(1, MaxAdded + 1);
            add = Math.Min(add, size - pool.Candidates.Count);
            for (int i = 0; i < add; i++)
                pool.Candidates.Add(Roll(colony, now, rng));
            pool.LastAdded = Math.Max(0, add);

            AutoHire(colony);
        }

        static Candidate Roll(Entity colony, DateTime now, Random rng)
        {
            var game = colony.Manager!.Game;
            return new Candidate
            {
                Id = Game.GetEntityID(),
                Name = NameFactory.GetCommanderName(game, rng),
                Age = rng.Next(CommanderFactory.ScientistMinAge, CommanderFactory.ScientistMaxAge + 1),
                SpeciesId = LargestSpecies(colony),
                LabCategory = CommanderFactory.RandomTechCategory(game, rng),
                MaxLabs = (byte)rng.Next(CommanderFactory.ScientistMinLabs, CommanderFactory.ScientistMaxLabs + 1),
                JoinedOn = now,
                PortraitSeed = colony.Manager.NextPortraitSeed(), // its own counter: no extra draw from the RNG
            };
        }

        static int LargestSpecies(Entity colony)
        {
            int best = -1;
            long most = 0;
            if (colony.TryGetDataBlob<ColonyInfoDB>(out var info))
            {
                foreach (var (id, count) in info.Population)
                {
                    if (count > most)
                    {
                        best = id;
                        most = count;
                    }
                }
            }
            return best;
        }

        /// <summary>Every candidate in the faction's colony pools, with the colony they stand on.</summary>
        public static List<(Candidate candidate, Entity colony)> FactionCandidates(Entity faction)
        {
            var list = new List<(Candidate, Entity)>();
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return list;
            foreach (var colony in info.Colonies)
            {
                if (!colony.IsValid || colony.FactionOwnerID != faction.Id)
                    continue;
                if (!colony.TryGetDataBlob<CandidatePoolDB>(out var pool))
                    continue;
                foreach (var candidate in pool.Candidates)
                    list.Add((candidate, colony));
            }
            return list;
        }

        /// <summary>
        /// Hires one candidate from this colony's pool. Null on success, otherwise why not.
        /// An administrator joins the faction unassigned. A lab technician is housed on the colony.
        /// </summary>
        public static string? Hire(Entity faction, Entity colony, int candidateId, HireRole role, out Entity? admin, out Scientist? scientist)
        {
            admin = null;
            scientist = null;
            if (colony.FactionOwnerID != faction.Id)
                return "This colony belongs to another faction.";
            if (!colony.TryGetDataBlob<CandidatePoolDB>(out var pool))
                return "This colony has no candidates.";
            var candidate = pool.Candidates.Find(c => c.Id == candidateId);
            if (candidate == null)
                return "That candidate is no longer available.";

            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            int speciesId = candidate.SpeciesId;
            if (!info.Population.TryGetValue(speciesId, out var count) || count < 1)
            {
                speciesId = LargestSpecies(colony);
                if (speciesId < 0)
                    return "The colony has nobody to hire.";
            }

            // Multi-faction phase 5: a hire comes from civilians, not from staff at work.
            if (Pulsar4X.Colonies.Workforce.Civilians(colony) < 1)
                return "The colony has no civilians free (everyone is at work).";
            info.Population[speciesId] -= 1;
            pool.Candidates.Remove(candidate);

            var game = colony.Manager!.Game;
            if (role == HireRole.Administrator)
            {
                var db = new CommanderDB
                {
                    Name = candidate.Name,
                    Rank = 1,
                    Type = DataStructures.CommanderTypes.Civilian,
                    CommissionedOn = colony.StarSysDateTime,
                    RankedOn = colony.StarSysDateTime,
                    PortraitSeed = Portraits.SeedOf(candidate), // the face the candidate had
                    SpeciesId = speciesId,
                };
                admin = CommanderFactory.Create(colony.Manager, faction.Id, db);
            }
            else
            {
                scientist = CommanderFactory.CreateScientist(faction, colony, candidate.Name, candidate.Age, candidate.LabCategory, candidate.MaxLabs, Portraits.SeedOf(candidate));
                if (!colony.TryGetDataBlob<TeamsHousedDB>(out var teamsHousedDB)) throw new KeyNotFoundException(nameof(TeamsHousedDB));
                teamsHousedDB.AddTeam(scientist);
                SeatLabTechnician(faction, colony, candidate, speciesId);
            }
            return null;
        }

        /// <summary>
        /// The lab chair takes a scientist commander (<see cref="CommanderDB"/> of type Scientist), not the housed
        /// team above, so a hired technician also joins as one: listed with the faction's scientists, with a 10%
        /// bonus in the candidate's favoured category, and seated in an empty lab on the colony when there is one.
        /// Before this the hire was housed only and no lab could take them.
        /// </summary>
        static Entity SeatLabTechnician(Entity faction, Entity colony, Candidate candidate, int speciesId)
        {
            var db = new CommanderDB
            {
                Name = candidate.Name,
                Rank = 1,
                Type = DataStructures.CommanderTypes.Scientist,
                CommissionedOn = colony.StarSysDateTime,
                RankedOn = colony.StarSysDateTime,
                PortraitSeed = Portraits.SeedOf(candidate),
                SpeciesId = speciesId,
            };
            var person = CommanderFactory.Create(colony.Manager, faction.Id, db);
            if (!string.IsNullOrEmpty(candidate.LabCategory) && person.TryGetDataBlob<BonusesDB>(out var bonuses))
                bonuses.Bonuses.Add(new Bonus("Research Points", CommanderFactory.ScientistCategoryBonus - 1, BonusType.Perentage,
                    BonusCategory.ResearchPoints, candidate.LabCategory));

            foreach (var lab in colony.Manager!.GetAllEntitiesWithDataBlob<ResearcherDB>())
            {
                if (!lab.TryGetDataBlob<ResearcherDB>(out var researcher)) throw new KeyNotFoundException(nameof(ResearcherDB));
                if (lab.FactionOwnerID != faction.Id || researcher.LocationId != colony.Id || researcher.ScientistId >= 0)
                    continue;
                colony.Manager.Game.OrderHandler.HandleOrder(AssignScientistOrder.Create(lab, person.Id));
                break;
            }
            return person;
        }

        static bool HasLab(Entity colony)
        {
            foreach (var lab in colony.Manager!.GetAllDataBlobsOfType<ResearcherDB>())
            {
                if (lab.LocationId == colony.Id)
                    return true;
            }
            return false;
        }

        /// <summary>True when a lab on this colony has no commander scientist in its chair.</summary>
        static bool EmptyLabOn(Entity colony)
        {
            foreach (var lab in colony.Manager!.GetAllEntitiesWithDataBlob<ResearcherDB>())
            {
                if (lab.FactionOwnerID != colony.FactionOwnerID)
                    continue;
                if (!lab.TryGetDataBlob<ResearcherDB>(out var researcher)) throw new KeyNotFoundException(nameof(ResearcherDB));
                if (researcher.LocationId == colony.Id && researcher.ScientistId < 0)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// A faction that hires for itself fills empty admin seats first, then an empty industry seat, then a lab
        /// technician if the colony has a lab and nobody to run it. A player faction never auto-hires, so a player's
        /// industry seat stays as the player left it.
        /// </summary>
        public static void AutoHire(Entity colony)
        {
            var game = colony.Manager!.Game;
            if (!game.Factions.TryGetValue(colony.FactionOwnerID, out var faction))
                return;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || !info.AutoHires)
                return;
            if (!colony.TryGetDataBlob<CandidatePoolDB>(out var pool))
                return;

            if (colony.TryGetDataBlob<AdminSpaceDB>(out var adminSpace))
            {
                foreach (var seat in adminSpace.CommanderSeats)
                {
                    if (seat.CommanderID >= 0)
                        continue;
                    if (pool.Candidates.Count == 0)
                        return;
                    if (Hire(faction, colony, pool.Candidates[0].Id, HireRole.Administrator, out var admin, out _) != null || admin == null)
                        return;
                    if (!admin.TryGetDataBlob<CommanderDB>(out var db)) throw new KeyNotFoundException(nameof(CommanderDB));
                    seat.CommanderID = admin.Id;
                    seat.Commander = db;
                    db.AssignedTo = colony.Id;
                }
            }

            // An empty industry seat is filled next, with a separate hire: never the city-hall holder. A colony with no
            // working seat for a head hires none.
            if (colony.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out _) && !IndustrySeat.HasHead(colony)
                && OfficerSeatsDB.ActiveSeat(colony, OfficerSeatRole.Industry) != null
                && pool.Candidates.Count > 0
                && Hire(faction, colony, pool.Candidates[0].Id, HireRole.Administrator, out var head, out _) == null
                && head != null)
                IndustrySeat.Seat(colony, head, colony.StarSysDateTime);

            if (pool.Candidates.Count == 0 || !HasLab(colony))
                return;
            // A start-colony "Scientist" team (ColonyFactory) is not a lab chair. Hire a commander
            // technician only when a lab on this colony has no assigned CommanderDB scientist, the
            // same empty-chair check a player uses.
            if (EmptyLabOn(colony))
                Hire(faction, colony, pool.Candidates[0].Id, HireRole.LabTechnician, out _, out _);
        }
    }
}
