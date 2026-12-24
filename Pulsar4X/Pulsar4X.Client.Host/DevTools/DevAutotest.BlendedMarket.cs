using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.Messaging;
using Pulsar4X.Storage;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the blended-goods shots (<see cref="BlendedMarketScript"/>).</summary>
        public const string BlendedMarketFlag = "--dev-autotest-blended-market";

        static bool BlendedMarketFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, BlendedMarketFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Industry-water slice 3 shots, in the Warp Tech quickstart. Every other logistics office in Sol is given blended
        /// scrap, food and luxury goods with made-up mixes and a sell listing; the player's Earth colony gets its own piles.
        /// Then the Market panel with every grade folded out, with Scrap (grade buckets, assayed lots, an appraisal), with Food and with Luxury Goods, and
        /// the Stock panel with the blended rows' badges and the scrap breakdown pinned open.
        /// </summary>
        IEnumerable<int> BlendedMarketScript()
        {
            _window.Maximize();
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {ColonyScenario}; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));
            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var system = game.Systems.Single(s => s.ID == activation.SystemId);

            var colonies = system.GetAllEntitiesWithDataBlob<ColonyInfoDB>().ToList();
            var home = colonies.FirstOrDefault(c => c.FactionOwnerID == faction.Id && c.HasDataBlob<LogiBaseDB>()
                && c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo) && NameOf(colonyInfo.PlanetEntity) == "Earth") ?? throw new InvalidOperationException("no player Earth office");
            BlendedMarketSeed(game, info, home, colonies);
            // Re-sends the whole system to the client, as a reveal does, so the seeded piles and listings show.
            game.Messages.Publish(Message.Create(MessageTypes.StarSystemRevealed, home.Id, system.ManagerID, faction.Id));
            yield return 30;
            _state.SetActiveSystem(activation.SystemId, refresh: true);
            yield return 30;

            var marketPanel = MarketPanel.GetInstance();
            foreach (var id in new[] { BlendMath.ScrapId, BlendMath.FoodId, BlendMath.LuxuryId })
                marketPanel.AutotestShowGrades(id);
            marketPanel.Open(home.Id);
            DockLayout.Wide = true;
            yield return 30;
            Shot("market-grades");
            yield return 4;
            marketPanel.Open(home.Id, BlendMath.ScrapId);
            yield return 30;
            Shot("market-scrap-wide");
            yield return 4;
            DockLayout.Wide = false;

            var market = _state.GameClient?.Galaxy.GetSystem(activation.SystemId)?.GetEntity(home.Id)?.GetView<BlendedMarketView>();
            Log($"Hybrid market at {NameOf(home)}: {market?.Lots.Count ?? 0} lots, own blends {market?.Own.Count ?? 0}");
            foreach (var lot in market?.Lots ?? Array.Empty<BlendLotView>())
                Log(FormattableString.Invariant($"  {lot.Blend.CargoId} at {lot.SellerName}: {lot.Units} u, {lot.Blend.Grade}, ask {lot.Ask}, melt {lot.Blend.MeltPerUnit:0.###}, value {lot.Blend.ValuePerUnit:0.##}"));

            foreach (var (cargoId, tag) in new[] { (BlendMath.ScrapId, "market-scrap"), (BlendMath.FoodId, "market-food"), (BlendMath.LuxuryId, "market-luxuries") })
            {
                marketPanel.Open(home.Id, cargoId);
                yield return 30;
                Shot(tag);
                yield return 4;
            }

            foreach (var id in new[] { BlendMath.ScrapId, BlendMath.FoodId })
                BlendUi.Pin(home.Id + ":" + id);
            marketPanel.SetActive(false);
            var stock = StockPanel.GetInstance();
            stock.Open(home.Id);
            DockLayout.Wide = true;
            foreach (var (search, tag) in new[] { ("Scrap", "warehouse-scrap"), ("Food", "warehouse-food") })
            {
                stock.AutotestSearch(search);
                yield return 30;
                Shot(tag);
                yield return 4;
            }
            stock.AutotestSearch("");
            stock.OpenGood(home.Id, BlendMath.FoodId);
            yield return 30;
            Shot("stock-food-page");
            yield return 4;
            DockLayout.Wide = false;
        }

        /// <summary>The made-up lots: each other office in Sol sells one pile of each blended good it is given.</summary>
        static void BlendedMarketSeed(Game game, FactionInfoDB info, Entity home, List<Entity> colonies)
        {
            ICargoable Good(string id) => info.Data.CargoGoods.GetAny(id) ?? throw new InvalidOperationException("no good " + id);
            // Scrap constituents are cargo ids (an unknown one is dropped); food and luxury entries are origin tags.
            Dictionary<string, double> Mix(params (string Id, double Share)[] parts)
                => parts.Where(p => p.Id == BlendMath.Other || info.Data.CargoGoods.GetAny(p.Id) != null).ToDictionary(p => p.Id, p => p.Share);
            Dictionary<string, double> Tags(params (string Id, double Share)[] parts) => parts.ToDictionary(p => p.Id, p => p.Share);

            var scrapMixes = new[]
            {
                Mix(("stainless-steel", 0.31), ("titanium", 0.28), ("electronics", 0.19), ("aluminium", 0.09), ("copper", 0.08), ("carbon-fibre", 0.05)),
                Mix(("stainless-steel", 0.58), ("iron", 0.22), ("aluminium", 0.12), ("copper", 0.05), (BlendMath.Other, 0.03)),
                Mix(("electronics", 0.41), ("rare-earth-elements", 0.09), ("plastic", 0.2), ("copper", 0.15), ("aluminium", 0.15)),
                Mix(("stainless-steel", 0.62), ("aluminium", 0.18), ("copper", 0.1), ("plastic", 0.1)),
                Mix(("titanium", 0.24), ("electronics", 0.21), ("stainless-steel", 0.3), ("aluminium", 0.15), ("copper", 0.1)),
            };
            var foodMixes = new[]
            {
                Tags(("Staple Rations", 1.0)),
                Tags(("Earth Harvest", 0.52), ("Luna Concord Hydroponics", 0.24), ("Staple Rations", 0.24)),
                Tags(("Earth Harvest", 0.26), ("Mars Hydroponics", 0.22), ("Luna Concord Hydroponics", 0.2), ("Americas Compact Harvest", 0.18), ("Staple Rations", 0.14)),
            };
            var luxuryMixes = new[]
            {
                Tags(("Earth Crafts", 1.0)),
                Tags(("Luna Crafts", 0.7), ("Earth Crafts", 0.3)),
                Tags(("Mars Spice Delicacies", 0.8), ("Mars Crafts", 0.2)),
                Tags(("Ceres Crafts", 1.0)),
            };
            // Asks against each pile's worth, so lots show a spread of discounts and premiums.
            double[] scrapVsMelt = { 0.84, 0.89, 0.93, 0.92, 1.06 };
            decimal[] foodAsk = { 0.8m, 1.3m, 2.1m };
            double[] luxuryVsBase = { 0.95, 1.5, 2.6, 1.7 };
            decimal luxuryBase = Pulsar4X.Energy.EnergyPricing.SeedAsk(game, info, BlendMath.LuxuryId);

            var scrap = Good(BlendMath.ScrapId);
            var food = Good(BlendMath.FoodId);
            var luxury = Good(BlendMath.LuxuryId);
            int i = 0;
            foreach (var office in colonies.Where(c => c != home && c.HasDataBlob<LogiBaseDB>() && c.HasDataBlob<CargoStorageDB>()).OrderBy(c => c.Id))
            {
                if (!office.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                if (!office.TryGetDataBlob<LogiBaseDB>(out var book)) throw new KeyNotFoundException(nameof(LogiBaseDB));
                void Offer(ICargoable good, Dictionary<string, double> mix, long units, decimal ask)
                {
                    Blends.Add(store, good, units, null);
                    Blends.Set(store, good, mix);
                    book.Listings[good.UniqueID] = new MarketListing { CargoId = good.UniqueID, SellQuantity = store.GetUnitsStored(good, false), Ask = ask };
                }
                var scrapMix = scrapMixes[i % scrapMixes.Length];
                decimal melt = Pulsar4X.Industry.ScrapRecycling.MeltPrice(game, info, scrapMix, Pulsar4X.Industry.ScrapRecycling.MarketYield);
                Offer(scrap, scrapMix, 40_000 + 90_000L * (i % 3), Math.Round(melt * (decimal)scrapVsMelt[i % scrapVsMelt.Length], 2));
                if (i < 6)
                    Offer(food, foodMixes[i % foodMixes.Length], 300_000 + 200_000L * (i % 4), foodAsk[i % foodAsk.Length]);
                if (i % 2 == 0 || i < 4)
                    Offer(luxury, luxuryMixes[i % luxuryMixes.Length], 2_000 + 3_000L * (i % 3), Math.Round(luxuryBase * (decimal)luxuryVsBase[i % luxuryVsBase.Length], 2));
                i++;
            }

            // The player's own piles: scrap from salvage, a mixed pantry and some local luxuries, each listed so the goods
            // list opens into grades.
            if (!home.TryGetDataBlob<CargoStorageDB>(out var own)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            if (!home.TryGetDataBlob<LogiBaseDB>(out var ownBook)) throw new KeyNotFoundException(nameof(LogiBaseDB));
            Blends.Add(own, scrap, 1_420_000 - own.GetUnitsStored(scrap, false), null);
            Blends.Set(own, scrap, Mix(("stainless-steel", 0.46), ("titanium", 0.19), ("electronics", 0.14), ("aluminium", 0.09), ("copper", 0.07), ("carbon-fibre", 0.05)));
            Blends.Add(own, food, 860_000 - own.GetUnitsStored(food, false), null);
            Blends.Set(own, food, Tags(("Earth Harvest", 0.44), ("Luna Concord Hydroponics", 0.27), ("Mars Hydroponics", 0.21), ("Staple Rations", 0.08)));
            Blends.Set(own, luxury, Tags(("Earth Crafts", 0.46), ("Luna Crafts", 0.33), ("Ceres Crafts", 0.15), ("Mars Spice Delicacies", 0.06)));
            foreach (var good in new[] { scrap, food, luxury })
                if (!ownBook.Listings.ContainsKey(good.UniqueID))
                    ownBook.Listings[good.UniqueID] = new MarketListing { CargoId = good.UniqueID, BuyQuantity = 1000, Bid = 0.1m };
        }
    }
}
