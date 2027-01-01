using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Engine.Api;
using Pulsar4X.Events;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Fleets;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Energy;

namespace Pulsar4X.Factions
{
    /// <summary>
    /// Multi-faction phase 9: monthly check that charters a company when a system's buy price has
    /// sat at the full shortage premium (<see cref="HighPricePremium"/>) for <see cref="UnmetDays"/>,
    /// and folds a company back into its sponsor after six months broke with no stock. A seller in
    /// the system no longer blocks the charter: the trigger is a high price that lasts the period.
    /// </summary>
    public static class FactionSpawner
    {
        /// <summary>
        /// Days the high-price signal must last before a charter. Same window as cooldown and fold,
        /// so a brief spike cannot found a company, and Phase 9 tests that set UnmetSince to now-180
        /// stay aligned. The premium itself only starts once the bid is at this cap, after
        /// <see cref="BlocDemand.PremiumDays"/> days short, so first-shortage to charter is about 270 days.
        /// </summary>
        public const int UnmetDays = 180;
        /// <summary>
        /// Full shortage premium (the BlocDemand cap): bid = seed ask × BidFactor × 2, which is 1.5×
        /// the seed ask at the usual 0.75 bid factor. Chosen because it is already the "this market
        /// cannot cover demand" flag; a lower cut would charter on ordinary reorders.
        /// </summary>
        public const double HighPricePremium = 2;
        /// <summary>
        /// Ceiling on how many times a charter kit's production and support installations are
        /// multiplied to cover unmet daily quantity. 8× covers a large Earth iron gap (about 5× a
        /// single mine) without exploding a 32-faction game.
        /// </summary>
        public const int MaxKitScale = 8;
        /// <summary>
        /// Days of output a chartered company keeps back from sale. Blocs use a 30-day runway; a company is
        /// founded to supply a short market, so it lists what it makes (a 0-day runway) and keeps making
        /// toward <see cref="ManageWarehousePlan.OutputMakeDays"/>.
        /// </summary>
        public static readonly int CompanySellDays = 0;
        public const int CooldownDays = 180;
        public const int FoldDays = 180;
        public const int SeedPeople = 5000;
        /// <summary>Starting population for a charter of this kit scale (base seed times the scale factor).</summary>
        public static int PeopleForScale(int scale) => SeedPeople * Math.Clamp(scale, 1, MaxKitScale);
        public const decimal SeedFunds = 5_000_000m;
        /// <summary>Monthly municipal/life-support levy per resident on a chartered company (like Luna Concord's).</summary>
        public const decimal CompanyTaxPerPersonPerMonth = 40m;
        public const int FactionHeadroom = 4;
        public const int DefaultMaxSpawned = 6;
        public const string SettingsId = CoreIds.NpcCompanySettings;
        /// <summary>
        /// Fallback mine output per day when the kit's mine design has no rate for the cargo.
        /// Preferred path is <see cref="MineOutputPerDay"/>, which reads the design's
        /// <c>MineResourcesAtbDB</c> (a dedicated iron mine is about 22,500/day on the main mineral).
        /// </summary>
        const double NominalMinePerDay = 1000;
        const double NominalRefineryPoints = 500;
        const double NominalFactoryPoints = 100;
        const double FarmSitePointsPerDay = 2000; // a farm the sponsor holds no design for: farm-site default Size 5000 × 0.4

        public static void TickSystem(Game game, StarSystem system, DateTime now)
        {
            if (game == null || system == null)
                return;
            game.NpcCompanies ??= new NpcCompanyBook();
            FoldDue(game, system, now);
            ConsiderSpawn(game, system, now);
            NpcGeoPlan.TickSystem(game, system, now);
        }

        /// <summary>Test helper: run the monthly check on every system.</summary>
        public static void Tick(Game game, DateTime now)
        {
            if (game == null)
                return;
            foreach (var system in game.Systems.OrderBy(s => s.ID, StringComparer.Ordinal))
                TickSystem(game, system, now);
        }

        /// <summary>Test helper: charter a company for this good, still applying caps, funds and the kit.</summary>
        public static Entity? TrySpawn(Game game, StarSystem system, string cargoId, Entity sponsorColony, DateTime now)
            => Spawn(game, system, cargoId, sponsorColony, now, forced: true);

