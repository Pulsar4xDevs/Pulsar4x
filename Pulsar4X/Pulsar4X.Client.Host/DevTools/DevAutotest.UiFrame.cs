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
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            // The settings file can be written during the run, so the player's choice is put back at the end.
            bool showTutorial = _state.GameSettings.ShowTutorial;
            _state.GameSettings.ShowTutorial = false;
            Log("Starting Pulsar4x.Scenario.EarlyTech");
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.EarlyTech", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);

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

            // The job form with a design picked, the waiting job, and the place.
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
                foreach (var (target, shot) in new[] { ($"production-job:{job?.JobId}", "03c-production-job"), ($"production-location:{colony.Id}", "03d-production-place") })
                {
                    TutorialHighlight.SetTargets("ui-frame", target);
                    foreach (int wait in Fixes1217Click(target))
                        yield return wait;
                    TutorialHighlight.SetTargets(null, null);
                    yield return 20;
                    Shot(shot);
                    yield return 3;
                }

                // A yard's refit tab with a ship and a design picked, the facility upgrade tab, and the installation queue.
                var industry = galaxy?.KnownSystems.Select(k => galaxy.GetSystem(k.SystemId)).Where(x => x != null).SelectMany(x => x!.Entities)
                    .FirstOrDefault(e => e.Id == colony.Id)?.GetView<Pulsar4X.Api.IndustryView>();
                var yard = industry?.ProductionLines.FirstOrDefault(l => l.IsShipyard && l.RefitPointsPerDay > 0);
                var clicks = new List<(string Targets, string Shot)>();
                if (yard != null)
                {
                    string refit = $"production-refit:{yard.Id}";
                    if (yard.RefitShips.FirstOrDefault() is { } ship)
                        refit += $" > production-refit-ship:{ship.EntityId}";
                    if (yard.RefitTargets.FirstOrDefault(t => !t.IsObsolete) is { } target)
                        refit += $" > production-refit-target:{target.DesignId}";
                    clicks.Add((refit, "03e-production-refit"));
                }
                if (industry?.ProductionLines.FirstOrDefault(l => l.UpgradeTargets.Any(t => !t.IsObsolete)) is { } upgradable)
                    clicks.Add(($"production-new-job:{upgradable.Id} > production-tab:Upgrade > production-upgrade:"
                                + upgradable.UpgradeTargets.First(t => !t.IsObsolete).DesignId, "03f-production-upgrade"));
                else
                    Log("no line here has an upgrade to show");
                clicks.Add(($"production-installations:{colony.Id}", "03g-production-installations"));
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
                FleetWindow.GetInstance().OrderShip(ownShip.Id);
                yield return 30;
                Shot("10-fleets-summary");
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
            StockPanel.GetInstance().Open(colony?.Id);
            yield return 30;
            Shot("13-stock");
            yield return 3;
            MarketPanel.GetInstance().Open(colony?.Id);
            yield return 30;
            Shot("14-market");
            yield return 3;
            DockLayout.Wide = true;
            yield return 30;
            Shot("15-market-wide");
            yield return 3;
            DockLayout.Wide = false;
            MarketPanel.GetInstance().SetActive(false);

            PeoplePanel.GetInstance().Open();
            yield return 30;
            Shot("16-people-posts");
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

            MiningPanel.GetInstance().Open(colony?.Id);
            yield return 30;
            Shot("17-mining");
            yield return 3;
            PowerPanel.GetInstance().Open(colony?.Id);
            yield return 30;
            Shot("18-power");
            yield return 3;
            DefencePanel.GetInstance().Open(null);
            yield return 30;
            Shot("19-defence");
            yield return 3;
            DefencePanel.GetInstance().SetActive(false);

            ResearchWindow.GetInstance().SetActive(true);
            yield return 30;
            Shot("20-research");
            yield return 3;
            LedgerWindow.GetInstance().SetActive(true);
            yield return 30;
            Shot("21-finance");
            yield return 3;
            LedgerWindow.GetInstance().SetActive(false);

            FunctionBar.GetInstance().Activate(FunctionBar.Function.Design);
            yield return 30;
            Shot("23-design");
            yield return 3;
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
