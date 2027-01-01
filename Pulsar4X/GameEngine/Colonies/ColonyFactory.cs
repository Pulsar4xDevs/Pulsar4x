using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Modding;
using Pulsar4X.Orbital;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Blueprints;
using Pulsar4X.Interfaces;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Components;
using Pulsar4X.Fleets;
using Pulsar4X.Logistics;
using Pulsar4X.Ships;
using System;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Pulsar4X.Sensors;

namespace Pulsar4X.Colonies
{
    public static class ColonyFactory
    {
        public const string DEFAULT_SUFFIX = "HQ";

        public static Entity CreateFromBlueprint(Game game, Entity faction, Entity species, StarSystem startingSystem, Entity systemBody, ColonyBlueprint colonyBlueprint, bool exactMineralReadings = true)
        {
            // The designs and ships made below take ids from the current game: make it this game, whichever thread
            // or other game called.
            using var scope = game.EnterScope();
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));

            // A sandbox start opens everything, as PlaceOwnedColonies does for a placed faction.
            if (colonyBlueprint.UnlockAllTech)
            {
                UnlockAll(factionInfo.Data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID), factionInfo);
                UnlockAll(factionInfo.Data.LockedComponentTemplates.Keys, factionInfo);
                UnlockAll(factionInfo.Data.LockedIndustryTypes.Keys, factionInfo);
                UnlockAll(factionInfo.Data.LockedCargoTypes.Keys, factionInfo);
                UnlockAll(factionInfo.Data.LockedArmor.Keys, factionInfo);
                var lockedTechs = factionInfo.Data.LockedTechs.Keys.ToList();
                UnlockAll(lockedTechs, factionInfo);
                foreach (var id in lockedTechs)
                    factionInfo.Data.IncrementTechLevel(id);
                GroundCombat.GroundTech.LearnAll(factionInfo.Data, game.StartingGameData);
            }

            // Open the techs the faction may research from the start (unlocked, level 0, not researched)
            foreach(var id in colonyBlueprint.StartingResearchable ?? new List<string>())
            {
                factionInfo.Data.Unlock(id);
                if(factionInfo.Data.Techs.TryGetValue(id, out var researchable))
                    researchable.ResearchCost = researchable.TechCostFormula();
            }

            // Unlock the starting items
            foreach(var id in colonyBlueprint.StartingItems ?? new List<string>())
            {
                factionInfo.Data.Unlock(id);

                // Research any tech that is listed
                if(factionInfo.Data.Techs.ContainsKey(id))
                {
                    factionInfo.Data.IncrementTechLevel(id);
                }

                // A material no line makes (waste water) is a good to hold, not a recipe.
                if(factionInfo.Data.CargoGoods.IsMaterial(id) && !string.IsNullOrEmpty(factionInfo.Data.CargoGoods.GetMaterial(id).IndustryTypeID))
                {
                    factionInfo.IndustryDesigns[id] = (IConstructableDesign)factionInfo.Data.CargoGoods[id];
                }
            }

            // Add component designs
            ComponentDesigner.StartResearched = true;
            foreach(var id in colonyBlueprint.ComponentDesigns ?? new List<string>())
            {
                if (!game.StartingGameData.ComponentDesigns.TryGetValue(id, out var componentDesignBlueprint))
                {
                    throw new ModLoadException(new ModLoadError(
                        colonyBlueprint.ModNamespace,
                        colonyBlueprint.JsonFileName,
                        nameof(ColonyBlueprint),
                        colonyBlueprint.UniqueID,
                        nameof(ColonyBlueprint.ComponentDesigns),
                        id));
                }

                ComponentDesignFromJson.Create(faction, factionInfo.Data, componentDesignBlueprint);
            }
            ComponentDesigner.StartResearched = false;

            // Add ship designs
            foreach(var id in colonyBlueprint.ShipDesigns ?? new List<string>())
            {
                if (!game.StartingGameData.ShipDesigns.TryGetValue(id, out var shipDesignBlueprint))
                {
                    throw new ModLoadException(new ModLoadError(
                        colonyBlueprint.ModNamespace,
                        colonyBlueprint.JsonFileName,
                        nameof(ColonyBlueprint),
                        colonyBlueprint.UniqueID,
                        nameof(ColonyBlueprint.ShipDesigns),
                        id));
                }

                ShipDesignFromJson.Create(faction, factionInfo.Data, shipDesignBlueprint);
            }

            var blobs = new List<BaseDataBlob>();

            if (!systemBody.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
            string planetName = nameDB.GetName(faction.Id);
            // Player starts keep the "Planet HQ" name unless the blueprint asks for its own (UseName). A placed faction colony
            // uses the blueprint name.
            string colonyName = (!string.IsNullOrEmpty(colonyBlueprint.OwnerFaction) || colonyBlueprint.UseName) && !string.IsNullOrEmpty(colonyBlueprint.Name)
                ? colonyBlueprint.Name
                : $"{planetName} {DEFAULT_SUFFIX}";
            NameDB name = new NameDB(colonyName);
            name.SetName(faction.Id, name.DefaultName);

            // On the surface; ColonySites.Place below moves it to the colony's own site once it has its id.
            if (!systemBody.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var pos = new Vector3(massVolumeDB.RadiusInM, 0, 0);

            blobs.Add(name);
            blobs.Add(new ColonyInfoDB(species, (long)(colonyBlueprint.StartingPopulation ?? 1000), systemBody));
            blobs.Add(new ColonyBonusesDB());
            blobs.Add(new MiningDB());
            blobs.Add(new ActionQueueDB());
            blobs.Add(new MassVolumeDB());
            blobs.Add(new CargoStorageDB());
            blobs.Add(new PositionDB(pos, systemBody));
            blobs.Add(new TeamsHousedDB());
            blobs.Add(new ComponentInstancesDB()); //installations get added to the componentInstancesDB
            blobs.Add(new InfrastructureDB()); //capacity gets summed from installations as they're added
            blobs.Add(new Pulsar4X.Energy.ColonyPowerDB()); //the grid gets summed from installations as they're added
            blobs.Add(new SensorProfileDB()); //emissions from population and power, SensorProfileTools.SetColonyEmissions

            Entity colonyEntity = Entity.Create();
            colonyEntity.FactionOwnerID = faction.Id;
            systemBody.Manager.AddEntity(colonyEntity, blobs);
            ColonySites.Place(colonyEntity, colonyBlueprint.LatitudeDeg, colonyBlueprint.LongitudeDeg);
            factionInfo.Colonies.Add(colonyEntity);
            factionInfo.HasHeldColony = true;
            factionInfo.IsDormant = false;
            if (!faction.TryGetDataBlob<FactionOwnerDB>(out var factionOwnerDB)) throw new KeyNotFoundException(nameof(FactionOwnerDB));
            factionOwnerDB.SetOwned(colonyEntity);

            // Scenario start, PlacePlayerColonies and PlaceOwnedColonies (exactMineralReadings,
            // the default) grant full L2 crust, including a formal survey mark, the same as
            // CreateColony. Charter founding (exactMineralReadings: false) already granted full
            // readings and marked L2; it still does.
            if (systemBody.TryGetDataBlob<MineralsDB>(out var mineralsDB))
                GeoSurveyLevels.GrantCrustAccess(mineralsDB, systemBody, factionInfo, game, GeoSurveyLevels.CrustLevel);
            if (systemBody.TryGetDataBlob<GeoSurveyableDB>(out var geo))
                GeoSurveyLevels.MarkComplete(geo, faction.Id, GeoSurveyLevels.CrustLevel);

            // Add starting installations
            foreach(var installation in colonyBlueprint.Installations ?? new List<ColonyBlueprint.StartingItemBlueprint>())
            {
                if (!factionInfo.InternalComponentDesigns.TryGetValue(installation.Id, out var design))
                {
                    throw new ModLoadException(new ModLoadError(
                        colonyBlueprint.ModNamespace,
                        colonyBlueprint.JsonFileName,
                        nameof(ColonyBlueprint),
                        colonyBlueprint.UniqueID,
                        "Installations",
                        installation.Id));
                }

                colonyEntity.AddComponent(
                    design,
                    (int)installation.Amount
                );
            }

            // Trained crew waiting for berths (crew plan phase 2).
            if (colonyBlueprint.StartingCrewPool is long crewPool && crewPool > 0)
                ColonyCrewPoolDB.Of(colonyEntity).Add(species.Id, crewPool);

            // Add starting colony cargo
            LoadCargo(colonyEntity, factionInfo.Data, colonyBlueprint.Cargo);
            // The plants were installed before their fuel arrived: recalc so they show as fuelled.
            Pulsar4X.Energy.ColonyPowerProcessor.Recalc(colonyEntity);
            SensorProfileTools.SetColonyEmissions(colonyEntity);
            // A scenario colony's grid batteries start charged, like its fuel runway: an empty bank
            // would make the first daily passes burn extra fuel to fill it. Batteries built later start empty.
            Pulsar4X.Energy.ColonyPowerProcessor.FillBatteries(colonyEntity);
            Pulsar4X.GroundCombat.GroundTraining.FillStartingPool(colonyEntity);

            // Add starting launch queue entries
            if (colonyBlueprint.LaunchQueue != null && colonyEntity.TryGetDataBlob<LaunchComplexDB>(out var launchDB))
            {
                foreach (var entry in colonyBlueprint.LaunchQueue)
                {
                    string shipName = entry.Name ?? NameFactory.GetShipName(game);
                    launchDB.LaunchQueue.Add(new LaunchQueueEntry
                    {
                        DesignId = entry.DesignId,
                        ShipName = shipName
                    });
                }
            }

            // Add a starting scientist
            // TODO: load people from blueprints
            var scientistEntity = CommanderFactory.CreateScientist(faction, colonyEntity);
            if (!colonyEntity.TryGetDataBlob<TeamsHousedDB>(out var teamsHousedDB)) throw new KeyNotFoundException(nameof(TeamsHousedDB));
            teamsHousedDB.AddTeam(scientistEntity);

            // Start colonies fill every empty city-hall chair. An NPC colony also gets its industry and market heads;
            // a player colony gets two unassigned civilians to appoint instead. Already-filled posts are left alone.
            // Colonies founded later in play go through CreateColony and are not filled here.
            SeatStartingPosts(game, faction, startingSystem, colonyEntity, colonyBlueprint.ShouldSeatHeads());

            // Add starting fleets
            foreach(var fleet in colonyBlueprint.Fleets ?? new List<ColonyBlueprint.FleetBlueprint>())
            {
                var fleetEntity = FleetFactory.Create(startingSystem, faction.Id, fleet.Name);
                if (!fleetEntity.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
                fleetDB.SetParent(faction);
                if(fleet.Ships == null) continue;

                foreach(var ship in fleet.Ships)
                {
                    double randomRadian = game.RNG.NextDouble() * Math.PI * 2;
                    var shipEntity = ShipFactory.CreateShip(factionInfo.ShipDesigns[ship.DesignId], faction, systemBody, randomRadian, ship.Name);
                    fleetDB.AddChild(shipEntity);

                    if (!ship.NoCaptain)
                    {
                        var commanderDB = CommanderFactory.CreateShipCaptain(game);
                        commanderDB.CommissionedOn = game.TimePulse.GameGlobalDateTime - TimeSpan.FromDays(365.25 * 10);
                        commanderDB.RankedOn = game.TimePulse.GameGlobalDateTime - TimeSpan.FromDays(365);
                        var commander = CommanderFactory.Create(startingSystem, faction.Id, commanderDB);
                        if (!ship.CaptainAshore)
                        {
                            if (!shipEntity.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
                            shipInfoDB.CommanderID = commander.Id;
                        }
                    }

                    if(fleetDB.FlagShipID < 0)
                        fleetDB.FlagShipID = shipEntity.Id;

                    LoadCargo(shipEntity, factionInfo.Data, ship.Cargo);
                }
            }

            // Cargo is already in the warehouse. A logistics office keeps listing that stock.
            // Priced rows go in first. Offer stock skips a cargo id that already has a policy row.
            if (colonyBlueprint.UniqueID == CeresStart.DepotColonyId)
                WriteDepotPrices(colonyEntity);
            SeedMarketRows(colonyEntity, colonyBlueprint, factionInfo);
            // Multi-faction phase 5: staff start at min(population, required).
            Workforce.Ensure(colonyEntity);
            ColonyNeeds.Ensure(colonyEntity);
            // Its saved layout: a player's colony at founding, another faction's on first use.
            Pulsar4X.Colonies.Layout.ColonyLayouts.Found(colonyEntity);
            // Every market office has a (possibly empty) policy: the player's starts empty (warehouse phase 2, E3).
            if (colonyEntity.HasDataBlob<LogiBaseDB>() && !colonyEntity.HasDataBlob<ColonyMarketPolicyDB>())
                colonyEntity.SetDataBlob(new ColonyMarketPolicyDB());
            if (colonyEntity.HasDataBlob<LogiBaseDB>())
                AgentProcessor.AssignGoal(colonyEntity, new Goal(GoalType.OfferStock) { Name = "Offer stock" });

            return colonyEntity;
        }

        /// <summary>
        /// Places colony blueprints that name a body and no owner. They belong to the player
        /// faction that already started, using that faction's species and unlocked designs.
        /// Call this after the start colony so its StartingItems have opened the libraries.
        /// </summary>
        public static void PlacePlayerColonies(Game game, ModDataStore data, Entity playerFaction, Entity playerSpecies, string? exceptColonyId = null)
        {
            if (!playerFaction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            foreach (var colony in data.Colonies.Values)
            {
                if (!string.IsNullOrEmpty(colony.OwnerFaction) || string.IsNullOrEmpty(colony.Body))
                    continue;
                if (!string.IsNullOrEmpty(exceptColonyId) && colony.UniqueID == exceptColonyId)
                    continue;
                if (!TryFindBody(game, colony.System, colony.Body, out var system, out var body))
                    continue;

                if (!info.KnownSystems.Contains(system.ID))
                    info.KnownSystems.Add(system.ID);

                CreateFromBlueprint(game, playerFaction, playerSpecies, system, body, colony);
            }
        }

        /// <summary>
        /// Places colony blueprints that name an <see cref="ColonyBlueprint.OwnerFaction"/> and a body.
        /// Those are not player start options. The named faction is created if needed, and the stance
        /// string is stored both ways (Friendly or Allied is what makes them a trade partner).
        /// </summary>
        public static void PlaceOwnedColonies(Game game, ModDataStore data, Entity playerFaction, SpeciesBlueprint speciesBlueprint)
        {
            var created = new Dictionary<string, Entity>();
            if (!playerFaction.TryGetDataBlob<FactionInfoDB>(out var playerInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));

            foreach (var colony in data.Colonies.Values)
            {
                if (string.IsNullOrEmpty(colony.OwnerFaction) || string.IsNullOrEmpty(colony.Body))
                    continue;
                if (!TryFindBody(game, colony.System, colony.Body, out var system, out var body))
                    continue;

                if (!created.TryGetValue(colony.OwnerFaction, out var faction))
                {
                    faction = FactionFactory.CreateBasicFaction(
                        game,
                        colony.OwnerFaction,
                        string.IsNullOrEmpty(colony.OwnerAbbreviation) ? colony.OwnerFaction : colony.OwnerAbbreviation,
                        colony.StartingFunds);
                    faction.FactionOwnerID = faction.Id;
                    if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                    factionInfoDB.AutoHires = true;
                    if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                    factionFactionInfoDB.NpcEconomy = colony.NpcEconomy;
                    if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                    factionInfoDB2.TaxPerPersonPerMonth = colony.TaxPerPersonPerMonth;
                    if (Pulsar4X.Factions.Ai.FactionAi.ParseProfile(colony.AiProfile) is { } aiProfile)
                        Pulsar4X.Factions.Ai.FactionAi.Attach(game, faction, aiProfile);
                    created[colony.OwnerFaction] = faction;
                }

                if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                if (!info.KnownSystems.Contains(system.ID))
                    info.KnownSystems.Add(system.ID);

                var species = SpeciesFactory.CreateFromBlueprint(system, speciesBlueprint);
                species.FactionOwnerID = faction.Id;
                info.Species.Add(species);
                SpeciesCargo.Register(info.Data, info.Species);

                // Installation designs look up resources, templates, and tech levels. A placed
                // faction without its own tech list opens every library. A blueprint with
                // TechFromStartingItems (the Earth blocs) gets exactly its StartingItems instead,
                // so it starts at the scenario's tech level, not UnlockAll.
                if (!colony.TechFromStartingItems)
                {
                    UnlockAll(info.Data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID), info);
                    UnlockAll(info.Data.LockedComponentTemplates.Keys, info);
                    UnlockAll(info.Data.LockedIndustryTypes.Keys, info);
                    UnlockAll(info.Data.LockedCargoTypes.Keys, info);
                    UnlockAll(info.Data.LockedArmor.Keys, info);
                    var lockedTechs = info.Data.LockedTechs.Keys.ToList();
                    UnlockAll(lockedTechs, info);
                    foreach (var id in lockedTechs)
                        info.Data.IncrementTechLevel(id);
                    GroundCombat.GroundTech.LearnAll(info.Data, game.StartingGameData);
                }

                CreateFromBlueprint(game, faction, species, system, body, colony);

                if (Enum.TryParse<FactionStance>(colony.Stance, ignoreCase: true, out var stance))
                {
                    playerInfo.Stances[faction.Id] = stance;
                    info.Stances[playerFaction.Id] = stance;
                    FactionStanceRules.SeedFromStance(playerInfo, faction.Id, stance);
                    FactionStanceRules.SeedFromStance(info, playerFaction.Id, stance);
                }
            }

            // Placed factions are Friendly with each other too (blocs, Luna, Ceres), with Trade and
            // Positions seeded both ways, unless data already set a stance between them.
            var placed = created.Values.ToList();
            for (int i = 0; i < placed.Count; i++)
            {
                for (int j = i + 1; j < placed.Count; j++)
                    SeedMutual(placed[i], placed[j], FactionStance.Friendly);
            }
        }

        /// <summary>
        /// A human faction founded after <see cref="PlaceOwnedColonies"/> (a scenario's additional player) gets the
        /// same stances the first player got: each owner faction's blueprint stance, stored and seeded both ways.
        /// </summary>
        public static void SeedOwnedStances(Game game, ModDataStore data, Entity humanFaction)
        {
            var humanInfo = (humanFaction.TryGetDataBlob<FactionInfoDB>(out var humanInfoDb) ? humanInfoDb : throw new KeyNotFoundException(nameof(FactionInfoDB)));
            foreach (var colony in data.Colonies.Values)
            {
                if (string.IsNullOrEmpty(colony.OwnerFaction) || string.IsNullOrEmpty(colony.Body))
                    continue;
                if (!Enum.TryParse<FactionStance>(colony.Stance, ignoreCase: true, out var stance))
                    continue;
                foreach (var faction in game.Factions.Values.OrderBy(f => f.Id))
                {
                    if (faction.Id == humanFaction.Id
                        || !faction.TryGetDataBlob<NameDB>(out var name) || name.DefaultName != colony.OwnerFaction
                        || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                        continue;
                    humanInfo.Stances[faction.Id] = stance;
                    info.Stances[humanFaction.Id] = stance;
                    FactionStanceRules.SeedFromStance(humanInfo, faction.Id, stance);
                    FactionStanceRules.SeedFromStance(info, humanFaction.Id, stance);
                }
            }
        }

        internal static void SeedMutual(Entity a, Entity b, FactionStance stance)
        {
            if (!a.TryGetDataBlob<FactionInfoDB>(out var aInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            if (!b.TryGetDataBlob<FactionInfoDB>(out var bInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            if (aInfo.Stances.ContainsKey(b.Id) || bInfo.Stances.ContainsKey(a.Id))
                return;
            aInfo.Stances[b.Id] = stance;
            bInfo.Stances[a.Id] = stance;
            FactionStanceRules.SeedFromStance(aInfo, b.Id, stance);
            FactionStanceRules.SeedFromStance(bInfo, a.Id, stance);
        }

        static void WriteDepotPrices(Entity colony)
        {
            var policy = colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var existing)
                ? existing
                : new ColonyMarketPolicyDB();
            // Energy economy phase 5: priced from each good's embodied energy.
            var game = colony.Manager?.Game;
            if (game == null
                || !game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return;
            var data = info.Data;
            policy.Rows[CeresStart.FuelId] = Priced(CeresStart.FuelId, CeresStart.FuelAsk(game, data), 0);
            policy.Rows[CeresStart.IronId] = Priced(CeresStart.IronId, CeresStart.IronAsk(game, data), CeresStart.IronBid(game, data));
            policy.Rows[CeresStart.WaterId] = Priced(CeresStart.WaterId, CeresStart.WaterAsk(game, data), 0);
            colony.SetDataBlob(policy);
        }

        /// <summary>
        /// Multi-faction phase 4: a bloc blueprint's <see cref="ColonyBlueprint.Market"/> rows become priced policy rows.
        /// Buy rows hold hold-days x use and bid seed ask x bid factor; Sell rows ask the seed ask. A good the faction
        /// has not unlocked is skipped.
        /// </summary>
        static void SeedMarketRows(Entity colony, ColonyBlueprint blueprint, FactionInfoDB info)
        {
            if (blueprint.Market == null || blueprint.Market.Count == 0)
                return;
            var game = colony.Manager?.Game;
            var policy = colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var existing) ? existing : new ColonyMarketPolicyDB();
            double millions = (blueprint.StartingPopulation ?? 0) / 1_000_000.0;
            foreach (var spec in blueprint.Market)
            {
                if (string.IsNullOrEmpty(spec.CargoId) || !info.Data.CargoGoods.Contains(spec.CargoId))
                    continue;
                decimal ask = Pulsar4X.Energy.EnergyPricing.SeedAsk(game, info, spec.CargoId);
                bool buy = !string.Equals(spec.Role, "Sell", StringComparison.OrdinalIgnoreCase);
                double use = buy ? spec.UsePerDayPerMillion * millions : 0;
                policy.Rows[spec.CargoId] = new MarketPolicyRow
                {
                    CargoId = spec.CargoId,
                    // Phase 7b: a Sell row with a GapPerDay keeps that many days of the faction's own use back from sale.
                    Min = buy || spec.GapPerDay > 0 ? (long)Math.Ceiling(spec.HoldDays * (use + Math.Max(0, spec.GapPerDay))) : 0,
                    Max = spec.Max,
                    Ask = ask,
                    Bid = buy ? Math.Round(ask * (decimal)spec.BidFactor, 2, MidpointRounding.AwayFromZero) : 0,
                    UsePerDay = use,
                    OutputPerDay = buy ? 0 : spec.OutputPerDayPerMillion * millions,
                    OutputPerDayPerMillion = buy ? 0 : spec.OutputPerDayPerMillion,
                    BidFactor = buy ? spec.BidFactor : 0,
                };
            }
            colony.SetDataBlob(policy);
            SeedStockRules(colony, blueprint, info);
        }

        /// <summary>
        /// Warehouse phase 2 (E3): an NPC colony's blueprint Market list becomes admin-set warehouse rules, so the
        /// warehouse and the market agree from day 1. Buy: MarketMin = hold days x use. Sell: MarketMax = Max.
        /// GapPerDay: IndustryMin = hold days x gap. A Sell row with output gets the warehouse admin's sizing
        /// (<see cref="Pulsar4X.Logistics.ManageWarehousePlan"/>): Make = 75 days of output, Sell = 30 days unless the
        /// row sets a Max. The player's colonies get no starter rules.
        /// </summary>
        static void SeedStockRules(Entity colony, ColonyBlueprint blueprint, FactionInfoDB info)
        {
            if (Pulsar4X.Logistics.StockRules.IsPlayerColony(colony) || blueprint.Market == null)
                return;
            double millions = (blueprint.StartingPopulation ?? 0) / 1_000_000.0;
            foreach (var spec in blueprint.Market)
            {
                if (string.IsNullOrEmpty(spec.CargoId) || !info.Data.CargoGoods.Contains(spec.CargoId))
                    continue;
                bool buy = !string.Equals(spec.Role, "Sell", StringComparison.OrdinalIgnoreCase);
                long marketMin = buy ? (long)Math.Ceiling(spec.HoldDays * spec.UsePerDayPerMillion * millions) : 0;
                long industryMin = spec.GapPerDay > 0 ? (long)Math.Ceiling(spec.HoldDays * spec.GapPerDay) : 0;
                long? marketMax = buy ? null : spec.Max;
                double output = buy ? 0 : spec.OutputPerDayPerMillion * millions;
                if (output > 0)
                {
                    // Make up to 75 days of output, sell above 30 (the admin's own sizing), so the bloc sells its output.
                    industryMin = Math.Max(industryMin, (long)Math.Ceiling(output * Pulsar4X.Logistics.ManageWarehousePlan.OutputMakeDays));
                    if (marketMax is not > 0) // the row sets no Max (0)
                        marketMax = (long)Math.Ceiling(output * Pulsar4X.Logistics.ManageWarehousePlan.RunwayDays);
                }
                if (marketMin <= 0 && industryMin <= 0 && marketMax == null)
                    continue;
                if (marketMax is long max && marketMin > max)
                    marketMin = max;
                Pulsar4X.Logistics.StockRules.WriteAdminRule(colony, spec.CargoId,
                    marketMin > 0 ? marketMin : null, industryMin > 0 ? industryMin : null, null, marketMax);
            }
        }

        static MarketPolicyRow Priced(string cargoId, decimal ask, decimal bid) => new()
        {
            CargoId = cargoId,
            Ask = ask,
            Bid = bid,
        };

        /// <summary>
        /// Fills every empty start post on a blueprint colony: city-hall chairs, and with <paramref name="seatHeads"/> the
        /// industry seat and the market seat where a Colony Admin has them. One distinct generated civilian per post, same
        /// creation path as the old starting admin (portrait included). Without <paramref name="seatHeads"/> the two civilians are made but left
        /// unassigned, so the player has someone to appoint on day one (the recruit pool is empty until the first
        /// population pass). Already-filled posts are left alone. Not used by <see cref="CreateColony"/>.
        /// </summary>
        static void SeatStartingPosts(Game game, Entity faction, StarSystem system, Entity colony, bool seatHeads)
        {
            if (colony.TryGetDataBlob<AdminSpaceDB>(out var adminSpace))
            {
                foreach (var seat in adminSpace.CommanderSeats)
                {
                    if (seat.CommanderID >= 0)
                        continue;
                    var admin = CreateStartingCivilian(game, faction, system);
                    if (!admin.TryGetDataBlob<CommanderDB>(out var db)) throw new KeyNotFoundException(nameof(CommanderDB));
                    seat.CommanderID = admin.Id;
                    seat.Commander = db;
                    db.AssignedTo = colony.Id;
                }
            }

            if (!seatHeads)
            {
                CreateStartingCivilian(game, faction, system);
                CreateStartingCivilian(game, faction, system);
                return;
            }
            DateTime now = game.TimePulse.GameGlobalDateTime;
            if (OfficerSeatsDB.ActiveSeat(colony, OfficerSeatRole.Industry) != null && !IndustrySeat.HasHead(colony))
                IndustrySeat.Seat(colony, CreateStartingCivilian(game, faction, system), now);
            if (OfficerSeatsDB.ActiveSeat(colony, OfficerSeatRole.Market) != null && !MarketSeat.HasHead(colony))
                MarketSeat.Seat(colony, CreateStartingCivilian(game, faction, system), now);
        }

        static Entity CreateStartingCivilian(Game game, Entity faction, StarSystem system)
        {
            // A new NPC faction (a chartered company) takes a dismissed administrator from the free-agent pool first.
            if (faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo) && factionInfo.AutoHires
                && FreeAgentPool.ClaimForNewFaction(game, faction, DataStructures.CommanderTypes.Civilian, factionInfo.SponsorFactionId) is { } freeAgent)
                return freeAgent;
            var adminDB = CommanderFactory.CreateAdmin(game);
            adminDB.CommissionedOn = game.TimePulse.GameGlobalDateTime - TimeSpan.FromDays(365.25 * 10);
            adminDB.RankedOn = game.TimePulse.GameGlobalDateTime - TimeSpan.FromDays(365);
            return CommanderFactory.Create(system, faction.Id, adminDB);
        }

        static void UnlockAll(IEnumerable<string> ids, FactionInfoDB info)
        {
            foreach (var id in ids.ToList())
                info.Data.Unlock(id);
        }

        static bool TryFindBody(Game game, string? systemId, string bodyName, out StarSystem system, out Entity body)
        {
            IEnumerable<StarSystem> systems = string.IsNullOrEmpty(systemId)
                ? game.Systems
                : game.Systems.Where(s => s.ID == systemId);

            foreach (var candidate in systems)
            {
                if (NameLookup.TryGetFirstEntityWithName(candidate, bodyName, out var found))
                {
                    system = candidate;
                    body = found;
                    return true;
                }
            }

            system = null!;
            body = null!;
            return false;
        }

        /// <summary>
        /// Creates a new colony with zero population unless specified.
        /// </summary>
        public static Entity CreateColony(Entity factionEntity, Entity speciesEntity, Entity planetEntity, long initialPopulation = 0)
        {
            var blobs = new List<BaseDataBlob>();

            if (!planetEntity.TryGetDataBlob<NameDB>(out var planetEntityNameDB)) throw new KeyNotFoundException(nameof(NameDB));
            string planetName = planetEntityNameDB.GetName(factionEntity.Id);
            NameDB name = new NameDB(planetName + " Colony"); // TODO: Review default name.
            name.SetName(factionEntity.Id, name.DefaultName);

            // On the surface; ColonySites.Place below moves it to a site of its own once it has its id.
            if (!planetEntity.TryGetDataBlob<MassVolumeDB>(out var planetEntityMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var pos = new Vector3(planetEntityMassVolumeDB.RadiusInM, 0, 0);

            blobs.Add(name);
            blobs.Add(new ColonyInfoDB(speciesEntity, initialPopulation, planetEntity));
            blobs.Add(new ColonyBonusesDB());
            blobs.Add(new MiningDB());
            blobs.Add(new ActionQueueDB());
            blobs.Add(new MassVolumeDB());
            blobs.Add(new CargoStorageDB());
            blobs.Add(new PositionDB(pos, planetEntity));
            blobs.Add(new TeamsHousedDB());
            blobs.Add(new ComponentInstancesDB()); //installations get added to the componentInstancesDB
            blobs.Add(new InfrastructureDB()); //capacity gets summed from installations as they're added
            blobs.Add(new Pulsar4X.Energy.ColonyPowerDB()); //the grid gets summed from installations as they're added
            blobs.Add(new SensorProfileDB()); //emissions from population and power, SensorProfileTools.SetColonyEmissions

            Entity colonyEntity = Entity.Create();
            colonyEntity.FactionOwnerID = factionEntity.Id;
            planetEntity.Manager.AddEntity(colonyEntity, blobs);
            ColonySites.Place(colonyEntity, null, null);
            if (!factionEntity.TryGetDataBlob<FactionInfoDB>(out var factionInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            factionInfo.Colonies.Add(colonyEntity);
            factionInfo.HasHeldColony = true;
            factionInfo.IsDormant = false;
            if (!factionEntity.TryGetDataBlob<FactionOwnerDB>(out var factionEntityFactionOwnerDB)) throw new KeyNotFoundException(nameof(FactionOwnerDB));
            factionEntityFactionOwnerDB.SetOwned(colonyEntity);

            // Founding is L2 crust knowledge: full (exact) readings, the same as a completed ship survey.
            // Earth's start colonies go through CreateFromBlueprint and also keep full amounts.
            if (planetEntity.TryGetDataBlob<MineralsDB>(out var mineralsDB))
            {
                mineralsDB.GrantFactionAccess(factionInfo.FactionMask);
                // As a crust survey does (GeoSurveyLevels.GrantCrustAccess): spice here puts Spice Harvesting on the tree.
                if (planetEntity.Manager?.Game != null)
                    Spice.RevealTech(mineralsDB, factionInfo, planetEntity.Manager.Game);
            }
            if (planetEntity.TryGetDataBlob<GeoSurveyableDB>(out var geo))
                GeoSurveyLevels.MarkComplete(geo, factionEntity.Id, GeoSurveyLevels.CrustLevel);

            // Sum the grid once now: a colony with people and no installations still has life support.
            Pulsar4X.Energy.ColonyPowerProcessor.Recalc(colonyEntity);
            SensorProfileTools.SetColonyEmissions(colonyEntity);
            Workforce.Ensure(colonyEntity);
            ColonyNeeds.Ensure(colonyEntity);
            // Its saved layout: a player's colony at founding, another faction's on first use.
            Pulsar4X.Colonies.Layout.ColonyLayouts.Found(colonyEntity);

            return colonyEntity;
        }

        private static void LoadCargo(Entity target, FactionDataStore factionDataStore, List<ColonyBlueprint.StartingItemBlueprint>? cargo)
        {
            if(cargo == null) return;

            foreach(var item in cargo)
            {
                var type = item.Type ?? "byMass";

                switch(type)
                {
                    case "byVolume":
                        CargoTransferProcessor.AddRemoveCargoVolume(target, factionDataStore.CargoGoods[item.Id], item.Amount);
                        break;
                    case "byCount":
                        CargoTransferProcessor.AddStartingCount(target, factionDataStore.CargoGoods[item.Id], (int)item.Amount);
                        break;
                    default:
                        CargoTransferProcessor.AddRemoveCargoMass(target, factionDataStore.CargoGoods[item.Id], item.Amount);
                        break;
                }
            }
        }
    }
}