        static void ConsiderSpawn(Game game, StarSystem system, DateTime now)
        {
            // Keep tracking unmet goods while the system is in cooldown (or at a cap), so a shortage that starts
            // during the wait has served its UnmetDays by the time a charter is allowed again.
            bool canSpawn = CanSpawnIn(game, system, now, out _);

            var unmet = UnmetPremiumGoods(game, system, now);
            var book = game.NpcCompanies;
            string prefix = system.ID + ":";
            foreach (var key in book.UnmetSince.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            {
                var cargoId = key.Substring(prefix.Length);
                if (!unmet.ContainsKey(cargoId))
                    book.UnmetSince.Remove(key);
            }

            string? chosen = null;
            long bestBuy = -1;
            foreach (var (cargoId, state) in unmet.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                string key = prefix + cargoId;
                if (!book.UnmetSince.ContainsKey(key))
                    book.UnmetSince[key] = now;
                var since = book.UnmetSince[key];
                if ((now - since).TotalDays + 0.001 < UnmetDays)
                    continue;
                if (state.TotalBuy > bestBuy)
                {
                    bestBuy = state.TotalBuy;
                    chosen = cargoId;
                }
            }
            if (chosen == null || !canSpawn)
                return;
            var sponsor = unmet[chosen].Sponsor;
            if (sponsor == null)
                return;
            if (Spawn(game, system, chosen, sponsor, now, forced: false) != null)
                book.UnmetSince.Remove(prefix + chosen);
        }

        static bool CanSpawnIn(Game game, StarSystem system, DateTime now, out string? reason)
        {
            reason = null;
            int live = game.NpcCompanies.Spawned.Count(s => game.Factions.ContainsKey(s.FactionId));
            int cap = game.Settings?.MaxSpawnedFactions > 0 ? game.Settings.MaxSpawnedFactions : DefaultMaxSpawned;
            if (live >= cap)
            {
                reason = "game cap";
                return false;
            }
            if (game.Factions.Count >= Game.MaxFactions - FactionHeadroom)
            {
                reason = "faction mask headroom";
                return false;
            }
            // Mask indexes are never recycled, so the live faction count can be well below 32
            // after folds while the next allocation would still throw.
            if (game.NextFactionMaskIndex >= Game.MaxFactions - FactionHeadroom)
            {
                reason = "faction mask exhausted";
                return false;
            }
            if (game.NpcCompanies.LastSpawnBySystem.TryGetValue(system.ID, out var last)
                && (now - last).TotalDays + 0.001 < CooldownDays)
            {
                reason = "system cooldown";
                return false;
            }
            return true;
        }

        sealed class DemandState
        {
            public long TotalBuy;
            public Entity? Sponsor;
            public long SponsorBuy;
        }

        static Dictionary<string, DemandState> UnmetPremiumGoods(Game game, StarSystem system, DateTime now)
        {
            var buys = new Dictionary<string, DemandState>(StringComparer.Ordinal);
            var premium = new HashSet<string>(StringComparer.Ordinal);
            var playerDemand = new HashSet<string>(StringComparer.Ordinal);
            var npcDemand = new HashSet<string>(StringComparer.Ordinal);

            foreach (var colony in Colonies(system))
            {
                if (colony.TryGetDataBlob<LogiBaseDB>(out var book))
                {
                    foreach (var listing in book.Listings.Values)
                    {
                        if (string.IsNullOrEmpty(listing.CargoId))
                            continue;
                        if (listing.BuyQuantity > 0)
                        {
                            if (!buys.TryGetValue(listing.CargoId, out var state))
                                buys[listing.CargoId] = state = new DemandState();
                            state.TotalBuy += listing.BuyQuantity;
                            if (listing.BuyQuantity > state.SponsorBuy
                                || (listing.BuyQuantity == state.SponsorBuy && (state.Sponsor == null || colony.Id < state.Sponsor.Id)))
                            {
                                if (IsBloc(game, colony))
                                {
                                    state.SponsorBuy = listing.BuyQuantity;
                                    state.Sponsor = colony;
                                }
                            }
                        }
                    }
                }
                if (colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
                {
                    foreach (var row in policy.Rows.Values)
                    {
                        if (row.BidFactor > 0 && BlocDemand.Premium(row, now) >= HighPricePremium)
                            premium.Add(row.CargoId);
                    }
                }
                // An NPC colony whose warehouse buy has stayed unfilled long enough to bid above the seed ask
                // (StockRules.SustainedNpcBid) is a shortage the market has not covered, like a bloc at full premium.
                if (!StockRules.IsPlayerColony(colony) && colony.TryGetDataBlob<LogiBaseDB>(out var npcBook)
                    && game.Factions.TryGetValue(colony.FactionOwnerID, out var npcFaction)
                    && npcFaction.TryGetDataBlob<FactionInfoDB>(out var npcInfo))
                {
                    foreach (var listing in npcBook.Listings.Values)
                    {
                        if (listing.BuyQuantity <= 0 || string.IsNullOrEmpty(listing.CargoId))
                            continue;
                        decimal seedAsk = EnergyPricing.SeedAsk(game, npcInfo, listing.CargoId);
                        if (seedAsk > 0 && listing.Bid > seedAsk)
                        {
                            premium.Add(listing.CargoId);
                            npcDemand.Add(listing.CargoId);
                        }
                    }
                }
                // The player's demand counts like a bloc's: a buy listing that is still unfilled at the full seed ask or
                // better is the player's "this market cannot cover me" (the same flag as a bloc's full premium). The
                // UnmetDays wait then applies as it does for a bloc.
                if (StockRules.IsPlayerColony(colony) && colony.TryGetDataBlob<LogiBaseDB>(out var playerBook)
                    && game.Factions.TryGetValue(colony.FactionOwnerID, out var playerFaction)
                    && playerFaction.TryGetDataBlob<FactionInfoDB>(out var playerInfo))
                {
                    foreach (var listing in playerBook.Listings.Values)
                    {
                        if (listing.BuyQuantity <= 0 || string.IsNullOrEmpty(listing.CargoId))
                            continue;
                        decimal seedAsk = EnergyPricing.SeedAsk(game, playerInfo, listing.CargoId);
                        if (seedAsk > 0 && listing.Bid >= seedAsk)
                        {
                            premium.Add(listing.CargoId);
                            playerDemand.Add(listing.CargoId);
                        }
                    }
                }
            }

            var result = new Dictionary<string, DemandState>(StringComparer.Ordinal);
            Entity? fallbackSponsor = null;
            foreach (var (id, state) in buys)
            {
                // A player-only shortage has no bloc buying the good to sponsor the charter: the system's richest bloc
                // colony (lowest id on a tie) stands in, as the sponsor of a charter it pays for.
                if (state.Sponsor == null && (playerDemand.Contains(id) || npcDemand.Contains(id)))
                    state.Sponsor = fallbackSponsor ??= PlayerDemandSponsor(game, system);
                // A seller no longer blocks the charter: the trigger is a price that has stayed at
                // the full shortage premium, not the absence of a listing.
                if (state.TotalBuy <= 0 || !premium.Contains(id) || state.Sponsor == null)
                    continue;
                // One live company per good per system (bloc and player demand alike): don't start
                // a second unmet clock, or charter "Americas Methalox Co. 2", while the first is live.
                if (HasLiveCompanyFor(game, system, id))
                    continue;
                result[id] = state;
            }
            return result;
        }

        /// <summary>The bloc colony in this system that sponsors a charter for the player's demand: the one with the most funds that can afford the seed funds.</summary>
        static Entity? PlayerDemandSponsor(Game game, StarSystem system)
            => Colonies(system)
                .Where(c => IsBloc(game, c)
                    && game.Factions.TryGetValue(c.FactionOwnerID, out var f)
                    && f.TryGetDataBlob<FactionInfoDB>(out var fi)
                    && fi.Money.GetCurrentFunds() >= SeedFunds)
                .OrderByDescending(c => (game.Factions[c.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Money.GetCurrentFunds())
                .ThenBy(c => c.Id)
                .FirstOrDefault();

        static bool IsBloc(Game game, Entity colony)
            => game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
               && faction.TryGetDataBlob<FactionInfoDB>(out var info)
               && info.NpcEconomy
               && info.SponsorFactionId == 0;

        /// <summary>
        /// A live chartered company in this system already founded to produce and sell this good
        /// (<see cref="SpawnedCompany.CargoId"/>, faction still in the game).
        /// </summary>
        internal static bool HasLiveCompanyFor(Game game, StarSystem system, string cargoId)
            => game?.NpcCompanies?.Spawned != null && system != null && !string.IsNullOrEmpty(cargoId)
               && game.NpcCompanies.Spawned.Any(s =>
                   s.SystemId == system.ID
                   && string.Equals(s.CargoId, cargoId, StringComparison.Ordinal)
                   && game.Factions.ContainsKey(s.FactionId));

        static Entity? Spawn(Game game, StarSystem system, string cargoId, Entity sponsorColony, DateTime now, bool forced)
        {
            if (!CanSpawnIn(game, system, now, out _))
                return null;
            if (HasLiveCompanyFor(game, system, cargoId))
                return null;
            if (!game.Factions.TryGetValue(sponsorColony.FactionOwnerID, out var sponsor)
                || !sponsor.TryGetDataBlob<FactionInfoDB>(out var sponsorInfo))
                return null;
            if (BlocDemand.SpareFunds(sponsorColony) < SeedFunds)
                return null;

            var kit = KitFor(game, cargoId);
            if (kit == null)
                return null;

            var placed = PlaceOn(game, system, sponsor, sponsorColony, cargoId, kit);
            if (placed == null)
                return null;
            var body = placed.Value.Body;
            var layer = placed.Value.Layer;
            // A mantle or seabed charter mines with the sponsor's design for that layer, in place of the kit's crust mine.
            if (layer != DepositLayer.Crust)
                kit = WithLayerMine(game, kit, placed.Value.MineDesignId!);

            string goodName = GoodName(sponsorInfo.Data, cargoId);
            string companyName = UniqueName(game, CompanyName(game, sponsor, goodName));
            string abbr = Abbreviation(companyName);

            int scale = KitScale(game, system, cargoId, kit, body, sponsorInfo, layer);
            int people = PeopleForScale(scale);
            if (!TryTakePeople(sponsorColony, people, out var species, out _))
                return null;
            var installations = ScaledInstallations(game, kit, scale);
            // The kit's food and water are for one seed population, so they grow with the people sent.
            var cargo = (kit.Cargo ?? Enumerable.Empty<ColonyBlueprint.StartingItemBlueprint>())
                .Select(i => i.Id is ColonyNeeds.FoodId or ColonyNeeds.WaterId
                    ? new ColonyBlueprint.StartingItemBlueprint { Id = i.Id, Amount = i.Amount * (uint)scale, Type = i.Type } : i)
                .ToList();
            double targetPerDay = Math.Max(1, EstimateKitOutputPerDay(game, sponsorInfo, body, cargoId, kit, layer) * scale);

            if (!body.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
            var blueprint = new ColonyBlueprint
            {
                UniqueID = "npc-company-" + cargoId,
                Name = companyName,
                OwnerFaction = companyName,
                StartingPopulation = people,
                StartingCrewPool = 0,
                Body = nameDB.DefaultName,
                System = system.ID,
                Installations = installations,
                Cargo = cargo,
                ComponentDesigns = installations.Select(i => i.Id).Distinct(StringComparer.Ordinal).ToList(),
                Market = CharterMarket(sponsorInfo, cargoId, targetPerDay),
                SeatAdministrator = true,
                TechFromStartingItems = true,
            };

            Entity? company = null;
            Entity colony;
            try
            {
                sponsorInfo.Money.AddExpense(now, TransactionCategory.Charter,
                    $"Charter of {companyName} to supply {goodName}", SeedFunds);

                // CreateBasicFaction allocates a mask index and throws once 32 have ever been handed out.
                company = FactionFactory.CreateBasicFaction(game, companyName, abbr, 0);
                company.FactionOwnerID = company.Id;
                if (!company.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                info.AutoHires = true;
                // Jon, 2 Dec 2026: companies run the player's economy rules: they pay crew and staff wages and their labs'
                // daily cost, and collect the residents' tax, like the Earth blocs (FactionSpending.PaysWages).
                info.NpcEconomy = true;
                // Company-town life-support levy (like Luna Concord's) covers most of the kit's municipal
                // staff overhead while still requiring real product sales to break even and grow.
                info.TaxPerPersonPerMonth = CompanyTaxPerPersonPerMonth;
                info.SponsorFactionId = sponsor.Id;
                info.SpawnedGood = cargoId;
                if (!sponsor.TryGetDataBlob<NameDB>(out var sponsorNameDB)) throw new KeyNotFoundException(nameof(NameDB));
                info.Money.AddIncome(now, TransactionCategory.Charter,
                    $"Seed funds from {sponsorNameDB.DefaultName}", SeedFunds);
                if (!info.KnownSystems.Contains(system.ID))
                    info.KnownSystems.Add(system.ID);
                if (!info.Species.Contains(species))
                    info.Species.Add(species);
                SpeciesCargo.Register(info.Data, info.Species);

                CopyLibraries(sponsorInfo, info);
                UnlockRecipeTree(info, cargoId);
                RegisterRecipes(info);
                SeedStances(game, company, info);

                colony = ColonyFactory.CreateFromBlueprint(game, company, species, system, body, blueprint, exactMineralReadings: false);
                // The sponsor hands over full readings of every layer it knows on this body, then the mines recalc.
                if (body.TryGetDataBlob<MineralsDB>(out var bodyMinerals))
                {
                    GeoSurveyLevels.HandOverReadings(bodyMinerals, sponsorInfo.FactionMask, info.FactionMask);
                    MiningHelper.RefreshBodyMiningRates(body);
                }
                // Kit designs are already on the company; add any other catalog designs for templates it inherited.
                NpcCatalogDesigns.GrantMissing(game, info);
                RegisterRecipes(info);
                ApplyFoundingMake(colony, cargoId, targetPerDay);
                SeedInputBuys(game, colony, info, cargoId, targetPerDay);
                SeedPlantFuel(colony, info, cargoId);
                Workforce.Ensure(colony);
                Workforce.Recalc(colony, initial: true);
                ReserveKitStores(colony, cargo, cargoId);
                TrimFoundingListings(colony, info);
                Pulsar4X.Energy.ColonyPowerProcessor.Recalc(colony);
                Pulsar4X.Energy.ColonyPowerProcessor.FillBatteries(colony);
            }
            catch
            {
                ReturnPeople(sponsorColony, species, people);
                sponsorInfo.Money.AddIncome(now, TransactionCategory.Charter, $"Refund: {companyName} failed to found", SeedFunds);
                if (company != null)
                {
                    if (company.TryGetDataBlob<FactionInfoDB>(out var failed))
                    {
                        decimal leftover = failed.Money.GetCurrentFunds();
                        if (leftover > 0)
                            failed.Money.AddExpense(now, TransactionCategory.Charter, "Founding failed", leftover);
                    }
                    game.Factions.Remove(company.Id);
                }
                throw;
            }

            game.NpcCompanies.LastSpawnBySystem[system.ID] = now;
            game.NpcCompanies.Spawned.Add(new SpawnedCompany
            {
                FactionId = company.Id,
                SponsorFactionId = sponsor.Id,
                ColonyId = colony.Id,
                SystemId = system.ID,
                CargoId = cargoId,
                SpawnedAt = now,
            });

            if (!sponsor.TryGetDataBlob<NameDB>(out var nameDB2)) throw new KeyNotFoundException(nameof(NameDB));
            string message = $"{nameDB2.DefaultName} has chartered {companyName} to supply {goodName}.";
            game.Events.Publish(Event.Create(
                EventType.NpcCompanySpawned, now, message, company.Id, system.ID, colony.Id,
                game.Factions.Keys.ToList()));
            return colony;
        }

        static void FoldDue(Game game, StarSystem system, DateTime now)
        {
            foreach (var record in game.NpcCompanies.Spawned.Where(s => s.SystemId == system.ID).ToList())
            {
                if (!game.Factions.TryGetValue(record.FactionId, out var company)
                    || !company.TryGetDataBlob<FactionInfoDB>(out var info))
                {
                    game.NpcCompanies.Spawned.Remove(record);
                    continue;
                }
                var colony = info.Colonies.FirstOrDefault(c => c.Id == record.ColonyId) ?? info.Colonies.FirstOrDefault();
                bool broke = info.Money.GetCurrentFunds() <= 0 && HasNoStock(colony, info);
                if (!broke)
                {
                    record.BrokeSince = null;
                    continue;
                }
                record.BrokeSince ??= now;
                if ((now - record.BrokeSince.Value).TotalDays + 0.001 < FoldDays)
                    continue;
                Fold(game, record, company, info, colony, now);
            }
        }

        static void Fold(Game game, SpawnedCompany record, Entity company, FactionInfoDB info, Entity? colony, DateTime now)
        {
            if (!game.Factions.TryGetValue(record.SponsorFactionId, out var sponsor)
                || !sponsor.TryGetDataBlob<FactionInfoDB>(out var sponsorInfo))
                return;

            if (colony != null)
            {
                info.Colonies.Remove(colony);
                if (!sponsorInfo.Colonies.Contains(colony))
                    sponsorInfo.Colonies.Add(colony);
                Rehome(colony, company, sponsor);
                RehomeColonyPeople(colony, info, sponsorInfo, company, sponsor);
                if (colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo)
                    && colonyInfo.PlanetEntity.TryGetDataBlob<MineralsDB>(out var minerals))
                {
                    minerals.GrantFactionAccess(sponsorInfo.FactionMask);
                    // Everything the company read on this body, mantle and seabed included, goes up as full readings.
                    GeoSurveyLevels.HandOverReadings(minerals, info.FactionMask, sponsorInfo.FactionMask);
                    MiningHelper.RefreshBodyMiningRates(colonyInfo.PlanetEntity);
                }
            }

            RehomeShipsAndFleets(game, company, sponsor);
            RetargetShipments(game, company.Id, sponsor.Id);
            MoveCommuters(game, company.Id, sponsor.Id);

            decimal leftover = info.Money.GetCurrentFunds();
            if (leftover > 0)
            {
                info.Money.AddExpense(now, TransactionCategory.Charter, "Fold back into sponsor", leftover);
                if (!company.TryGetDataBlob<NameDB>(out var companyNameDB)) throw new KeyNotFoundException(nameof(NameDB));
                sponsorInfo.Money.AddIncome(now, TransactionCategory.Charter,
                    $"Fold of {companyNameDB.DefaultName}", leftover);
            }

            if (!company.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
            if (!sponsor.TryGetDataBlob<NameDB>(out var nameDB2)) throw new KeyNotFoundException(nameof(NameDB));
            string message = $"{nameDB.DefaultName} has folded back into {nameDB2.DefaultName}.";
            game.Events.Publish(Event.Create(
                EventType.NpcCompanyFolded, now, message, sponsor.Id, record.SystemId, colony?.Id,
                game.Factions.Keys.ToList()));

            info.EventLog?.Unsubscribe();
            game.Factions.Remove(company.Id);
            game.NpcCompanies.Spawned.Remove(record);
            foreach (var other in game.Factions.Values)
            {
                if (!other.TryGetDataBlob<FactionInfoDB>(out var otherInfo))
                    continue;
                otherInfo.Stances.Remove(company.Id);
                otherInfo.Grants.Remove(company.Id);
            }
        }

        /// <summary>
        /// The people who sit the colony's posts (city-hall chairs and the industry seat) keep their posts and now
        /// work for the sponsor. An industry seat whose head cannot be found is emptied, so it never points at
        /// someone of the folded faction.
        /// </summary>
        static void RehomeColonyPeople(Entity colony, FactionInfoDB from, FactionInfoDB to, Entity company, Entity sponsor)
        {
            var people = new Dictionary<int, Entity>();
            foreach (var commander in from.Commanders.ToList())
            {
                if (commander.TryGetDataBlob<CommanderDB>(out var db) && db.AssignedTo == colony.Id)
                    people[commander.Id] = commander;
            }
            if (colony.TryGetDataBlob<IndustrySeatDB>(out var seat) && seat.HeadId >= 0
                && colony.Manager != null && colony.Manager.TryGetGlobalEntityById(seat.HeadId, out var head)
                && head.FactionOwnerID == company.Id)
                people[head.Id] = head;
            if (colony.TryGetDataBlob<AdminSpaceDB>(out var admin))
            {
                foreach (var chair in admin.CommanderSeats)
                {
                    if (chair.CommanderID >= 0 && colony.Manager != null
                        && colony.Manager.TryGetGlobalEntityById(chair.CommanderID, out var holder)
                        && holder.FactionOwnerID == company.Id)
                        people[holder.Id] = holder;
                }
            }

            foreach (var person in people.Values)
            {
                from.Commanders.Remove(person);
                if (!to.Commanders.Contains(person))
                    to.Commanders.Add(person);
                person.FactionOwnerID = sponsor.Id;
                if (person.TryGetDataBlob<NameDB>(out var names))
                {
                    string name = names.GetName(company.Id);
                    if (string.IsNullOrEmpty(name))
                        name = names.DefaultName;
                    if (!string.IsNullOrEmpty(name))
                        names.SetName(sponsor.Id, name);
                }
            }

            IndustrySeat.ClearIfDangling(colony);
        }

        internal static void Rehome(Entity entity, Entity from, Entity to)
        {
            if (!from.TryGetDataBlob<FactionOwnerDB>(out var factionOwnerDB)) throw new KeyNotFoundException(nameof(FactionOwnerDB));
            factionOwnerDB.RemoveEntity(entity);
            if (!to.TryGetDataBlob<FactionOwnerDB>(out var toFactionOwnerDB)) throw new KeyNotFoundException(nameof(FactionOwnerDB));
            toFactionOwnerDB.SetOwned(entity);
            entity.FactionOwnerID = to.Id;
            if (entity.TryGetDataBlob<NameDB>(out var names))
            {
                string name = names.GetName(from.Id);
                if (string.IsNullOrEmpty(name))
                    name = names.DefaultName;
                if (!string.IsNullOrEmpty(name))
                    names.SetName(to.Id, name);
            }
        }

        static void RehomeShipsAndFleets(Game game, Entity company, Entity sponsor)
        {
            var seen = new HashSet<int>();
            void Take(Entity entity)
            {
                if (entity == null || entity.Id == company.Id || !seen.Add(entity.Id))
                    return;
                if (entity.FactionOwnerID == company.Id || (company.TryGetDataBlob<FactionOwnerDB>(out var companyFactionOwnerDB) ? companyFactionOwnerDB : throw new KeyNotFoundException(nameof(FactionOwnerDB))).OwnedEntities.ContainsKey(entity.Id))
                    Rehome(entity, company, sponsor);
            }

            if (!company.TryGetDataBlob<FactionOwnerDB>(out var factionOwnerDB)) throw new KeyNotFoundException(nameof(FactionOwnerDB));
            foreach (var entity in factionOwnerDB.OwnedEntities.Values.ToList())
                Take(entity);
            foreach (var system in game.Systems)
            {
                foreach (var ship in system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
                    Take(ship);
                foreach (var fleet in system.GetAllEntitiesWithDataBlob<FleetDB>())
                    Take(fleet);
            }
        }

        static void RetargetShipments(Game game, int companyId, int sponsorId)
        {
            foreach (var system in game.Systems)
            {
                foreach (var holder in system.GetAllEntitiesWithDataBlob<CargoStorageDB>())
                {
                    foreach (var shipment in ShipmentBook.At(holder))
                    {
                        if (shipment.BuyerFactionId != companyId && shipment.SellerFactionId != companyId)
                            continue;
                        if (shipment.BuyerFactionId == companyId)
                            shipment.BuyerFactionId = sponsorId;
                        if (shipment.SellerFactionId == companyId)
                            shipment.SellerFactionId = sponsorId;
                    }
                }
            }
        }

        static void MoveCommuters(Game game, int companyId, int sponsorId)
        {
            foreach (var system in game.Systems)
            {
                foreach (var colony in system.GetAllEntitiesWithDataBlob<ColonyWorkforceDB>())
                {
                    if (!colony.TryGetDataBlob<ColonyWorkforceDB>(out var db)) throw new KeyNotFoundException(nameof(ColonyWorkforceDB));
                    if (!db.Commuters.TryGetValue(companyId, out var n) || n == 0)
                    {
                        db.Commuters.Remove(companyId);
                        continue;
                    }
                    db.Commuters.Remove(companyId);
                    if (sponsorId == companyId)
                        continue;
                    db.Commuters.TryGetValue(sponsorId, out var have);
                    db.Commuters[sponsorId] = have + n;
                }
            }
        }

        static bool HasNoStock(Entity? colony, FactionInfoDB info)
        {
            if (colony == null || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return true;
            foreach (var cargo in info.Data.CargoGoods.GetAll().Values)
            {
                if (storage.GetUnitsStored(cargo, includeEscro: false) > 0)
                    return false;
            }
            return true;
        }

        static NpcCompanyKitBlueprint? KitFor(Game game, string cargoId)
        {
            var kits = game.StartingGameData?.NpcCompanyKits;
            if (kits == null || kits.Count == 0)
                return null;
            foreach (var kit in kits.Values)
            {
                if (kit.Goods != null && kit.Goods.Any(g => string.Equals(g, cargoId, StringComparison.Ordinal)))
                    return kit;
            }
            // A mineral no kit lists uses the first mining kit; any other good the first manufacturing kit.
            foreach (var faction in game.Factions.Values)
            {
                if (faction.TryGetDataBlob<FactionInfoDB>(out var info)
                    && (info.Data.CargoGoods.IsMineral(cargoId) || info.Data.LockedCargoGoods.IsMineral(cargoId)))
                {
                    return kits.Values.FirstOrDefault(k => IsCategory(k, NpcCompanyKitBlueprint.Mining));
                }
            }
            return kits.Values.FirstOrDefault(k => IsCategory(k, NpcCompanyKitBlueprint.Manufacturing))
                ?? kits.Values.FirstOrDefault();
        }

        static bool IsCategory(NpcCompanyKitBlueprint kit, string category)
            => string.Equals(kit.Category, category, StringComparison.OrdinalIgnoreCase);

        internal readonly record struct Placement(Entity Body, DepositLayer Layer, string? MineDesignId);

        static Placement? PlaceOn(Game game, StarSystem system, Entity sponsor, Entity sponsorColony, string cargoId, NpcCompanyKitBlueprint kit)
        {
            if (!sponsorColony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var sponsorBody = colonyInfoDB.PlanetEntity;
            if (CanProduce(sponsor, sponsorBody, cargoId, kit)
                && GeoSurveyLevels.CanFoundColony(sponsorBody, sponsor.Id))
                return new Placement(sponsorBody, DepositLayer.Crust, null);
            if (!sponsor.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Entity? best = null;
            long bestAmount = -1;
            foreach (var body in system.GetAllEntitiesWithDataBlob<MineralsDB>())
            {
                if (!HasDeposit(info, body, cargoId, out long amount))
                    continue;
                if (amount > bestAmount || (amount == bestAmount && (best == null || body.Id < best.Id)))
                {
                    bestAmount = amount;
                    best = body;
                }
            }
            if (best != null)
                return new Placement(best, DepositLayer.Crust, null);
            // Sponsor cannot produce this mineral from any crust deposit. A mantle or seabed deposit it has
            // surveyed will do, if it holds a mine design for that layer. Refuse the charter when the system
            // has none, rather than founding a mine that cannot work.
            return PlaceOnLayer(game, system, info, cargoId, kit);
        }

        /// <summary>
        /// Mantle or seabed placement for a mining kit: the sponsor must have the layer known on the body
        /// (<see cref="HasDeposit(FactionInfoDB, Entity, string, DepositLayer, out long, out double)"/>) and a baked mine design
        /// for that layer and mineral that the data can also give the company. The biggest deposit wins.
        /// </summary>
        static Placement? PlaceOnLayer(Game game, StarSystem system, FactionInfoDB info, string cargoId, NpcCompanyKitBlueprint kit)
        {
            if (!IsCategory(kit, NpcCompanyKitBlueprint.Mining))
                return null;
            Placement? best = null;
            long bestAmount = -1;
            foreach (var layer in MiningHelper.Layers)
            {
                if (layer == DepositLayer.Crust)
                    continue;
                string? designId = FindLayerMineDesign(game, info, cargoId, layer);
                if (designId == null)
                    continue;
                foreach (var body in system.GetAllEntitiesWithDataBlob<MineralsDB>())
                {
                    if (!HasDeposit(info, body, cargoId, layer, out long amount, out _))
                        continue;
                    if (amount > bestAmount
                        || (amount == bestAmount && best != null && body.Id < best.Value.Body.Id))
                    {
                        bestAmount = amount;
                        best = new Placement(body, layer, designId);
                    }
                }
            }
            return best;
        }

        /// <summary>
        /// Id of a baked mine design the faction holds for this layer whose main mineral is <paramref name="cargoId"/>,
        /// when the scenario data can also hand it to a new company. Null when there is none.
        /// </summary>
        internal static string? FindLayerMineDesign(Game game, FactionInfoDB info, string cargoId, DepositLayer layer)
        {
            string? found = null;
            foreach (var (id, design) in info.ComponentDesigns.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (design == null || !design.TryGetAttribute<MineResourcesAtbDB>(out var atb))
                    continue;
                if (!GeoSurveyLevels.TryParseLayer(atb.Layer, out var parsed) || parsed != layer)
                    continue;
                if (MainMineral(atb) != cargoId)
                    continue;
                if (game.StartingGameData == null || !game.StartingGameData.ComponentDesigns.ContainsKey(design.UniqueID))
                    continue;
                found = design.UniqueID;
                break;
            }
            return found;
        }

        /// <summary>The mineral a mine design digs at the highest rate (its by-products are listed beside it).</summary>
        internal static string? MainMineral(MineResourcesAtbDB atb)
            => atb.ResourcesPerEconTick == null || atb.ResourcesPerEconTick.Count == 0
                ? null
                : atb.ResourcesPerEconTick.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal).First().Key;

        static NpcCompanyKitBlueprint WithLayerMine(Game game, NpcCompanyKitBlueprint kit, string mineDesignId)
        {
            var copy = new NpcCompanyKitBlueprint
            {
                UniqueID = kit.UniqueID,
                Category = kit.Category,
                Goods = kit.Goods,
                Cargo = kit.Cargo,
                Installations = new List<ColonyBlueprint.StartingItemBlueprint>(),
            };
            foreach (var item in kit.Installations ?? new List<ColonyBlueprint.StartingItemBlueprint>())
            {
                copy.Installations.Add(new ColonyBlueprint.StartingItemBlueprint
                {
                    Id = RoleOf(game, item.Id).HasFlag(KitInstallationRole.Mine) ? mineDesignId : item.Id,
                    Amount = item.Amount,
                    Type = item.Type,
                });
            }
            return copy;
        }

        static bool CanProduce(Entity sponsor, Entity body, string cargoId, NpcCompanyKitBlueprint kit)
        {
            if (!GeoSurveyLevels.CanFoundColony(body, sponsor.Id))
                return false;
            if (IsCategory(kit, NpcCompanyKitBlueprint.Mining))
            {
                if (!sponsor.TryGetDataBlob<FactionInfoDB>(out var sponsorFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                return HasDeposit(sponsorFactionInfoDB, body, cargoId, out _);
            }
            // Refining, farming and manufacturing can be done on the sponsor's body.
            return true;
        }

        internal static bool HasDeposit(FactionInfoDB info, Entity body, string cargoId, out long amount)
            => HasDeposit(info, body, cargoId, out amount, out _);

        /// <summary>
        /// Crust is the existing check. Mantle and seabed need the layer to exist on the body and the faction to have
        /// read it (access is not None): a new layer is never omniscient. Accessibility uses that layer's mining tech.
        /// </summary>
        internal static bool HasDeposit(FactionInfoDB info, Entity body, string cargoId, DepositLayer layer, out long amount, out double accessibility)
        {
            if (layer == DepositLayer.Crust)
                return HasDeposit(info, body, cargoId, out amount, out accessibility);
            amount = 0;
            accessibility = 0;
            if (!GeoSurveyLevels.CanSurveyLayer(body, layer) || !body.TryGetDataBlob<MineralsDB>(out var minerals))
                return false;
            int id;
            if (info.Data.CargoGoods.IsMineral(cargoId))
                id = info.Data.CargoGoods.GetMineral(cargoId).ID;
            else if (info.Data.LockedCargoGoods.IsMineral(cargoId))
                id = info.Data.LockedCargoGoods.GetMineral(cargoId).ID;
            else
                return false;
            if (!minerals.For(layer).TryGetValue(id, out var deposit))
                return false;
            int factionId = info.OwningEntity != null && info.OwningEntity.IsValid ? info.OwningEntity.Id : 0;
            if (!GeoSurveyLevels.CanFoundColony(body, factionId))
                return false;
            if (!MiningHelper.LayerIsKnown(deposit, info.FactionMask))
                return false;
            amount = deposit.Amount.For(info.FactionMask) ?? 0;
            accessibility = MiningHelper.EffectiveAccessibility(deposit, MiningHelper.AccessibilityBonus(info, layer));
            return amount > 0;
        }

        internal static bool HasDeposit(FactionInfoDB info, Entity body, string cargoId, out long amount, out double accessibility)
        {
            amount = 0;
            accessibility = 0;
            if (!body.TryGetDataBlob<MineralsDB>(out var minerals))
                return false;
            int id;
            try
            {
                if (info.Data.CargoGoods.IsMineral(cargoId))
                    id = info.Data.CargoGoods.GetMineral(cargoId).ID;
                else if (info.Data.LockedCargoGoods.IsMineral(cargoId))
                    id = info.Data.LockedCargoGoods.GetMineral(cargoId).ID;
                else
                    return false;
            }
            catch
            {
                return false;
            }
            if (!minerals.Minerals.TryGetValue(id, out var deposit))
                return false;
            int factionId = info.OwningEntity != null && info.OwningEntity.IsValid
                ? info.OwningEntity.Id
                : 0;
            if (!GeoSurveyLevels.CanFoundColony(body, factionId))
                return false;
            amount = deposit.Amount.For(info.FactionMask) ?? 0;
            // Mined-out deposits keep a 0.1 accessibility floor from Deplete; they are not a charter site.
            // Charter sizing uses Crust Mining's effective accessibility (crust / surface deposits) so a poor deposit can still pay.
            accessibility = MiningHelper.EffectiveAccessibility(deposit, MiningHelper.AccessibilityBonus(info));
            return amount > 0;
        }


        /// <summary>Maximum charter kit scale funded by <see cref="SeedFunds"/> so the new company's
        /// 3-month staff wage reserve leaves working capital for initial inputs.</summary>
        public const int MaxFundedKitScale = 4;

        static int KitScale(Game game, StarSystem system, string cargoId, NpcCompanyKitBlueprint kit, Entity body, FactionInfoDB sponsorInfo, DepositLayer layer = DepositLayer.Crust)
        {
            double need = UnmetQuantityPerDay(system, cargoId);
            double one = EstimateKitOutputPerDay(game, sponsorInfo, body, cargoId, kit, layer);
            if (need <= 0 || one <= 0)
                return 1;
            int cap = Math.Min(MaxKitScale, MaxFundedKitScale);
            return (int)Math.Min(cap, Math.Max(1, Math.Ceiling(need / one)));
        }

        internal static double UnmetQuantityPerDay(StarSystem system, string cargoId)
        {
            long buy = 0;
            double use = 0;
            foreach (var colony in Colonies(system))
            {
                if (MarketBook.TryGet(colony, cargoId, out var listing))
                    buy += Math.Max(0, listing.BuyQuantity);
                if (colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy)
                    && policy.Rows.TryGetValue(cargoId, out var row) && row.UsePerDay > 0)
                    use += row.UsePerDay;
            }
            return Math.Max(use, buy / (double)ManageWarehousePlan.RunwayDays);
        }

        internal static double EstimateKitOutputPerDay(Game game, FactionInfoDB sponsorInfo, Entity body, string cargoId, NpcCompanyKitBlueprint kit, DepositLayer layer = DepositLayer.Crust)
        {
            int mines = InstallationCount(game, kit, KitInstallationRole.Mine);
            int refineries = InstallationCount(game, kit, KitInstallationRole.Refinery);
            int factories = InstallationCount(game, kit, KitInstallationRole.Factory);
            double farmPoints = FarmPoints(game, sponsorInfo, kit);

            var recipe = MaterialOf(sponsorInfo.Data, cargoId);
            if (recipe != null && recipe.IndustryPointCosts > 0 && recipe.OutputAmount > 0)
            {
                double ip = 0;
                if (string.Equals(recipe.IndustryTypeID, IndustryRole(game, CoreIds.Refining), StringComparison.OrdinalIgnoreCase))
                    ip = refineries * NominalRefineryPoints;
                else if (string.Equals(recipe.IndustryTypeID, IndustryRole(game, CoreIds.Manufacturing), StringComparison.OrdinalIgnoreCase))
                    ip = factories * NominalFactoryPoints;
                else if (string.Equals(recipe.IndustryTypeID, IndustryRole(game, CoreIds.Agriculture), StringComparison.OrdinalIgnoreCase))
                    ip = farmPoints;
                if (ip > 0)
                    return ip / recipe.IndustryPointCosts * recipe.OutputAmount;
            }

            if (IsCategory(kit, NpcCompanyKitBlueprint.Farm)
                || string.Equals(cargoId, CoreRoles.Id(game, CoreIdKind.CargoGood, ColonyNeeds.FoodId), StringComparison.Ordinal))
                return Math.Max(1, farmPoints);

            if (mines > 0)
            {
                double perDay = MineOutputPerDay(game, sponsorInfo, cargoId, kit);
                if (HasDeposit(sponsorInfo, body, cargoId, layer, out _, out double accessibility))
                    return perDay * Math.Max(0, accessibility);
                return perDay;
            }
            if (farmPoints > 0)
                return farmPoints;
            if (refineries > 0)
                return NominalRefineryPoints;
            if (factories > 0)
                return NominalFactoryPoints;
            return 0;
        }

        static int InstallationCount(Game game, NpcCompanyKitBlueprint kit, KitInstallationRole role)
            => kit.Installations?.Sum(i => RoleOf(game, i.Id).HasFlag(role) ? (int)i.Amount : 0) ?? 0;

        /// <summary>What a kit installation does (docs/plans/mod-data-coupling.md, step 4).</summary>
        [Flags]
        public enum KitInstallationRole
        {
            None = 0,
            Mine = 1,
            Refinery = 2,
            Factory = 4,
            Farm = 8,
            /// <summary>A Colony Admin (city hall), with or without logistics: one per company, whatever the kit's scale.</summary>
            ColonyOffice = 16,
        }

        /// <summary>
        /// The role of a kit installation, read from its design's template rather than its id: a
        /// <see cref="MineResourcesAtbDB"/> is a mine, an <see cref="IndustryAtb"/> is a refinery, factory or farm by
        /// the industry types it lists, and an <see cref="AdminSpaceAtb"/> or <see cref="LogiBaseAtb"/> is an office.
        /// None when the design or its template is not loaded.
        /// </summary>
        internal static KitInstallationRole RoleOf(Game game, string? designId)
        {
            var data = game.StartingGameData;
            if (data == null || string.IsNullOrEmpty(designId) || !data.ComponentDesigns.TryGetValue(designId, out var design))
                return KitInstallationRole.None;
            string templateId = design.TemplateId ?? "";
            if (!data.ComponentTemplates.TryGetValue(templateId, out var template) || template?.Properties == null)
                return KitInstallationRole.None;
            var role = KitInstallationRole.None;
            foreach (var property in template.Properties)
            {
                string type = property.AttributeType ?? "";
                if (type == typeof(MineResourcesAtbDB).FullName)
                    role |= KitInstallationRole.Mine;
                else if (type == typeof(AdminSpaceAtb).FullName || type == typeof(LogiBaseAtb).FullName)
                    role |= KitInstallationRole.ColonyOffice;
                else if (type == typeof(IndustryAtb).FullName && property.DataDict != null)
                {
                    if (property.DataDict.ContainsKey(IndustryRole(game, CoreIds.Refining)))
                        role |= KitInstallationRole.Refinery;
                    if (property.DataDict.ContainsKey(IndustryRole(game, CoreIds.Manufacturing)))
                        role |= KitInstallationRole.Factory;
                    if (property.DataDict.ContainsKey(IndustryRole(game, CoreIds.Agriculture)))
                        role |= KitInstallationRole.Farm;
                }
            }
            return role;
        }

        /// <summary>A kit installation that generates or stores grid power (a fuel plant, a solar farm, a battery).</summary>
        static bool IsKitPowerGear(Game game, string? designId)
        {
            var data = game.StartingGameData;
            if (data == null || string.IsNullOrEmpty(designId) || !data.ComponentDesigns.TryGetValue(designId, out var design))
                return false;
            string templateId = design.TemplateId ?? "";
            if (!data.ComponentTemplates.TryGetValue(templateId, out var template) || template?.Properties == null)
                return false;
            foreach (var property in template.Properties)
            {
                string type = property.AttributeType ?? "";
                if (type == typeof(PowerPlantAtb).FullName
                    || type == typeof(EnergyStoreAtb).FullName
                    || type == typeof(Pulsar4X.Energy.EnergyGenerationAtb).FullName
                    || type == typeof(Pulsar4X.Energy.EnergySolarGenerationAtb).FullName)
                    return true;
            }
            return false;
        }

        /// <summary>The industry type that plays <paramref name="role"/> (refining, manufacturing, agriculture) in the game's data.</summary>
        static string IndustryRole(Game game, string role) => CoreRoles.Id(game, CoreIdKind.IndustryType, role);

        /// <summary>
        /// Daily output of this kit's mines for <paramref name="cargoId"/>, from each installation's
        /// <see cref="MineResourcesAtbDB.ResourcesPerEconTick"/> when the sponsor has that design.
        /// Falls back to <see cref="NominalMinePerDay"/> per mine that has no listed rate.
        /// </summary>
        static double MineOutputPerDay(Game game, FactionInfoDB info, string cargoId, NpcCompanyKitBlueprint kit)
        {
            double total = 0;
            foreach (var item in kit.Installations ?? Enumerable.Empty<ColonyBlueprint.StartingItemBlueprint>())
            {
                if (!RoleOf(game, item.Id).HasFlag(KitInstallationRole.Mine))
                    continue;
                total += MineRatePerDay(info, item.Id, cargoId) * Math.Max(1, (long)item.Amount);
            }
            return total;
        }

        static double MineRatePerDay(FactionInfoDB info, string? designId, string cargoId)
        {
            if (string.IsNullOrEmpty(designId) || info?.ComponentDesigns == null)
                return NominalMinePerDay;
            if (info.ComponentDesigns.TryGetValue(designId, out var design)
                && design != null
                && design.TryGetAttribute<MineResourcesAtbDB>(out var atb)
                && atb.ResourcesPerEconTick != null
                && atb.ResourcesPerEconTick.TryGetValue(cargoId, out long rate)
                && rate > 0)
                return rate;
            return NominalMinePerDay;
        }

        /// <summary>
        /// Daily agriculture points of the kit's farms, from the sponsor's design of each when it holds one, else
        /// <see cref="FarmSitePointsPerDay"/> a farm.
        /// </summary>
        static double FarmPoints(Game game, FactionInfoDB info, NpcCompanyKitBlueprint kit)
        {
            double points = 0;
            if (kit.Installations == null)
                return 0;
            foreach (var item in kit.Installations)
            {
                if (!RoleOf(game, item.Id).HasFlag(KitInstallationRole.Farm))
                    continue;
                double each = FarmSitePointsPerDay;
                if (info.ComponentDesigns != null
                    && info.ComponentDesigns.TryGetValue(item.Id ?? "", out var design)
                    && design != null
                    && design.TryGetAttribute<IndustryAtb>(out var industry)
                    && industry.IndustryPoints.TryGetValue(IndustryRole(game, CoreIds.Agriculture), out int rate)
                    && rate > 0)
                    each = rate;
                points += item.Amount * each;
            }
            return points;
        }

        internal static List<ColonyBlueprint.StartingItemBlueprint> ScaledInstallations(Game game, NpcCompanyKitBlueprint kit, int scale)
        {
            scale = Math.Clamp(scale, 1, MaxKitScale);
            var list = new List<ColonyBlueprint.StartingItemBlueprint>();
            foreach (var item in kit.Installations ?? Enumerable.Empty<ColonyBlueprint.StartingItemBlueprint>())
            {
                uint amount = item.Amount;
                // Power plants and grid batteries stay at the kit's count: one kit plant (75 MW) already covers a
                // MaxKitScale company (about 15 MW of demand), so scaling them with the mines only hoarded fuel.
                if (scale > 1 && !RoleOf(game, item.Id).HasFlag(KitInstallationRole.ColonyOffice) && !IsKitPowerGear(game, item.Id))
                    amount = (uint)Math.Min(uint.MaxValue, (long)item.Amount * scale);
                list.Add(new ColonyBlueprint.StartingItemBlueprint { Id = item.Id, Amount = amount, Type = item.Type });
            }
            return list;
        }

        static List<ColonyBlueprint.MarketRowBlueprint> CharterMarket(FactionInfoDB info, string cargoId, double targetPerDay)
        {
            // Do not set GapPerDay: SeedMarketRows would copy it into the policy Min, and RunMarketPlan
            // uses policy Min as a sell hold, so a 75-day Make target would keep the founding good off
            // the market. IndustryMin is applied after the colony is created.
            var row = new ColonyBlueprint.MarketRowBlueprint
            {
                CargoId = cargoId,
                Role = "Sell",
            };
            if (CompanySellDays > 0)
                row.Max = Math.Max(1, (long)Math.Ceiling(targetPerDay * CompanySellDays));
            return new List<ColonyBlueprint.MarketRowBlueprint> { row };
        }

        static void ApplyFoundingMake(Entity colony, string cargoId, double targetPerDay)
        {
            long make = Math.Max(1, (long)Math.Ceiling(targetPerDay * ManageWarehousePlan.OutputMakeDays));
            long? sellAbove = CompanySellDays > 0
                ? Math.Max(1, (long)Math.Ceiling(targetPerDay * CompanySellDays))
                : null;
            // Make is the industry range (StockRules.Min). Do not copy it onto the policy row:
            // policy Min is a market reserve, and holding a 75-day Make target would keep the
            // founding good off the market (CharterMarket already avoids GapPerDay for this).
            var existing = StockRules.Get(colony, cargoId);
            StockRules.WriteAdminRule(colony, cargoId,
                existing?.MarketMin,
                make,
                existing?.IndustryMax,
                sellAbove);
        }

        static void UnlockRecipeTree(FactionInfoDB info, string cargoId)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void Walk(string id)
            {
                if (string.IsNullOrEmpty(id) || !seen.Add(id))
                    return;
                if (info.Data.LockedCargoGoods.Contains(id))
                    info.Data.Unlock(id);
                var material = MaterialOf(info.Data, id);
                if (material?.ResourceCosts == null)
                    return;
                foreach (var input in material.ResourceCosts.Keys)
                    Walk(input);
            }
            Walk(cargoId);
        }

        static void RegisterRecipes(FactionInfoDB info)
        {
            foreach (var mat in info.Data.CargoGoods.GetMaterialsList())
                info.IndustryDesigns[mat.UniqueID] = mat;
        }

        static void SeedInputBuys(Game game, Entity colony, FactionInfoDB info, string cargoId, double targetPerDay)
        {
            var recipe = MaterialOf(info.Data, cargoId);
            if (recipe?.ResourceCosts == null || recipe.ResourceCosts.Count == 0 || recipe.OutputAmount <= 0)
                return;
            foreach (var (inputId, cost) in recipe.ResourceCosts)
            {
                if (cost <= 0 || !info.Data.CargoGoods.Contains(inputId))
                    continue;
                double inputPerDay = targetPerDay * cost / recipe.OutputAmount;
                // Start with a 7-day working-capital input buffer rather than a 30-day hoard so the company
                // keeps cash for staff wages while its first output sells.
                long hold = Math.Max(cost, (long)Math.Ceiling(7.0 * inputPerDay));
                RequestHold(game, colony, info, inputId, hold);
            }
        }

        /// <summary>
        /// Ask the colony to buy and hold at least <paramref name="hold"/> of <paramref name="inputId"/>, through the
        /// same <see cref="SetStockRangeCommand"/> a player issues from the warehouse (MarketMin). The market pass then
        /// opens the bid at <see cref="StockRules.OpeningBid"/>, the same rule the player's market pass uses.
        /// </summary>
        internal static void RequestHold(Game game, Entity colony, FactionInfoDB info, string inputId, long hold)
        {
            if (hold <= 0 || !info.Data.CargoGoods.Contains(inputId))
                return;
            var existing = StockRules.Get(colony, inputId);
            long marketMin = Math.Max(existing?.MarketMin ?? 0, hold);
            // A kit's reserve sets Max to what the kit held; a hold above it would be refused, so the Max goes up with it.
            long? marketMax = existing?.Max is long max ? Math.Max(max, marketMin) : null;
            Issue(game, colony, new SetStockRangeCommand(
                colony.Id, inputId, marketMin, existing?.Min, existing?.IndustryMax, marketMax));

            // The warehouse command is the range; the market policy command is the bid, same as the player's market UI.
            // OpeningBid is the player's rule (the best available ask, the seed ask if no one sells). An existing higher bid is left alone.
            decimal ask = EnergyPricing.SeedAsk(game, info, inputId);
            decimal bid = StockRules.OpeningBid(game, colony, info, inputId);
            long policyMin = hold;
            long policyMax = hold;
            if (colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy) && policy.Rows.TryGetValue(inputId, out var row))
            {
                policyMin = Math.Max(row.Min, hold);
                policyMax = Math.Max(row.Max, policyMin);
                if (row.Ask > 0)
                    ask = row.Ask;
                if (row.Bid > bid)
                    bid = row.Bid;
            }
            else
                policyMax = policyMin;
            if (bid > 0 || ask > 0)
                Issue(game, colony, new SetMarketPolicyCommand(
                    colony.Id, inputId, policyMin, policyMax, AutoProduce: false, Ask: ask, Bid: bid));
        }

        /// <summary>The lowest posted sell ask for this cargo on the same body, or 0 if no one is selling.</summary>
        internal static decimal LowestAskOnBody(Game game, Entity buyer, string cargoId)
        {
            if (game == null || buyer == null || !buyer.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo) || colonyInfo.PlanetEntity == null)
                return 0;
            decimal lowest = 0;
            foreach (var seller in colonyInfo.PlanetEntity.ColoniesOnBody())
            {
                if (seller.Id == buyer.Id || !FactionStanceRules.CanTrade(game, buyer.FactionOwnerID, seller.FactionOwnerID))
                    continue;
                if (MarketBook.TryGet(seller, cargoId, out var sell)
                    && sell.SellQuantity > 0 && sell.Ask > 0
                    && (lowest <= 0 || sell.Ask < lowest))
                    lowest = sell.Ask;
            }
            return lowest;
        }

        /// <summary>Issue a player command as this colony's faction, through the same translator the UI uses.</summary>
        internal static CommandResult Issue(Game game, Entity colony, GameCommand command)
        {
            if (game == null || colony == null || !game.Factions.TryGetValue(colony.FactionOwnerID, out var faction))
                return CommandResult.Reject("Faction not found.");
            return new CommandTranslator(game).Translate(faction, colony, command);
        }

        internal static void SeedPlantFuel(Entity colony, FactionInfoDB info, string foundingGood)
        {
            if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power) || power.Plants == null)
                return;
            var fuelIds = power.Plants
                .Select(p => p.FuelId!)
                .Where(id => !string.IsNullOrEmpty(id))
                .Distinct(StringComparer.Ordinal);
            if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return;
            foreach (var fuelId in fuelIds)
            {
                if (info.Data.LockedCargoGoods.Contains(fuelId))
                    info.Data.Unlock(fuelId);
                var cargo = info.Data.CargoGoods.GetAny(fuelId);
                if (cargo == null)
                    continue;
                long want = ColonyPowerProcessor.FuelReserveUnits(colony, fuelId);
                if (want <= 0)
                    want = 1_000;
                long have = storage.GetUnitsStored(cargo, includeEscro: false);
                if (have < want)
                    storage.AddCargoByUnit(cargo, want - have);
                if (string.Equals(fuelId, foundingGood, StringComparison.Ordinal))
                    continue;
                var existing = StockRules.Get(colony, fuelId);
                StockRules.WriteAdminRule(colony, fuelId,
                    Math.Max(existing?.MarketMin ?? 0, want),
                    existing?.Min,
                    existing?.IndustryMax,
                    Math.Max(existing?.Max ?? 0, want));
            }
        }

        static void ReserveKitStores(Entity colony, IEnumerable<ColonyBlueprint.StartingItemBlueprint> cargo, string foundingGood)
        {
            foreach (var item in cargo)
            {
                if (string.IsNullOrEmpty(item.Id) || item.Amount == 0)
                    continue;
                if (string.Equals(item.Id, foundingGood, StringComparison.Ordinal))
                    continue;
                long amount = item.Amount;
                var existing = StockRules.Get(colony, item.Id);
                // Hold starter food/water via MarketMin and Max, but hold construction parts back from sale
                // (Max only) so spending starter parts does not trigger immediate buybacks that drain seed funds.
                bool lifeSupport = item.Id is ColonyNeeds.FoodId or ColonyNeeds.WaterId;
                long? marketMin = lifeSupport ? Math.Max(existing?.MarketMin ?? 0, amount) : existing?.MarketMin;
                StockRules.WriteAdminRule(colony, item.Id,
                    marketMin,
                    existing?.Min,
                    existing?.IndustryMax,
                    Math.Max(existing?.Max ?? 0, amount));
            }
        }

        /// <summary>
        /// The colony's market posts its first listings while the colony is being created, before the kit's reserve rules are
        /// written. Bring those listings in line with the rules, so a buyer cannot take the starter stock before the next
        /// market pass.
        /// </summary>
        static void TrimFoundingListings(Entity colony, FactionInfoDB info)
        {
            if (!colony.TryGetDataBlob<LogiBaseDB>(out var book))
                return;
            bool managed = GameEngine.People.MarketSeat.ManagesMarket(colony);
            if (!managed)
                return;
            foreach (var (id, listing) in book.Listings.ToList())
            {
                if (listing.SellQuantity <= 0 || StockRules.Get(colony, id)?.Max is not long max)
                    continue;
                if (!info.Data.CargoGoods.Contains(id))
                    continue;
                var good = info.Data.CargoGoods.GetAny(id);
                if (good == null)
                    continue;
                long allowed = Math.Max(0, MarketBook.Stock(colony, good) - max - StockRules.PendingRecycle(colony, id));
                if (listing.SellQuantity <= allowed)
                    continue;
                listing.SellQuantity = allowed;
                if (allowed == 0 && listing.BuyQuantity <= 0)
                {
                    MarketBook.RemoveListing(colony, id);
                    if (colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy) && policy.Rows.TryGetValue(id, out var row))
                        row.ListedSince = null;
                }
                StockRules.NoteMarketActivity(colony, id, listing.BuyQuantity, allowed, colony.StarSysDateTime);
            }
        }

        static ProcessedMaterial? MaterialOf(FactionDataStore data, string cargoId)
        {
            if (data.CargoGoods.IsMaterial(cargoId))
                return data.CargoGoods.GetMaterial(cargoId);
            if (data.LockedCargoGoods.IsMaterial(cargoId))
                return data.LockedCargoGoods.GetMaterial(cargoId);
            return null;
        }

        static void CopyLibraries(FactionInfoDB from, FactionInfoDB to)
        {
            foreach (var id in from.Data.Techs.Keys.ToList())
            {
                if (to.Data.LockedTechs.ContainsKey(id))
                    to.Data.Unlock(id);
                if (!to.Data.Techs.ContainsKey(id))
                    continue;
                int target = from.Data.Techs[id].Level;
                while (to.Data.Techs[id].Level < target)
                    to.Data.IncrementTechLevel(id);
            }
            foreach (var cargo in from.Data.CargoGoods.GetAll().Values)
            {
                if (to.Data.LockedCargoGoods.Contains(cargo.UniqueID))
                    to.Data.Unlock(cargo.UniqueID);
            }
            foreach (var id in from.Data.ComponentTemplates.Keys.ToList())
            {
                if (to.Data.LockedComponentTemplates.ContainsKey(id))
                    to.Data.Unlock(id);
            }
            foreach (var id in from.Data.IndustryTypes.Keys.ToList())
            {
                if (to.Data.LockedIndustryTypes.ContainsKey(id))
                    to.Data.Unlock(id);
            }
            foreach (var id in from.Data.Armor.Keys.ToList())
            {
                if (to.Data.LockedArmor.ContainsKey(id))
                    to.Data.Unlock(id);
            }
            foreach (var id in from.Data.SolarCells.Keys.ToList())
            {
                if (to.Data.LockedSolarCells.ContainsKey(id))
                    to.Data.Unlock(id);
            }
            foreach (var id in from.Data.CargoTypes.Keys.ToList())
            {
                if (to.Data.LockedCargoTypes.ContainsKey(id))
                    to.Data.Unlock(id);
            }
        }

        static void SeedStances(Game game, Entity company, FactionInfoDB info)
        {
            foreach (var other in game.Factions.Values)
            {
                if (other.Id == company.Id)
                    continue;
                if (!other.TryGetDataBlob<FactionInfoDB>(out var otherInfo))
                    continue;
                info.Stances[other.Id] = FactionStance.Friendly;
                otherInfo.Stances[company.Id] = FactionStance.Friendly;
                FactionStanceRules.SeedFromStance(info, other.Id, FactionStance.Friendly);
                FactionStanceRules.SeedFromStance(otherInfo, company.Id, FactionStance.Friendly);
            }
        }

        static bool TryTakePeople(Entity colony, long count, out Entity species, out int speciesId)
        {
            species = null!;
            speciesId = 0;
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var pop = colonyColonyInfoDB.Population;
            var pair = pop.OrderByDescending(p => p.Value).ThenBy(p => p.Key).FirstOrDefault(p => p.Value >= count);
            if (pair.Value < count)
                return false;
            speciesId = pair.Key;
            pop[speciesId] = pair.Value - count;
            if (!colony.Manager.TryGetEntityById(speciesId, out species))
                return false;
            return true;
        }

        static void ReturnPeople(Entity colony, Entity species, long count)
        {
            if (colony == null || species == null)
                return;
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var pop = colonyInfoDB.Population;
            pop.TryGetValue(species.Id, out long have);
            pop[species.Id] = have + count;
        }

        static string CompanyName(Game game, Entity sponsor, string goodName)
        {
            var settings = Settings(game);
            string template = string.IsNullOrEmpty(settings?.NameTemplate) ? "{Region} {Good} Co." : settings.NameTemplate;
            if (!sponsor.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
            string sponsorName = nameDB.DefaultName;
            string region = sponsorName;
            if (settings?.Regions != null && settings.Regions.TryGetValue(sponsorName, out var mapped) && !string.IsNullOrEmpty(mapped))
                region = mapped;
            else if (!string.IsNullOrEmpty(sponsorName))
                region = sponsorName.Split(' ')[0];
            return template.Replace("{Region}", region).Replace("{Good}", goodName);
        }

        static string UniqueName(Game game, string name)
        {
            if (game.Factions.Values.All(f => (f.TryGetDataBlob<NameDB>(out var fNameDB) ? fNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName != name))
                return name;
            for (int n = 2; n < 100; n++)
            {
                string candidate = name + " " + n;
                if (game.Factions.Values.All(f => (f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName != candidate))
                    return candidate;
            }
            return name + " " + game.Factions.Count;
        }

        static string Abbreviation(string name)
        {
            var parts = name.Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries);
            var letters = new string(parts.Where(p => p.Length > 0 && char.IsLetter(p[0])).Select(p => char.ToUpperInvariant(p[0])).Take(4).ToArray());
            return string.IsNullOrEmpty(letters) ? "CO" : letters;
        }

        static string GoodName(FactionDataStore data, string cargoId)
        {
            string name = data.GetName(cargoId);
            return string.IsNullOrEmpty(name) ? cargoId : name;
        }

        static NpcCompanySettingsBlueprint? Settings(Game game)
        {
            var store = game.StartingGameData;
            if (store?.NpcCompanySettings != null && store.NpcCompanySettings.TryGetValue(SettingsId, out var s))
                return s;
            return store?.NpcCompanySettings?.Values.FirstOrDefault();
        }

        static List<Entity> Colonies(StarSystem system)
            => system.GetAllEntitiesWithDataBlob<ColonyInfoDB>();
    }
}
