using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the Fleet window's Orders tab, worked with the mouse (<see cref="OrdersUiScript"/>).</summary>
        public const string OrdersUiFlag = "--dev-autotest-orders-ui";

        static bool OrdersUiFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, OrdersUiFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// With <c>--orders-part=1</c> the first half (a captained ship), with 2 the second, with 3 <see cref="OrdersTutorialScript"/>, else the first two. The Orders tab on the Warp Tech quickstart: every order opened from the list and closed again with the queue the same
        /// size throughout, a trip sent, a search, then an empty chair, a fleet and the wide window.
        /// </summary>
        IEnumerable<int> OrdersUiScript()
        {
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            if (Environment.GetCommandLineArgs().Contains("--orders-part=3"))
            {
                foreach (int w in OrdersTutorialScript())
                    yield return w;
                yield break;
            }
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            OrdersUiHits.Recording = true;
            var io = ImGui.GetIO();
            var window = FleetWindow.GetInstance();
            int failures = 0;
            void Check(bool ok, string what)
            {
                Log((ok ? "ok: " : "WRONG: ") + what);
                if (!ok)
                    failures++;
            }
            IReadOnlyList<ShipSnapshot> Ships() => _state.GameClient!.Galaxy.Fleets.SelectMany(f => f.Ships).Concat(_state.GameClient.Galaxy.UnattachedShips).ToList();
            ShipSnapshot Ship(int id) => Ships().First(s => s.Id == id);
            IEnumerable<int> Click(string hit)
            {
                // A part below the fold is brought up with the wheel, as a player would.
                for (int tries = 0; tries < 120; tries++)
                {
                    if (!OrdersUiHits.TryGet(hit, out var min, out var max) || !OrdersUiHits.TryGet("work", out var top, out var bottom))
                        break;
                    var at = (min + max) / 2;
                    if (hit == "back" || (at.Y > top.Y + 4 && at.Y < bottom.Y - 4))
                    {
                        io.AddMousePosEvent(at.X, at.Y);
                        yield return 2;
                        io.AddMouseButtonEvent(0, true);
                        yield return 2;
                        io.AddMouseButtonEvent(0, false);
                        yield return 6;
                        yield break;
                    }
                    var middle = (top + bottom) / 2;
                    io.AddMousePosEvent(middle.X, middle.Y);
                    yield return 1;
                    io.AddMouseWheelEvent(0, at.Y > bottom.Y - 4 ? -0.35f : 0.35f);
                    yield return 3;
                }
                Check(false, $"'{hit}' can be clicked");
            }
            Vector2 QueueSize() => OrdersUiHits.TryGet("queue", out var min, out var max) ? max - min : Vector2.Zero;

            IEnumerable<int> EveryOrder(string who, params string[] shots)
            {
                var before = QueueSize();
                Check(before.X >= OrdersLayoutUi.QueueMinWidth && before.Y >= 30, $"{who}: the queue is {before.X:0} x {before.Y:0}");
                if (OrdersUiHits.TryGet("by-hand", out _, out _) && !OrdersUiHits.TryGet("order-MoveTo-plot", out _, out _))
                    foreach (int w in Click("by-hand"))
                        yield return w;
                var ids = window.AutotestOrders();
                foreach (string id in ids)
                {
                    foreach (int w in Click("order-" + id))
                        yield return w;
                    yield return 10;
                    var now = QueueSize();
                    Check(window.AutotestOpenOrder == id && Vector2.Distance(now, before) < 1f, $"{who}: {id} opens, and the queue stays {now.X:0} x {now.Y:0}");
                    if (shots.Contains(id))
                    {
                        Shot($"{who}-{id}");
                        yield return 3;
                    }
                    foreach (int w in Click("back"))
                        yield return w;
                    if (window.AutotestOpenOrder != null)
                        Check(false, $"{who}: back from {id}");
                }
            }

            foreach (var s in Ships())
                Log($"{s.Name}: {s.DesignName}, captain {s.CommanderId}, geo {s.CanGeoSurvey}, bay {s.HasConstructionBay}, jump {s.CanJump}, tab {s.SystemId}");
            bool Part(int part) => !Environment.GetCommandLineArgs().Any(a => a.StartsWith("--orders-part=") && a != "--orders-part=" + part);
            int surveyor = Ships().First(s => s.CanGeoSurvey && s.CommanderId != null).Id;
            int freighter = Ships().First(s => s.CommanderId != null && !s.CanGeoSurvey).Id;
            if (Part(1))
            {
                window.ShowOrders(surveyor);
                yield return 30;
                Shot("1-list");
                yield return 3;
                foreach (int w in EveryOrder("captain", "MoveTo", "GeoSurvey", "MoveGoods", "Trade", "Passengers", "Wait", "Jump", "PlotChangeAltitude-plot", "LoadGoods-plot"))
                    yield return w;
                Shot("2-by-hand");
                yield return 3;

                // A trip: pick the order, the target, send it.
                foreach (string hit in new[] { "order-MoveTo", "movement-button:Mars" })
                    foreach (int w in Click(hit))
                        yield return w;
                yield return 30;
                Shot("3-trip");
                yield return 3;
                foreach (int w in Click("change-trip"))
                    yield return w;
                Check(OrdersUiHits.TryGet("movement-button:Venus", out _, out _), "Change opens the targets again");
                foreach (int w in Click("movement-button:Mars"))
                    yield return w;
                foreach (int w in Click("send"))
                    yield return w;
                yield return 60;
                Check(window.AutotestOpenOrder == null, "a sent trip goes back to the list");
                Check(Ship(surveyor).Orders.Count > 0 || Ship(surveyor).Goal is { Name.Length: > 0 }, $"the trip is on the queue: goal '{Ship(surveyor).Goal?.Name}', {Ship(surveyor).Orders.Count} orders");
                var idle = QueueSize();
                foreach (string wait in new[] { "a", "b", "c", "d", "e", "f" })
                {
                    foreach (int w in Click("order-Wait"))
                        yield return w;
                    foreach (int w in Click("send"))
                        yield return w;
                    foreach (int w in Click("back"))
                        yield return w;
                }
                yield return 20;
                Log($"queue {idle.Y:0} high after the trip, {QueueSize().Y:0} with {Ship(surveyor).Orders.Count} orders");
                Shot("4-queue");
                yield return 3;
                foreach (int w in Click("order-MoveGoods"))
                    yield return w;
                yield return 10;
                Shot("5-editor-with-queue");
                yield return 3;
                window.AutotestSearch("colony fuel");
                foreach (int w in Click("back"))
                    yield return w;
                window.AutotestSearch("orbit");
                yield return 10;
                Shot("6-search");
                yield return 3;
                window.AutotestSearch("");

                // Goods, from field to field.
                window.ShowOrders(freighter);
                yield return 20;
                foreach (int w in Click("order-LoadGoods-plot"))
                    yield return w;
                yield return 20;
                Shot("7-load");
                yield return 3;

            }
            if (Part(2))
            {
                // An empty chair.
                _state.GameClient!.SubmitCommandAsync(new AssignCaptainCommand(surveyor, -1));
                yield return 30;
                window.ShowOrders(surveyor);
                yield return 20;
                Check(Ship(surveyor).CommanderId == null, "the chair is empty");
                Shot("8-no-captain");
                yield return 3;
                foreach (int w in EveryOrder("empty", "GeoSurvey-plot-pick"))
                    yield return w;

                // A fleet, then the wide window.
                var fleet = _state.GameClient.Galaxy.Fleets.First(f => f.Ships.Count > 1);
                window.ShowSummary(null, fleet.Id);
                yield return 5;
                window.AutotestOrdersTab();
                yield return 20;
                Shot("9-fleet");
                yield return 3;
                foreach (int w in EveryOrder("fleet"))
                    yield return w;
                DockLayout.Wide = true;
                window.ShowOrders(freighter);
                yield return 30;
                Shot("10-wide");
                yield return 3;
                foreach (int w in EveryOrder("wide", "MoveTo", "MoveGoods"))
                    yield return w;
                foreach (string hit in new[] { "order-MoveTo", "movement-button:Mars" })
                    foreach (int w in Click(hit))
                        yield return w;
                yield return 30;
                Shot("11-wide-trip");
                yield return 3;
                DockLayout.Wide = false;
            }
            OrdersUiHits.Recording = false;
            Log(failures == 0 ? "ALL OK" : $"{failures} WRONG");
        }

        /// <summary>The tutorial's steps that point into the Orders tab, reached by command and then followed by their outlines.</summary>
        IEnumerable<int> OrdersTutorialScript()
        {
            _state.GameSettings.ShowTutorial = true; // not saved: the run never saves settings
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.ActivateGameUI(lifecycle.QuickstartScenario("Pulsar4x.Scenario.EarlyTech", 12345) ?? throw new InvalidOperationException("the scenario gave no game"));
            MainMenuItems.GetInstance().SetActive(false);
            yield return 90;
            string? Step() => _state.GameClient?.Galaxy.Comms.TutorialStepId;
            IEnumerable<int> SkipTo(string step)
            {
                for (int i = 0; i < 25 && Step() != step && Step() is { } now; i++)
                {
                    _state.GameClient!.SubmitCommandAsync(new AdvanceTutorialCommand(_state.FactionId, now));
                    yield return 20;
                }
                Log($"at step {Step()}");
            }
            int wrong = 0;
            IEnumerable<int> Follow(string prefix)
            {
                // The briefing covers half of a small window; a player moves it aside.
                if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                    comms.SetActive(false);
                yield return 3;
                for (int tries = 0; tries < 90 && !TutorialHighlight.TryGetLit(prefix, out _, out _); tries++)
                    yield return 1;
                yield return 8; // the outlined row may still be scrolling into view
                if (!TutorialHighlight.TryGetLit(prefix, out var id, out var at))
                {
                    wrong++;
                    Log($"WRONG: step {Step()}: nothing lit for '{prefix}' (lit: {string.Join(", ", TutorialHighlight.LitIds)})");
                    Shot("wrong-" + prefix.Replace(':', '-'));
                    yield return 3;
                    yield break;
                }
                Log($"ok: step {Step()}: {id} at {at.X:0},{at.Y:0}");
                Shot($"tutorial-{Step()}-{prefix.Replace(':', '-')}");
                yield return 3;
                var io = ImGui.GetIO();
                io.AddMousePosEvent(at.X, at.Y);
                yield return 2;
                io.AddMouseButtonEvent(0, true);
                yield return 2;
                io.AddMouseButtonEvent(0, false);
                yield return 17;
            }
            foreach (int w in SkipTo("ship"))
                yield return w;
            foreach (string prefix in new[] { "selector-ship", "card-fleet", "fleet-tab:Orders" })
                foreach (int w in Follow(prefix))
                    yield return w;
            // Off the path, on purpose: with another order open the outline must show the way back.
            FleetWindow.GetInstance().AutotestOpenMove();
            yield return 10;
            foreach (string prefix in new[] { "fleet-plot:GeoSurvey", "fleet-plot:GeoSurvey", "geosurvey-button:" })
                foreach (int w in Follow(prefix))
                    yield return w;
            yield return 60;
            if (Step() is "ship" or "survey")
                wrong++;
            Log($"{(Step() is "ship" or "survey" ? "WRONG" : "ok")}: the survey is ordered and the tutorial went on to '{Step()}'");
            foreach (int w in SkipTo("captain"))
                yield return w;
            foreach (string prefix in new[] { "captain-seat", "assign-person", "assign-confirm" })
                foreach (int w in Follow(prefix))
                    yield return w;
            foreach (int w in SkipTo("refuel"))
                yield return w;
            FleetWindow.GetInstance().AutotestOrdersTab();
            yield return 20;
            Log($"refuel step lights: {string.Join(", ", TutorialHighlight.LitIds)}");
            Shot("tutorial-refuel");
            yield return 3;
            Log(wrong == 0 ? "ALL OK" : $"{wrong} WRONG");
        }
    }
}
