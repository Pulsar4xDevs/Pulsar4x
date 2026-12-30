using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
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
    /// uses the game's seeded random. A candidate its own faction has left unhired for <see cref="ForeignEligibleMonths"/>
    /// can be hired by another faction for a fee paid to the candidate's home faction (recruitment phase 2).
    /// </summary>
    public static class Recruitment
    {
        /// <summary>Below this many free (unemployed) civilians a colony has no candidates.</summary>
        public const long MinimumFreeCivilians = 500;
        public const int MaxPoolSize = 5;

        /// <summary>Pool size is 1 below this total population, then +1 per order of magnitude, capped at MaxPoolSize.</summary>
        public const long PoolSizeSecondStep = 10_000;

        /// <summary>Each refresh removes 0 to MaxRemoved unpicked candidates and adds 1 to MaxAdded new ones.</summary>
        public const int MaxRemoved = 2;
        public const int MaxAdded = 2;

        /// <summary>Turnover (the random removals and the trim to pool size) spares a candidate this many months in the pool.</summary>
        public const int TurnoverSparedMonths = 12;

        /// <summary>A candidate left unhired this many months by its own faction can be hired by another faction.</summary>
        public const int ForeignEligibleMonths = 6;

        /// <summary>The fee for a foreign hire when the home faction is Friendly or Allied toward the hirer, cr.</summary>
        public const decimal FriendlyFee = 250_000m;

        /// <summary>The fee for a foreign hire when the home faction is Neutral toward the hirer, cr.</summary>
        public const decimal NeutralFee = 375_000m;

        // Foreign hires read and write another faction's pool and two ledgers. They are taken one at a time, and each
        // takes the pool's lock as well, so a hire from the API thread and a monthly refresh never touch a pool at once.
        static readonly object ForeignHireLock = new();

        /// <summary>
        /// 0 below <see cref="MinimumFreeCivilians"/> free civilians. Otherwise sized by total population: 1 below
        /// <see cref="PoolSizeSecondStep"/>, then +1 per order of magnitude, capped at MaxPoolSize.
        /// </summary>
        public static int PoolSize(long freeCivilians, long population)
        {
            if (freeCivilians < MinimumFreeCivilians)
                return 0;
            int size = 1;
            long step = PoolSizeSecondStep;
            while (population >= step && size < MaxPoolSize)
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
        /// add a few new ones, so the pool turns over gradually. Turnover spares candidates younger than
        /// <see cref="TurnoverSparedMonths"/>, so a pool may stay over size until they age. Below the free-civilian
        /// minimum the pool is empty. A faction that hires for itself then fills empty posts from the pool, and marks
        /// the colony for <see cref="HireAbroad"/> when a post is still empty and the pool has nobody left.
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

            lock (pool)
            {
                bool first = pool.LastRefresh == default;
                pool.LastRefresh = now;
                pool.LastRemoved = 0;
                pool.LastAdded = 0;

                int size = PoolSize(Workforce.Civilians(colony), PopulationOf(colony));
                if (size == 0)
                {
                    pool.LastRemoved = pool.Candidates.Count;
                    pool.Candidates.Clear();
                }
                else
                {
                    if (!first)
                    {
                        // Leave at least one standing so a refresh never replaces the whole pool.
                        int remove = Math.Min(rng.Next(0, MaxRemoved + 1), Math.Max(0, pool.Candidates.Count - 1));
                        for (int i = 0; i < remove; i++)
                        {
                            var old = Leavers(pool, now);
                            if (old.Count == 0)
                                break;
                            pool.Candidates.Remove(old[rng.Next(0, old.Count)]);
                            pool.LastRemoved++;
                        }
                    }

                    while (pool.Candidates.Count > size)
                    {
                        var old = Leavers(pool, now);
                        if (old.Count == 0)
                            break;
                        pool.Candidates.Remove(old[rng.Next(0, old.Count)]);
                        pool.LastRemoved++;
                    }

                    int add = first ? size : rng.Next(1, MaxAdded + 1);
                    add = Math.Min(add, size - pool.Candidates.Count);
                    for (int i = 0; i < add; i++)
                        pool.Candidates.Add(Roll(colony, now, rng));
                    pool.LastAdded = Math.Max(0, add);

                    AutoHire(colony);
                }

                pool.ForeignHireDue = pool.Candidates.Count == 0 && HiresForItself(colony) && HasEmptyPost(colony);
            }
        }

        /// <summary>The candidates turnover may remove: in the pool at least <see cref="TurnoverSparedMonths"/>, in pool order.</summary>
        static List<Candidate> Leavers(CandidatePoolDB pool, DateTime now)
            => pool.Candidates.Where(c => c.JoinedOn.AddMonths(TurnoverSparedMonths) <= now).ToList();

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
                lock (pool)
                {
                    foreach (var candidate in pool.Candidates)
                        list.Add((candidate, colony));
                }
            }
            return list;
        }

        /// <summary>
        /// Whether <paramref name="hirer"/> knows the other faction: it is in <see cref="FactionInfoDB.KnownFactions"/>,
        /// the hirer has set a stance or a grant toward it, or the hirer holds a sensor contact on something it owns.
        /// Only the hirer's own records count. What the other faction thinks of the hirer does not make it known.
        /// </summary>
        public static bool Knows(Entity hirer, int otherFactionId)
        {
            if (!hirer.TryGetDataBlob<FactionInfoDB>(out var info))
                return false;
            foreach (var known in info.KnownFactions)
            {
                if (known.Id == otherFactionId)
                    return true;
            }
            if (info.Stances != null && info.Stances.ContainsKey(otherFactionId))
                return true;
            if (info.Grants != null && info.Grants.ContainsKey(otherFactionId))
                return true;
            foreach (var contact in info.SensorContacts.Values)
            {
                var target = contact?.ActualEntity;
                if (target != null && target.IsValid && target.FactionOwnerID == otherFactionId)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// The fee for hiring one of <paramref name="home"/>'s candidates. It follows only the home faction's stance
        /// toward the hirer: Friendly or Allied <see cref="FriendlyFee"/>, Neutral <see cref="NeutralFee"/>. Null when the
        /// home faction is Hostile toward the hirer or has no stance toward it (a missing entry is Hostile).
        /// </summary>
        public static decimal? ForeignFee(Entity home, int hirerId)
        {
            if (!home.TryGetDataBlob<FactionInfoDB>(out var info) || info.Stances == null
                || !info.Stances.TryGetValue(hirerId, out var stance))
                return null;
            return stance switch
            {
                Pulsar4X.Api.FactionStance.Friendly or Pulsar4X.Api.FactionStance.Allied => FriendlyFee,
                Pulsar4X.Api.FactionStance.Neutral => NeutralFee,
                _ => null,
            };
        }

        /// <summary>True when the home faction has left this candidate unhired long enough for another faction to hire them.</summary>
        public static bool EligibleAbroad(Candidate candidate, DateTime now)
            => candidate.JoinedOn.AddMonths(ForeignEligibleMonths) <= now;

        /// <summary>
        /// Candidates of other factions that <paramref name="hirer"/> knows, whose home faction lets the hirer hire them,
        /// and who have waited <see cref="ForeignEligibleMonths"/>: with their colony, home faction and fee. Ordered by
        /// fee, then candidate id. A candidate the hirer cannot pay for is still listed (see <see cref="ForeignRefusal"/>).
        /// </summary>
        public static List<(Candidate candidate, Entity colony, Entity home, decimal fee)> ForeignCandidates(Entity hirer)
        {
            var list = new List<(Candidate candidate, Entity colony, Entity home, decimal fee)>();
            var game = hirer.Manager?.Game;
            if (game == null)
                return list;
            foreach (var homeId in game.Factions.Keys.OrderBy(id => id).ToList())
            {
                if (homeId == hirer.Id || homeId == Game.NeutralFactionId || !game.Factions.TryGetValue(homeId, out var home)
                    || !home.IsValid || !Knows(hirer, homeId) || ForeignFee(home, hirer.Id) is not decimal fee
                    || !home.TryGetDataBlob<FactionInfoDB>(out var homeInfo))
                    continue;
                foreach (var colony in homeInfo.Colonies.OrderBy(c => c.Id).ToList())
                {
                    if (!colony.IsValid || colony.FactionOwnerID != homeId || !colony.TryGetDataBlob<CandidatePoolDB>(out var pool))
                        continue;
                    var now = colony.StarSysDateTime;
                    lock (pool)
                    {
                        foreach (var candidate in pool.Candidates)
                        {
                            if (EligibleAbroad(candidate, now))
                                list.Add((candidate, colony, home, fee));
                        }
                    }
                }
            }
            return list.OrderBy(c => c.fee).ThenBy(c => c.candidate.Id).ToList();
        }

        /// <summary>
        /// Why <paramref name="hirer"/> cannot pay a foreign fee or take a person from the home colony now, or null.
        /// The stance, knowledge and waiting rules are checked by <see cref="ForeignCandidates"/> and <see cref="Hire"/>.
        /// </summary>
        public static string? ForeignRefusal(Entity hirer, Entity colony, decimal fee)
        {
            var game = hirer.Manager?.Game;
            if (game == null || !hirer.TryGetDataBlob<FactionInfoDB>(out var info))
                return "Unknown faction.";
            if (Workforce.Civilians(colony) < 1)
                return "The colony has no civilians free (everyone is at work).";
            if (FactionSpending.IsBlocked(game, hirer.Id))
                return "Spending is blocked while the balance is negative.";
            decimal spare = FactionSpending.FundsAfterOwed(info);
            if (spare < fee)
                return "The fee is " + fee.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " cr. We can spare "
                    + Math.Max(0, spare).ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " cr.";
            return null;
        }

        /// <summary>
        /// Where a lab technician hired from abroad lives: one of the hirer's own colonies with an empty lab, else its
        /// largest colony by population (ties by colony id). Null when the hirer has no colony.
        /// </summary>
        public static Entity? LabHome(Entity hirer)
        {
            if (!hirer.TryGetDataBlob<FactionInfoDB>(out var info))
                return null;
            return info.Colonies
                .Where(c => c.IsValid && c.FactionOwnerID == hirer.Id && c.HasDataBlob<ColonyInfoDB>() && c.HasDataBlob<TeamsHousedDB>())
                .OrderByDescending(c => EmptyLabOn(c))
                .ThenByDescending(c => PopulationOf(c))
                .ThenBy(c => c.Id)
                .FirstOrDefault();
        }

        /// <summary>
        /// Hires one candidate from this colony's pool. Null on success, otherwise why not.
        /// An administrator joins the faction unassigned. A lab technician is housed on the colony.
        /// From another faction's colony (recruitment phase 2): the hirer must know that faction, the home faction must
        /// be at least Neutral toward the hirer, the candidate must have waited <see cref="ForeignEligibleMonths"/>, and the
        /// hirer pays <see cref="ForeignFee"/> to the home faction with the hire. A lab technician from abroad is housed at
        /// <see cref="LabHome"/>. The person still comes out of the home colony's population.
        /// </summary>
        public static string? Hire(Entity faction, Entity colony, int candidateId, HireRole role, out Entity? admin, out Scientist? scientist)
        {
            admin = null;
            scientist = null;
            if (!colony.TryGetDataBlob<CandidatePoolDB>(out var pool))
                return "This colony has no candidates.";

            if (colony.FactionOwnerID == faction.Id)
            {
                lock (pool)
                    return HireFrom(faction, colony, pool, candidateId, role, colony, out admin, out scientist);
            }

            var game = colony.Manager!.Game;
            if (!game.Factions.TryGetValue(colony.FactionOwnerID, out var home) || !home.TryGetDataBlob<FactionInfoDB>(out var homeInfo)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var hirerInfo))
                return "This colony belongs to another faction.";
            string homeName = home.GetName(faction.Id);
            if (!Knows(faction, home.Id))
                return "We do not know " + homeName + ".";
            if (ForeignFee(home, faction.Id) is not decimal fee)
                return homeName + " will not let us hire its people.";

            Entity? housing = colony;
            if (role == HireRole.LabTechnician)
            {
                housing = LabHome(faction);
                if (housing == null)
                    return "We have no colony to house a lab technician.";
            }

            lock (ForeignHireLock)
            lock (pool)
            {
                var candidate = pool.Candidates.Find(c => c.Id == candidateId);
                if (candidate == null)
                    return "That candidate is no longer available.";
                if (!EligibleAbroad(candidate, colony.StarSysDateTime))
                    return candidate.Name + " can be hired by another faction from "
                        + candidate.JoinedOn.AddMonths(ForeignEligibleMonths).ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture) + ".";
                if (ForeignRefusal(faction, colony, fee) is { } refusal)
                    return refusal;

                var reason = HireFrom(faction, colony, pool, candidateId, role, housing, out admin, out scientist);
                if (reason != null)
                    return reason;
                var now = colony.StarSysDateTime;
                hirerInfo.Money.AddExpense(now, TransactionCategory.Recruitment, "Hired " + candidate.Name + " from " + homeName, fee);
                homeInfo.Money.AddIncome(now, TransactionCategory.Recruitment, candidate.Name + " hired by " + faction.GetName(home.Id), fee);
                return null;
            }
        }

        /// <summary>The hire itself, with the pool locked. <paramref name="housing"/> is where a lab technician lives.</summary>
        static string? HireFrom(Entity faction, Entity colony, CandidatePoolDB pool, int candidateId, HireRole role, Entity housing, out Entity? admin, out Scientist? scientist)
        {
            admin = null;
            scientist = null;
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
                scientist = CommanderFactory.CreateScientist(faction, housing, candidate.Name, candidate.Age, candidate.LabCategory, candidate.MaxLabs, Portraits.SeedOf(candidate));
                if (!housing.TryGetDataBlob<TeamsHousedDB>(out var teamsHousedDB)) throw new KeyNotFoundException(nameof(TeamsHousedDB));
                teamsHousedDB.AddTeam(scientist);
                SeatLabTechnician(faction, housing, candidate, speciesId);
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
            FillPosts(faction, colony, () => pool.Candidates.Count > 0 ? (colony, pool.Candidates[0].Id) : null);
        }

        /// <summary>
        /// Fills the colony's empty posts in <see cref="AutoHire"/>'s order, each with the candidate <paramref name="next"/>
        /// gives (the colony holding them and their id), and stops at an admin chair it cannot fill.
        /// </summary>
        static void FillPosts(Entity faction, Entity colony, Func<(Entity source, int id)?> next)
        {
            if (colony.TryGetDataBlob<AdminSpaceDB>(out var adminSpace))
            {
                foreach (var seat in adminSpace.CommanderSeats)
                {
                    if (seat.CommanderID >= 0)
                        continue;
                    if (next() is not { } pick)
                        return;
                    if (Hire(faction, pick.source, pick.id, HireRole.Administrator, out var admin, out _) != null || admin == null)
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
                && next() is { } headPick
                && Hire(faction, headPick.source, headPick.id, HireRole.Administrator, out var head, out _) == null
                && head != null)
                IndustrySeat.Seat(colony, head, colony.StarSysDateTime);

            if (!HasLab(colony))
                return;
            // A start-colony "Scientist" team (ColonyFactory) is not a lab chair. Hire a commander
            // technician only when a lab on this colony has no assigned CommanderDB scientist, the
            // same empty-chair check a player uses.
            if (EmptyLabOn(colony) && next() is { } labPick)
                Hire(faction, labPick.source, labPick.id, HireRole.LabTechnician, out _, out _);
        }

        static bool HiresForItself(Entity colony)
            => colony.Manager!.Game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
                && faction.TryGetDataBlob<FactionInfoDB>(out var info) && info.AutoHires;

        /// <summary>An empty admin chair, an empty working industry seat, or a lab with nobody in its chair: what <see cref="AutoHire"/> fills.</summary>
        static bool HasEmptyPost(Entity colony)
        {
            if (colony.TryGetDataBlob<AdminSpaceDB>(out var adminSpace) && adminSpace.CommanderSeats.Any(seat => seat.CommanderID < 0))
                return true;
            if (colony.HasDataBlob<ColonyInfoDB>() && !IndustrySeat.HasHead(colony) && OfficerSeatsDB.ActiveSeat(colony, OfficerSeatRole.Industry) != null)
                return true;
            return HasLab(colony) && EmptyLabOn(colony);
        }

        /// <summary>
        /// NPC hiring from abroad. Runs once a step on the simulation thread after every system has run (no system
        /// thread touches a pool or a ledger meanwhile), in faction id then colony id order, and draws no random number.
        /// Each colony the monthly refresh marked (<see cref="CandidatePoolDB.ForeignHireDue"/>: its faction hires for
        /// itself, a post is empty and its own pool has nobody) fills its empty posts, each with the cheapest foreign
        /// candidate the faction can pay for (ties by candidate id). The mark is cleared whether or not a post was filled.
        /// </summary>
        public static void HireAbroad(Game game)
        {
            foreach (var id in game.Factions.Keys.OrderBy(k => k).ToList())
            {
                if (!game.Factions.TryGetValue(id, out var faction) || !faction.IsValid
                    || !faction.TryGetDataBlob<FactionInfoDB>(out var info) || !info.AutoHires)
                    continue;
                foreach (var colony in info.Colonies.OrderBy(c => c.Id).ToList())
                {
                    if (!colony.IsValid || colony.FactionOwnerID != id || !colony.TryGetDataBlob<CandidatePoolDB>(out var pool)
                        || !pool.ForeignHireDue)
                        continue;
                    pool.ForeignHireDue = false;
                    FillPosts(faction, colony, () => CheapestForeign(faction));
                }
            }
        }

        /// <summary>The first of <see cref="ForeignCandidates"/> the faction can pay for and take now, or null.</summary>
        static (Entity source, int id)? CheapestForeign(Entity faction)
        {
            foreach (var (candidate, colony, _, fee) in ForeignCandidates(faction))
            {
                if (ForeignRefusal(faction, colony, fee) == null)
                    return (colony, candidate.Id);
            }
            return null;
        }
    }
}
