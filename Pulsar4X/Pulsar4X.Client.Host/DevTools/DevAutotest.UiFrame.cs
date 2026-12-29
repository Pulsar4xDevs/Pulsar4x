using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Comms;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the function-first UI frame on Early Tech (<see cref="UiFrameScript"/>).</summary>
        public const string UiFrameFlag = "--dev-autotest-ui-frame";

        static bool UiFrameFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, UiFrameFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The function-first UI (docs/plans/ui-function-first.md) on Early Tech, with screenshots: the Production panel beside the
        /// map and wide over it, with the game log docked along the bottom.
        /// </summary>
        IEnumerable<int> UiFrameScript()
        {
            _window.Maximize();
            yield return 30;
            // The title screen, before any game.
            MainMenuItems.GetInstance().SetActive(true);
            yield return 30;
            Shot("00-menu-title");
            yield return 3;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            // The settings file can be written during the run, so the player's choice is put back at the end.
            bool showTutorial = _state.GameSettings.ShowTutorial;
            _state.GameSettings.ShowTutorial = false;
            Log("Starting Pulsar4x.Scenario.EarlyTech");
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.EarlyTech", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);

            // The status strip: across the whole top, with a colony selected so the breadcrumb has a path.
            {
                var g0 = _state.GameClient?.Galaxy;
                var hq = g0?.KnownSystems.Select(k => (k.SystemId, System: g0.GetSystem(k.SystemId))).Where(x => x.System != null)
                    .SelectMany(x => x.System!.Entities.Select(e => (x.SystemId, Entity: e)))
                    .FirstOrDefault(x => x.Entity.Relation == Pulsar4X.Api.OwnerRelation.Owned && x.Entity.Kind == Pulsar4X.Api.BodyKind.Colony);
                if (hq?.Entity != null)
                    Navigation.Focus(hq.Value.Entity.Id, hq.Value.SystemId);
                yield return 30;
                Shot("00-strip");
                yield return 3;
                TutorialHighlight.SetTargets("ui-frame", "strip-alerts");
                foreach (int wait in Fixes1217Click("strip-alerts"))
                    yield return wait;
                TutorialHighlight.SetTargets(null, null);
                yield return 20;
                Shot("00b-strip-alerts");
                yield return 3;
                // The first click outside closes the alerts list, the second opens the step settings.
                for (int i = 0; i < 2; i++)
                {
                    TutorialHighlight.SetTargets("ui-frame", "strip-steps");
                    foreach (int wait in Fixes1217Click("strip-steps"))
                        yield return wait;
                }
                TutorialHighlight.SetTargets(null, null);
                yield return 20;
                Shot("00c-strip-steps");
                yield return 3;
                ImGuiNET.ImGui.GetIO().AddKeyEvent(ImGuiNET.ImGuiKey.Escape, true);
                yield return 2;
                ImGuiNET.ImGui.GetIO().AddKeyEvent(ImGuiNET.ImGuiKey.Escape, false);
                yield return 10;
                MainMenuItems.GetInstance().SetActive(false);
                TimeControl.GetInstance().PausePlayPressed();
                yield return 90;
                Shot("00d-strip-running");
                yield return 3;
                TimeControl.GetInstance().PausePlayPressed();
                yield return 30;
                // The game menu over the game.
                MainMenuItems.GetInstance().SetActive(true);
                yield return 20;
                Shot("00e-menu-ingame");
                yield return 3;
                MainMenuItems.GetInstance().SetActive(false);
                yield return 10;
            }

            ProductionPanel.GetInstance().Open(null, null);
            yield return 30;
            Shot("01-production");
            yield return 3;

            DockLayout.Wide = true;
            yield return 30;
            Shot("02-production-wide");
            yield return 3;
            DockLayout.Wide = false;

            // A job whose input Earth does not hold, so the Short of column has something to show.
            var galaxy = _state.GameClient?.Galaxy;
            var colony = galaxy?.KnownSystems.Select(k => galaxy.GetSystem(k.SystemId)).Where(x => x != null)
                .SelectMany(x => x!.Entities).FirstOrDefault(e => e.Relation == Pulsar4X.Api.OwnerRelation.Owned && e.GetView<Pulsar4X.Api.IndustryView>() != null);
            var line = colony?.GetView<Pulsar4X.Api.IndustryView>()?.ProductionLines
                .FirstOrDefault(l => l.Constructibles.Any(d => d.DesignId == TutorialDirector.TutorialFacilityId));
            if (colony != null && line != null)
            {
                _state.GameClient!.SubmitCommandAsync(new Pulsar4X.Api.QueueIndustryJobCommand(
                    colony.Id, line.Id, TutorialDirector.TutorialFacilityId, 2, false, false));
                Log($"Queued 2 {TutorialDirector.TutorialFacilityId} on {line.Name}");
            }
            yield return 60;
            Shot("03-production-short");
            yield return 3;

            // The add-job page with a design picked.
            if (colony != null && line != null)
            {
                string facility = TutorialDirector.TutorialFacilityId;
                TutorialHighlight.SetTargets("ui-frame", $"production-new-job:{line.Id} > production-design:{facility} > production-queue:{facility}");
                foreach (var prefix in new[] { "production-new-job", "production-design:" })
                    foreach (int wait in Fixes1217Click(prefix))
                        yield return wait;
                TutorialHighlight.SetTargets(null, null);
                yield return 20;
                Shot("03b-production-composer");
                yield return 3;
                var job = galaxy?.KnownSystems.Select(k => galaxy.GetSystem(k.SystemId)).Where(x => x != null).SelectMany(x => x!.Entities)
                    .FirstOrDefault(e => e.Id == colony.Id)?.GetView<Pulsar4X.Api.IndustryView>()?.ProductionLines
                    .FirstOrDefault(l => l.Id == line.Id)?.Jobs.FirstOrDefault();
                // Each page from the lines: a job, the schedule, the facilities, a yard's refit with a ship and a design picked,
                // a facility upgrade, and the installation queue. Every click path starts back at the lines.
                var industry = galaxy?.KnownSystems.Select(k => galaxy.GetSystem(k.SystemId)).Where(x => x != null).SelectMany(x => x!.Entities)
                    .FirstOrDefault(e => e.Id == colony.Id)?.GetView<Pulsar4X.Api.IndustryView>();
                // Back to the lines: the Lines tab, or on a page under it the crumb.
                string home = "prod-view:Lines";
                var clicks = new List<(string Targets, string Shot)>
                {
                    ($"{home} > production-job:{job?.JobId}", "03c-production-job"),
                    ($"{home} > prod-view:Schedule", "03d-production-schedule"),
                    ($"{home} > production-facilities:{colony.Id}", "03h-production-facilities"),
                };
                var yard = industry?.ProductionLines.FirstOrDefault(l => l.IsShipyard && l.RefitPointsPerDay > 0);
                if (yard != null)
                {
                    string refit = $"{home} > production-refit:{yard.Id}";
                    if (yard.RefitShips.FirstOrDefault() is { } ship)
                        refit += $" > production-refit-ship:{ship.EntityId}";
                    if (yard.RefitTargets.FirstOrDefault(t => !t.IsObsolete) is { } target)
                        refit += $" > production-refit-target:{target.DesignId}";
                    clicks.Add((refit, "03e-production-refit"));
                }
                if (industry?.ProductionLines.FirstOrDefault(l => l.UpgradeTargets.Any(t => !t.IsObsolete)) is { } upgradable)
                    clicks.Add(($"{home} > production-upgrade-open:{upgradable.Id} > production-upgrade:"
                                + upgradable.UpgradeTargets.First(t => !t.IsObsolete).DesignId, "03f-production-upgrade"));
                else
                    Log("no line here has an upgrade to show");
                clicks.Add(($"{home} > production-installations:{colony.Id}", "03g-production-installations"));
                foreach (var (targets, shot) in clicks)
                {
                    foreach (var target in targets.Split(" > "))
                    {
                        TutorialHighlight.SetTargets(null, null);
                        TutorialHighlight.SetTargets("ui-frame", target);
                        foreach (int wait in Fixes1217Click(target))
                            yield return wait;
                        yield return 5;
                    }
                    TutorialHighlight.SetTargets(null, null);
                    yield return 20;
                    Shot(shot);
                    yield return 3;
                }
            }

            LaunchPanel.GetInstance().Open(colony?.Id);
            yield return 30;
            Shot("03i-launch");
            yield return 3;
            LaunchPanel.GetInstance().SetActive(false);
            ProductionPanel.GetInstance().Open(null, null);

            GameLogWindow.GetInstance().SetActive(true);
            yield return 30;
            Shot("04-production-with-log");
            yield return 3;
            GameLogWindow.GetInstance().SetActive(false);
            ProductionPanel.GetInstance().SetActive(false);

            // The detail pane on the colony, on its planet, and on a ship of the player's.
            if (colony != null)
            {
                string systemId = galaxy!.KnownSystems.First(k => galaxy.GetSystem(k.SystemId)?.GetEntity(colony.Id) != null).SystemId;
                Navigation.Focus(colony.Id, systemId);
                yield return 40;
                Shot("05-detail-colony");
                yield return 3;
                if (colony.GetView<Pulsar4X.Api.ColonyView>()?.PlanetEntityId is { } planet)
                {
                    Navigation.Focus(planet, systemId);
                    yield return 40;
                    Shot("06-detail-planet");
                    yield return 3;
                }
                var ship = galaxy.GetSystem(systemId)?.Entities.FirstOrDefault(e => e.Kind == Pulsar4X.Api.BodyKind.Ship && e.Relation == Pulsar4X.Api.OwnerRelation.Owned);
                if (ship != null)
                {
                    Navigation.Focus(ship.Id, systemId);
                    yield return 40;
                    Shot("07-detail-ship");
                    yield return 3;
                }
            }

            // The fleet window on that ship's orders, beside the map and wide.
            var ownShip = galaxy?.Fleets.SelectMany(f => f.Ships).FirstOrDefault();
            if (ownShip != null)
            {
                FleetWindow.GetInstance().ShowOrders(ownShip.Id);
                yield return 40;
                Shot("08-fleets-orders");
                yield return 3;
                DockLayout.Wide = true;
                yield return 30;
                Shot("09-fleets-orders-wide");
                yield return 3;
                DockLayout.Wide = false;
                FleetWindow.GetInstance().ShowSummary(ownShip.Id);
                yield return 30;
                Shot("10-fleets-summary");
                yield return 3;
                FleetWindow.GetInstance().ShowSummary(null, galaxy!.Fleets[0].Id);
                yield return 30;
                Shot("10b-fleet-summary");
                yield return 3;
                FleetWindow.GetInstance().ShowSummary(ownShip.Id);
                yield return 5;
                FleetWindow.GetInstance().OpenQuickMoveTo();
                yield return 20;
                Shot("10c-fleet-move-to");
                yield return 3;
                ImGuiNET.ImGui.CloseCurrentPopup();
                FleetWindow.GetInstance().ShowOrders(ownShip.Id);
                yield return 3;

                var shipSystem = galaxy!.KnownSystems.FirstOrDefault(k => galaxy.GetSystem(k.SystemId)?.GetEntity(ownShip.Id) != null)?.SystemId;
                var shipEntity = shipSystem == null ? null : galaxy.GetSystem(shipSystem)?.GetEntity(ownShip.Id);
                if (shipEntity != null)
                {
                    var state = new EntityState(shipEntity, shipSystem!);
                    var planner = NavWindow.GetInstance(state);
                    planner.SetActive(true);
                    yield return 30;
                    Shot("11-burn-planner");
                    yield return 3;
                    planner.SetActive(false);
                    var burn = ChangeCurrentOrbitWindow.GetInstance(state);
                    burn.SetActive(true);
                    yield return 30;
                    Shot("12-burn-now");
                    yield return 3;
                    burn.SetActive(false);
                }
            }

            FleetWindow.GetInstance().SetActive(false);
            // Two rules so the table has states to show: iron to make past what is held, water to buy and sell.
            if (colony != null)
            {
                _state.GameClient!.SubmitCommandAsync(WarehouseRangeUi.Command(colony.Id, "iron", new WarehouseBounds(null, 600_000, null, null)));
                _state.GameClient!.SubmitCommandAsync(WarehouseRangeUi.Command(colony.Id, "water", new WarehouseBounds(30_000, null, null, 50_000)));
            }
            StockPanel.GetInstance().Open(colony?.Id);
            yield return 60;
            Shot("13-stock");
            yield return 3;
            DockLayout.Wide = true;
            yield return 30;
            Shot("13b-stock-wide");
            yield return 3;
            DockLayout.Wide = false;
            if (colony?.GetView<Pulsar4X.Api.CargoStorageView>() is { } colonyCargo)
            {
                // One good's page: iron when it is held, else the first good with a rule, else the first held.
                var items = colonyCargo.Stores.SelectMany(st => st.Items).ToList();
                string? cargoId = items.FirstOrDefault(i => i.CargoId == "iron")?.CargoId
                    ?? colonyCargo.StockRules.FirstOrDefault()?.CargoId ?? items.FirstOrDefault()?.CargoId;
                if (cargoId != null)
                {
                    StockPanel.GetInstance().OpenGood(colony.Id, cargoId);
                    yield return 30;
                    Shot("13c-stock-good");
                    yield return 3;
                    // Drag the Make tag left (no heads are seated in Early Tech) and check the rule changed.
                    string RuleNow() => colony.Id is var cid && galaxy!.KnownSystems.Select(k => galaxy.GetSystem(k.SystemId)?.GetEntity(cid))
                        .FirstOrDefault(e => e != null)?.GetView<Pulsar4X.Api.CargoStorageView>()?.StockRules
                        .FirstOrDefault(r => r.CargoId == cargoId) is { } rule ? StockPanel.RuleText(rule) : "no rule";
                    Log($"Slider drag: {cargoId} rule before: {RuleNow()}");
                    yield return 5;
                    if (Interface.Widgets.WarehouseRangeSlider.MakeTagCentres.TryGetValue(cargoId, out var at))
                    {
                        var io = ImGuiNET.ImGui.GetIO();
                        io.AddMousePosEvent(at.X, at.Y);
                        yield return 2;
                        io.AddMouseButtonEvent(0, true);
                        yield return 2;
                        for (int step = 1; step <= 10; step++)
                        {
                            io.AddMousePosEvent(at.X - step * 20, at.Y);
                            yield return 1;
                        }
                        io.AddMouseButtonEvent(0, false);
                        yield return 40;
                        Log($"Slider drag: {cargoId} rule after: {RuleNow()}");
                        Shot("13f-stock-good-dragged");
                        yield return 3;
                    }
                    else
                        Log("Slider drag: no Make tag drawn");
                }
            }
            StockPanel.GetInstance().OpenHauls();
            yield return 30;
            Shot("13d-stock-hauls");
            yield return 3;
            var cargoShip = galaxy?.KnownSystems.Select(k => galaxy.GetSystem(k.SystemId)).Where(x => x != null).SelectMany(x => x!.Entities)
                .FirstOrDefault(e => e.Relation == Pulsar4X.Api.OwnerRelation.Owned && e.Kind == Pulsar4X.Api.BodyKind.Ship
                    && e.GetView<Pulsar4X.Api.CargoStorageView>() is { Stores.Count: > 0 });
            if (cargoShip != null)
            {
                StockPanel.GetInstance().Open(cargoShip.Id);
                yield return 30;
                Shot("13e-stock-ship");
                yield return 3;
            }
            if (colony != null)
            {
                _state.GameClient!.SubmitCommandAsync(new Pulsar4X.Api.ClearStockRuleCommand(colony.Id, "iron"));
                _state.GameClient!.SubmitCommandAsync(new Pulsar4X.Api.ClearStockRuleCommand(colony.Id, "water"));
            }
            StockPanel.GetInstance().Open(colony?.Id);
            // A listing of iron at the home office, so the table and the editor have one to show (removed after).
            if (colony != null)
                _state.GameClient!.SubmitCommandAsync(new Pulsar4X.Api.SetMarketListingCommand(colony.Id, "iron", 20_000, 2.5m, 5_000, 1.8m, 100_000));
            MarketPanel.GetInstance().Open(colony?.Id);
            yield return 60;
            Shot("14-market");
            yield return 3;
            if (colony != null)
            {
                MarketPanel.GetInstance().Open(colony.Id, "iron");
                yield return 30;
                Shot("14b-market-good");
                yield return 3;
                MarketPanel.GetInstance().Open(colony.Id, "water");
                yield return 30;
                Shot("14c-market-unlisted");
                yield return 3;
            }
            // Another faction's office, on its first good for sale.
            var foreignOffice = galaxy?.KnownSystems.Select(k => galaxy.GetSystem(k.SystemId)).Where(x => x != null).SelectMany(x => x!.Entities)
                .FirstOrDefault(e => e.Relation != Pulsar4X.Api.OwnerRelation.Owned && e.Kind == Pulsar4X.Api.BodyKind.Colony
                    && e.GetView<Pulsar4X.Api.MarketView>() is { Goods.Count: > 0 });
            if (foreignOffice != null)
            {
                MarketPanel.GetInstance().Open(foreignOffice.Id);
                yield return 30;
                Shot("14d-market-foreign");
                yield return 3;
                var forSale = foreignOffice.GetView<Pulsar4X.Api.MarketView>()!.Goods.FirstOrDefault(g => g.SellQuantity > 0 && !g.Relocation)
                    ?? foreignOffice.GetView<Pulsar4X.Api.MarketView>()!.Goods[0];
                MarketPanel.GetInstance().Open(foreignOffice.Id, forSale.CargoId);
                yield return 30;
                Shot("14e-market-foreign-good");
                yield return 3;
            }
            MarketPanel.GetInstance().ShowPage("By good");
            yield return 30;
            Shot("14f-market-bygood");
            yield return 3;
            MarketPanel.GetInstance().Open(colony?.Id);
            MarketPanel.GetInstance().ShowPage("Intel");
            yield return 30;
            Shot("14g-market-intel");
            yield return 3;
            MarketPanel.GetInstance().ShowPage("Offices");
            DockLayout.Wide = true;
            yield return 30;
            Shot("15-market-wide");
            yield return 3;
            DockLayout.Wide = false;
            if (colony != null)
                _state.GameClient!.SubmitCommandAsync(new Pulsar4X.Api.ClearMarketListingCommand(colony.Id, "iron"));
            MarketPanel.GetInstance().SetActive(false);

            PeoplePanel.GetInstance().Open();
            yield return 30;
            Shot("16-people-posts");
            yield return 3;
            PeoplePanel.GetInstance().OpenRoster();
            yield return 30;
            Shot("16b-people-roster");
            yield return 3;
            PeoplePanel.GetInstance().Open(workforce: true);
            yield return 30;
            Shot("16c-people-workforce");
            yield return 3;
            if (colony != null)
            {
                PeoplePanel.GetInstance().OpenCrew(colony.Id);
                yield return 30;
                Shot("25-people-crew");
                yield return 3;
            }
            PeoplePanel.GetInstance().SetActive(false);

            if (colony != null && galaxy!.KnownSystems.FirstOrDefault(k => galaxy.GetSystem(k.SystemId)?.GetEntity(colony.Id) != null) is { } colonySystem)
            {
                ColonyLayoutWindow.GetInstance().Open(colony.Id, colonySystem.SystemId);
                yield return 40;
                Shot("26-colony-layout");
                yield return 3;
                ColonyLayoutWindow.GetInstance().SetActive(false);
            }

            // Mining & Survey: the mines, a colony's body, every body by survey, and a body with no colony.
            MiningPanel.GetInstance().Open(null);
            yield return 30;
            Shot("17-mining");
            yield return 3;
            if (colony != null)
            {
                // Build mines: Production's Add a job with the mine picked (or the menu of mine designs).
                TutorialHighlight.SetTargets("ui-frame", $"mining-build:{colony.Id}");
                foreach (int wait in Fixes1217Click("mining-build"))
                    yield return wait;
                TutorialHighlight.SetTargets(null, null);
                yield return 30;
                Shot("17g-mining-build");
                yield return 3;
                // What picking one does: Production's Add a job with that mine picked.
                string mineSystem = galaxy!.KnownSystems.First(k => galaxy.GetSystem(k.SystemId)?.GetEntity(colony.Id) != null).SystemId;
                var mineDesign = colony.GetView<Pulsar4X.Api.ColonyMiningView>()?.MineDesigns
                    .FirstOrDefault(d => ProductionPanel.LineThatMakes(colony, d.DesignId) != null);
                if (mineDesign != null && ProductionPanel.GetInstance().OpenAddJob(colony.Id, mineSystem, mineDesign.DesignId))
                {
                    yield return 40;
                    Shot("17h-mining-build-production");
                    yield return 3;
                }
                else
                    Log("no line at the colony makes a mine design");
                ProductionPanel.GetInstance().SetActive(false);
                yield return 5;
                MiningPanel.GetInstance().Open(colony.Id);
                yield return 30;
                Shot("17b-mining-body");
                yield return 3;
            }
            MiningPanel.GetInstance().OpenSurvey();
            yield return 30;
            Shot("17c-mining-bodies");
            yield return 3;
            DockLayout.Wide = true;
            yield return 30;
            Shot("17e-mining-bodies-wide");
            yield return 3;
            TutorialHighlight.SetTargets("ui-frame", "mining-small-all");
            foreach (int wait in Fixes1217Click("mining-small-all"))
                yield return wait;
            TutorialHighlight.SetTargets(null, null);
            yield return 20;
            Shot("17f-mining-small-bodies");
            yield return 3;
            DockLayout.Wide = false;
            var prospect = galaxy?.KnownSystems.Select(k => galaxy.GetSystem(k.SystemId)).Where(x => x != null).SelectMany(x => x!.Entities)
                .FirstOrDefault(e => e.Kind == Pulsar4X.Api.BodyKind.Planet && e.GetView<Pulsar4X.Api.NameView>()?.Name == "Mars");
            if (prospect != null)
            {
                MiningPanel.GetInstance().Open(prospect.Id);
                yield return 30;
                Shot("17d-mining-prospect");
                yield return 3;
            }
            MiningPanel.GetInstance().SetActive(false);
            PowerPanel.GetInstance().Open(colony?.Id);
            yield return 30;
            foreach (var kind in new[] { Pulsar4X.Api.CommsPreviewKind.AdministratorBriefing, Pulsar4X.Api.CommsPreviewKind.CaptainTransmission, Pulsar4X.Api.CommsPreviewKind.AsteroidAlert })
                _state.GameClient!.SubmitCommandAsync(new Pulsar4X.Api.PostCommsPreviewCommand(_state.FactionId, kind));
            yield return 20;
            OfficerCommsWindow.GetInstance().OpenInbox();
            yield return 30;
            Shot("17b-comms-inbox");
            yield return 3;
            OfficerCommsWindow.GetInstance().SetActive(false);
            Shot("18-power");
            yield return 3;
            DockLayout.Wide = true;
            yield return 30;
            Shot("18b-power-wide");
            yield return 3;
            DockLayout.Wide = false;
            if (galaxy!.Fleets.SelectMany(f => f.Ships).FirstOrDefault() is { } powerShip)
            {
                PowerPanel.GetInstance().Open(powerShip.Id);
                yield return 30;
                Shot("18c-power-ship");
                yield return 3;
            }
            DefencePanel.GetInstance().Open(null);
            yield return 30;
            Shot("19-defence");
            yield return 3;
            DefencePanel.GetInstance().SetActive(false);

            ResearchWindow.GetInstance().SetActive(true);
            yield return 30;
            Shot("20-research");
            yield return 3;
            // The tech tree: first look, then a locked tech chosen (the way into it lit, "Queue the way there").
            ResearchWindow.GetInstance().OpenTree();
            yield return 30;
            Shot("20b-research-tree");
            yield return 3;
            if (ResearchWindow.GetInstance().FirstLockedForTest() is { } locked)
            {
                ResearchWindow.GetInstance().OpenTree(locked);
                yield return 30;
                Shot("20c-research-tree-locked");
                yield return 3;
            }
            ResearchWindow.GetInstance().OpenLabsForTest();
            LedgerWindow.GetInstance().SetActive(true);
            yield return 30;
            Shot("21-finance");
            yield return 3;
            LedgerWindow.GetInstance().SetActive(false);

            FunctionBar.GetInstance().Activate(FunctionBar.Function.Design);
            yield return 30;
            Shot("23-design");
            yield return 3;
            DesignPanel.GetInstance().SetKindForTest(1);
            yield return 20;
            Shot("23b-design-parts");
            yield return 3;
            DesignPanel.GetInstance().SetKindForTest(0);
            if (_state.GameClient?.Galaxy?.ComponentDesigns?.ShipDesigns.FirstOrDefault() is { } shipDesign)
            {
                DesignPanel.GetInstance().OpenDesigner("ship-design", shipDesign.Id);
                yield return 30;
                Shot("24-design-opened");
                yield return 3;
                DesignPanel.GetInstance().CloseDesigner();
            }
            if (_state.GameClient?.Galaxy?.ComponentDesigns?.Designs.FirstOrDefault() is { } partDesign)
            {
                DesignPanel.GetInstance().OpenDesigner("component-design", partDesign.Id);
                yield return 30;
                Shot("24-design-component");
                yield return 3;
            }
            DesignPanel.GetInstance().OpenDesigner("missile-design", null);
            yield return 30;
            Shot("24-design-missile");
            yield return 3;
            DesignPanel.GetInstance().CloseDesigner();
            yield return 10;
            Shot("24-design-closed");
            yield return 3;
            DesignPanel.GetInstance().SetActive(false);

            CommandPalette.GetInstance().Open();
            yield return 10;
            ImGuiNET.ImGui.GetIO().AddInputCharactersUTF8("lu");
            yield return 20;
            Shot("22-palette");
            yield return 3;
            CommandPalette.GetInstance().SetActive(false);

            _state.GameSettings.ShowTutorial = showTutorial;
        }
    }
}
