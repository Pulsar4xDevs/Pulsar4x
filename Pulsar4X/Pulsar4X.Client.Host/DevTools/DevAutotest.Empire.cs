using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the Sol Empire UI test start at scale (<see cref="EmpireScript"/>).</summary>
        public const string EmpireFlag = "--dev-autotest-empire";

        const string EmpireScenario = "Pulsar4x.Scenario.SolEmpire";

        /// <summary>Opens a window's place switcher (its button outlined as a tutorial target), shoots the list, typing
        /// <paramref name="search"/> first when given, and closes it with Escape.</summary>
        IEnumerable<int> OpenSwitcher(string target, string shot, string? search)
        {
            TutorialHighlight.SetTargets(null, null);
            TutorialHighlight.SetTargets("empire-switcher", target);
            yield return 3; // let last frame's outlines (a row of the list just closed) go stale first
            string prefix = target[..target.IndexOf(':')];
            foreach (int w in Fixes1217Click(prefix))
                yield return w;
            TutorialHighlight.SetTargets(null, null);
            var io = ImGuiNET.ImGui.GetIO();
            if (search != null)
            {
                io.AddInputCharactersUTF8(search);
                yield return 5;
            }
            yield return 20;
            Shot(shot);
            yield return 3;
            io.AddKeyEvent(ImGuiNET.ImGuiKey.Escape, true);
            yield return 2;
            io.AddKeyEvent(ImGuiNET.ImGuiKey.Escape, false);
            yield return 10;
        }

        static bool EmpireFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, EmpireFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The interface at mid-game scale (GameData/scenarios/sol-empire): a dozen colonies and over a hundred ships in Sol. Shots of the
        /// map, the Navigator, each function window and the entity card on a busy colony and ship, beside and wide; frame times logged for
        /// the map and the heaviest windows, paused and with time running.
        /// </summary>
        IEnumerable<int> EmpireScript()
        {
            _window.Maximize();
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            bool showTutorial = _state.GameSettings.ShowTutorial;
            _state.GameSettings.ShowTutorial = false;
            Log($"Starting {EmpireScenario}; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario(EmpireScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            GameLogWindow.GetInstance().SetActive(false);

            var galaxy = _state.GameClient?.Galaxy ?? throw new InvalidOperationException("no galaxy");
            string systemId = activation.SystemId;
            var sol = galaxy.GetSystem(systemId) ?? throw new InvalidOperationException("no Sol");
            var colonies = sol.Entities.Where(e => e.Kind == BodyKind.Colony && e.Relation == OwnerRelation.Owned).ToList();
            var ships = galaxy.Fleets.SelectMany(AllShips).ToList();
            var hub = colonies.FirstOrDefault(c => c.GetView<NameView>()?.Name == "Ganymede Hub") ?? colonies.FirstOrDefault();
            int hubId = hub?.Id ?? -1;
            Log($"Owned: {colonies.Count} colonies ({string.Join(", ", colonies.Select(c => c.GetView<NameView>()?.Name))}); "
                + $"{galaxy.Fleets.Count} top fleets, {ships.Count} ships");

            // The map: Sol to Saturn, every fleet on it.
            if (sol.Entities.FirstOrDefault(e => e.Kind == BodyKind.Star) is { } star)
            {
                _state.Camera.PinToEntity(star.Id, systemId, _state);
                _state.Camera.SetZoomLevel(18);
            }
            yield return 40;
            Shot("00-sol-map");
            foreach (int w in TimeFrames("Sol map, paused", () => { }))
                yield return w;

            // The Navigator's fleets.
            Navigator.GetInstance().ShowFleets(true);
            yield return 20;
            Shot("01-navigator-fleets");
            yield return 3;
            Navigator.GetInstance().ShowFleets(false);

            // Fleets & Orders: the first fleet's summary, a ship's, and wide.
            FleetWindow.GetInstance().ShowSummary(null, galaxy.Fleets[0].Id);
            yield return 40;
            Shot("02-fleets");
            foreach (int w in TimeFrames("Fleets & Orders", () => { }))
                yield return w;
            DockLayout.Wide = true;
            yield return 30;
            Shot("03-fleets-wide");
            yield return 3;
            DockLayout.Wide = false;

            // The biggest fleet: its ships grouped by design, then the list narrowed to ships without a captain.
            var biggest = galaxy.Fleets.OrderByDescending(f => f.Ships.Count + f.SubFleets.Sum(s => s.Ships.Count)).First();
            FleetWindow.GetInstance().ShowSummary(null, biggest.Id);
            yield return 30;
            Shot("03b-fleets-biggest");
            yield return 3;
            FleetWindow.GetInstance().SetListFilterForTest(noCaptain: true);
            yield return 20;
            Shot("03c-fleets-no-captain");
            yield return 3;
            FleetWindow.GetInstance().SetListFilterForTest(noCaptain: false);
            FleetWindow.GetInstance().SetActive(false);

            // People: posts across a dozen colonies, the roster, the workforce.
            PeoplePanel.GetInstance().Open();
            yield return 40;
            Shot("04-people-posts");
            yield return 3;
            PeoplePanel.GetInstance().OpenRoster();
            yield return 30;
            Shot("05-people-roster");
            yield return 3;
            PeoplePanel.GetInstance().Open(workforce: true);
            yield return 30;
            Shot("06-people-workforce");
            yield return 3;
            foreach (int w in OpenSwitcher($"wf-place:{hubId}", "06b-workforce-switcher", null))
                yield return w;
            PeoplePanel.GetInstance().SetActive(false);

            ProductionPanel.GetInstance().Open(null, null);
            yield return 40;
            Shot("07-production");
            yield return 3;
            foreach (int w in OpenSwitcher($"production-location:{hubId}", "07b-production-switcher", null))
                yield return w;
            ProductionPanel.GetInstance().SetActive(false);

            StockPanel.GetInstance().Open(null);
            yield return 40;
            Shot("08-stock");
            yield return 3;
            foreach (int w in OpenSwitcher($"stock-location:{hubId}", "08b-stock-switcher", null))
                yield return w;
            foreach (int w in OpenSwitcher($"stock-location:{hubId}", "08c-stock-switcher-search", "bul"))
                yield return w;
            DockLayout.Wide = true;
            yield return 30;
            Shot("09-stock-wide");
            yield return 3;
            DockLayout.Wide = false;
            StockPanel.GetInstance().SetActive(false);

            PowerPanel.GetInstance().Open(null);
            yield return 40;
            Shot("10-power");
            yield return 3;
            PowerPanel.GetInstance().SetActive(false);

            MiningPanel.GetInstance().Open(null);
            yield return 40;
            Shot("11-mining");
            yield return 3;
            MiningPanel.GetInstance().SetActive(false);

            MarketPanel.GetInstance().Open(null);
            yield return 40;
            Shot("12-market");
            yield return 3;
            foreach (int w in OpenSwitcher($"market-office:{hubId}", "12b-market-switcher", null))
                yield return w;
            MarketPanel.GetInstance().SetActive(false);

            // The entity card on the busiest colony, its body, and a ship in its patrol.
            if (hub != null)
            {
                Navigation.Focus(hub.Id, systemId);
                yield return 40;
                Shot("13-card-colony");
                yield return 3;
                if (hub.GetView<ColonyView>()?.PlanetEntityId is { } body)
                {
                    Navigation.Focus(body, systemId);
                    yield return 40;
                    Shot("14-card-body");
                    yield return 3;
                }
            }
            var patrolShip = ships.FirstOrDefault(s => s.Name.StartsWith("Thunderer")) ?? ships.FirstOrDefault();
            if (patrolShip != null)
            {
                Navigation.Focus(patrolShip.Id, systemId);
                yield return 40;
                Shot("15-card-ship");
                yield return 3;
            }

            // Time running: a few game days at speed, the map and the strip as reports come in.
            _state.Camera.PinToEntity(sol.Entities.First(e => e.Kind == BodyKind.Star).Id, systemId, _state);
            _state.Camera.SetZoomLevel(18);
            TimeControl.GetInstance().PausePlayPressed();
            foreach (int w in TimeFrames("Sol map, time running", () => { }))
                yield return w;
            yield return 200;
            TimeControl.GetInstance().PausePlayPressed();
            yield return 20;
            Log($"Game time after running: {galaxy.Time.GameDateTime:yyyy-MM-dd HH:mm}");
            Shot("16-after-running");
            yield return 3;
            OfficerCommsWindow.GetInstance().OpenInbox();
            yield return 30;
            Shot("17-comms-after-running");
            yield return 3;
            OfficerCommsWindow.GetInstance().SetActive(false);

            // The log after those days: everything, then only what needs the player.
            Log($"Log rows: {galaxy.EventLog.Count}");
            GameLogWindow.GetInstance().SetActive(true);
            yield return 30;
            Shot("18-log");
            yield return 3;
            GameLogWindow.GetInstance().SetTopicForTest(needsYou: true);
            yield return 20;
            Shot("18b-log-needs-you");
            yield return 3;
            GameLogWindow.GetInstance().SetTopicForTest(needsYou: false);
            GameLogWindow.GetInstance().SetActive(false);

            // Finance after two paydays, so the books have months, wage bills and trade in them.
            var started = DateTime.Now;
            StepTo(lifecycle.Game!, new DateTime(2050, 3, 3));
            Log($"Stepped to {galaxy.Time.GameDateTime:yyyy-MM-dd} in {(DateTime.Now - started).TotalSeconds:0}s; ledger lines {galaxy.Faction?.Transactions.Count}");
            yield return 60;
            var finance = LedgerWindow.GetInstance();
            finance.SetActive(true);
            yield return 30;
            Shot("19-finance-money");
            yield return 3;
            finance.SetPageForTest(1);
            yield return 20;
            Shot("19b-finance-ledger");
            yield return 3;
            finance.SetPageForTest(2);
            yield return 20;
            Shot("19c-finance-worth");
            yield return 3;
            finance.SetPageForTest(0);
            finance.SetActive(false);

            _state.GameSettings.ShowTutorial = showTutorial;
            Log("empire done");
        }

        static IEnumerable<ShipSnapshot> AllShips(FleetSnapshot fleet) => fleet.Ships.Concat(fleet.SubFleets.SelectMany(AllShips));
    }
}
