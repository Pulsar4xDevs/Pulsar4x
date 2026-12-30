using System;
using System.Collections.Generic;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;
using Pulsar4X.Input;
using SDL3;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the Navigator at the right edge, worked with the mouse (<see cref="NavigatorScript"/>).</summary>
        public const string NavigatorFlag = "--dev-autotest-navigator";

        static bool NavigatorFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, NavigatorFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The Navigator on the Early Tech quickstart: slid in and out by its button, its icons and its key; folded, searched and
        /// scrolled; with a card, the log and a designer beside it; and the tutorial finding its way to a row while it is slid in.
        /// </summary>
        IEnumerable<int> NavigatorScript()
        {
            // With --nav-1080p at that size, else as the window opens.
            if (Environment.GetCommandLineArgs().Contains("--nav-1080p"))
                _window.Size = new System.Drawing.Size(1920, 1080);
            else
                _window.Maximize();
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            _state.GameSettings.NavigatorCollapsed = false;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.EarlyTech", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            var io = ImGui.GetIO();
            var system = _state.GameClient?.Galaxy?.GetSystem(activation.SystemId) ?? throw new InvalidOperationException("no start system");
            int Body(string name) => system.Entities.First(e => e.GetView<NameView>()?.Name == name && e.Kind != BodyKind.Colony).Id;

            int wrong = 0;
            void Check(bool ok, string what)
            {
                if (!ok) wrong++;
                Log($"{(ok ? "ok" : "WRONG")}: {what}");
            }
            IEnumerable<int> Click(float x, float y, int button = 0)
            {
                io.AddMousePosEvent(x, y);
                yield return 2;
                io.AddMouseButtonEvent(button, true);
                yield return 2;
                io.AddMouseButtonEvent(button, false);
                // The slide takes its time in seconds, however fast the frames are.
                for (float waited = 0f; waited < 0.4f; waited += io.DeltaTime)
                    yield return 0;
            }
            // The icons down the rail: 0 to 6 the lists, 7 the slide button.
            IEnumerable<int> ClickRail(int index)
                => Click(io.DisplaySize.X - 30f, StatusStrip.Bottom + 12f + 15f + index * 32f + (index == 7 ? 10f : 0f));
            // Where a row is, found as the tutorial finds it; null when it is not drawn.
            System.Numerics.Vector2? at = null;
            IEnumerable<int> Find(string id)
            {
                TutorialHighlight.SetTargets("nav-autotest", id);
                yield return 6;
                at = TutorialHighlight.TryGetLit(id, out _, out var centre) ? centre : null;
                TutorialHighlight.SetTargets(null, null);
                yield return 2;
            }

            float outWidth = Navigator.ShownWidth;
            Check(outWidth > 300f, "it starts slid out");
            Shot("nav-a-out");
            yield return 2;

            foreach (int w in ClickRail(7)) yield return w;
            float inWidth = Navigator.ShownWidth;
            Check(_state.GameSettings.NavigatorCollapsed && inWidth < 60f && outWidth > 300f, $"the slide button slides it in: {outWidth} to {inWidth} px");
            Shot("nav-b-in");
            yield return 2;
            foreach (int w in Find("selector-body:" + Body("Earth"))) yield return w;
            Check(at == null, "slid in, no rows are drawn");

            foreach (int w in ClickRail(2)) yield return w;
            Check(!_state.GameSettings.NavigatorCollapsed && Navigator.ShownWidth == outWidth, "the Colonies icon slides it out");
            Shot("nav-c-colonies");
            yield return 2;
            foreach (int w in ClickRail(2)) yield return w;
            Check(_state.GameSettings.NavigatorCollapsed, "the lit icon again puts it away");

            var keys = new SystemMapHotKeys();
            var n = new SDL.Event { Type = (uint)SDL.EventType.KeyUp };
            n.Key.Key = SDL.Keycode.N;
            keys.HandleEvent(n);
            yield return 4;
            float part = Navigator.ShownWidth;
            Shot("nav-d-sliding");
            yield return SettleFrames * 4;
            Check(!_state.GameSettings.NavigatorCollapsed && Navigator.ShownWidth == outWidth, $"N slides it out (at {part} px on the way)");

            foreach (int w in ClickRail(4)) yield return w;
            Shot("nav-e-fleets");
            yield return 2;
            foreach (int w in ClickRail(0)) yield return w;

            // Fold Earth by its arrow, then open Jupiter; the fold button puts both back.
            int earth = Body("Earth"), jupiter = Body("Jupiter"), luna = Body("Luna");
            foreach (int w in Find("selector-body:" + earth)) yield return w;
            float arrows = io.DisplaySize.X - outWidth + 6f + 2f * 14f + 7f;
            foreach (int w in Click(arrows, at!.Value.Y)) yield return w;
            foreach (int w in Find("selector-body:" + luna)) yield return w;
            Check(at == null, "Earth's arrow folds it");
            foreach (int w in Find("selector-body:" + jupiter)) yield return w;
            foreach (int w in Click(arrows, at!.Value.Y)) yield return w;
            io.AddMousePosEvent(io.DisplaySize.X - 200f, StatusStrip.Bottom + 200f);
            yield return SettleFrames;
            Shot("nav-f-folded");
            yield return 2;
            foreach (int w in Click(io.DisplaySize.X - outWidth + 10f + 252f - 12f, StatusStrip.Bottom + 4f + 21f)) yield return w;
            foreach (int w in Find("selector-body:" + luna)) yield return w;
            Check(at != null, "the fold button puts the rows back");

            // Search, and clear it.
            foreach (int w in Click(io.DisplaySize.X - 200f, StatusStrip.Bottom + 4f + 54f)) yield return w;
            io.AddInputCharactersUTF8("ea");
            yield return SettleFrames;
            foreach (int w in Find("selector-body:" + Body("Mars"))) yield return w;
            Check(at == null, "a search leaves out what does not match");
            Shot("nav-g-search");
            yield return 2;
            io.AddInputCharactersUTF8("zzz");
            yield return SettleFrames;
            Shot("nav-h-search-nothing");
            yield return 2;
            foreach (int w in Click(io.DisplaySize.X - outWidth + 10f + 252f - 12f, StatusStrip.Bottom + 4f + 54f)) yield return w;
            foreach (int w in Find("selector-body:" + Body("Mars"))) yield return w;
            Check(at != null, "the cross clears the search");

            // Select a row: its card opens under the Navigator, slid out and in.
            foreach (int w in Find("selector-body:" + luna)) yield return w;
            foreach (int w in Click(at!.Value.X, at!.Value.Y)) yield return w;
            yield return 40;
            Check(_state.LastClickedEntity?.Id == luna, "a click on a row selects it");
            Shot("nav-i-card");
            yield return 2;
            foreach (int w in ClickRail(7)) yield return w;
            Check(EntityCard.ScreenTop is { } cardTop && cardTop >= StatusStrip.Bottom + 4f + Navigator.RailHeight, "the card leaves the rail its room");
            Shot("nav-j-card-in");
            yield return 2;
            foreach (int w in ClickRail(7)) yield return w;

            // Selected elsewhere, a row under the list's foot scrolls into view.
            int eris = Body("Eris");
            Navigation.Focus(eris, activation.SystemId);
            yield return 60;
            Shot("nav-k-scrolled");
            yield return 2;
            foreach (int w in Find("selector-body:" + eris)) yield return w;
            Check(at is { } row && EntityCard.ScreenTop is { } erisCard && row.Y < erisCard && row.Y > StatusStrip.Bottom + 78f, "a selection made elsewhere is brought into view");
            foreach (int w in Click(at!.Value.X, at!.Value.Y, 1)) yield return w;
            Shot("nav-l-menu");
            yield return 2;
            // The first click elsewhere only closes the menu.
            foreach (int w in Click(io.DisplaySize.X - outWidth + 120f, StatusStrip.Bottom + 24f)) yield return w;

            // A designer and the log beside it.
            DesignPanel.GetInstance().OpenDesigner(DesignTabs.Ship, null);
            yield return SettleFrames * 2;
            float narrow = DockLayout.RightEdge;
            Shot("nav-m-designer");
            yield return 2;
            foreach (int w in ClickRail(7)) yield return w;
            Check(DockLayout.RightEdge - narrow == outWidth - inWidth, $"slid in, a designer gets the room: {DockLayout.RightEdge - narrow} px more");
            Shot("nav-n-designer-in");
            yield return 2;
            DesignPanel.GetInstance().SetActive(false);
            GameLogWindow.GetInstance().SetActive(true);
            foreach (int w in ClickRail(7)) yield return w;
            Shot("nav-o-log");
            yield return 2;
            GameLogWindow.GetInstance().SetActive(false);

            // The tutorial's way to a row while it is slid in: the icon that brings the list up, then the row.
            foreach (int w in ClickRail(7)) yield return w;
            TutorialHighlight.SetTargets("nav-tutorial", $"selector-section:Celestial Bodies > selector-body:{earth}");
            yield return 6;
            bool lit = TutorialHighlight.TryGetLit("selector-section", out _, out var icon);
            Check(lit, "slid in, the tutorial outlines the icon that brings the list up");
            Shot("nav-p-tutorial");
            yield return 2;
            if (lit)
                foreach (int w in Click(icon.X, icon.Y)) yield return w;
            Check(TutorialHighlight.TryGetLit("selector-body", out _, out _), "after a click on it the row is outlined");
            TutorialHighlight.SetTargets(null, null);

            Navigator.GetInstance().SetActive(false);
            yield return 5;
            Check(Navigator.ShownWidth == 0f, "turned off in the settings it takes no room");
            Navigator.GetInstance().SetActive(true);
            Log(wrong == 0 ? "ALL OK" : $"{wrong} WRONG");
        }

        /// <summary>With <see cref="Flag"/>: the Navigator's Asteroids and Contacts lists (<see cref="NavigatorListsScript"/>).</summary>
        public const string NavigatorListsFlag = "--dev-autotest-navigator-lists";

        static bool NavigatorListsFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, NavigatorListsFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// On the Warp Tech quickstart, with some asteroids surveyed and ships of a hostile and a friendly faction staged as
        /// sensor contacts (one painting the player, one tracked, one lost): the two lists, their sorting, search, tooltips and selection.
        /// </summary>
        IEnumerable<int> NavigatorListsScript()
        {
            _window.Maximize();
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            _state.GameSettings.NavigatorCollapsed = false;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.WarpTechStart", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            var player = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            var sol = game.Systems.Single(s => s.ID == activation.SystemId);
            var now = sol.StarSysDateTime;
            if (!player.TryGetDataBlob<Factions.FactionInfoDB>(out var info)) throw new InvalidOperationException("no faction info");

            // The engine's own calls for these are internal to it.
            const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            var contacts = sol.GetSensorContacts(player.Id);
            void Call(string method, params object[] args) => contacts.GetType().GetMethod(method, any)!.Invoke(contacts, args);
            var bodies = sol.GetAllEntitiesWithDataBlob<Galaxy.SystemBodyInfoDB>();
            Engine.Entity Named(string name) => bodies.First(b => b.TryGetDataBlob<Names.NameDB>(out var n) && n.DefaultName == name);
            var staged = new List<int>();
            Engine.Entity Sight(Engine.Entity owner, string body, string name, Sensors.ContactIdLevel level)
            {
                var ship = Ships.ShipFactory.CreateShip(info.ShipDesigns.Values.First(), owner, Named(body), name);
                var contact = new Sensors.SensorContact(player, ship, now);
                contact.SensorInfo.GetType().GetProperty("IdLevel", any)!.SetValue(contact.SensorInfo, level);
                contact.SensorInfo.GetType().GetProperty("RangeKnown", any)!.SetValue(contact.SensorInfo, true);
                Call("AddContact", contact);
                staged.Add(ship.Id);
                return ship;
            }
            var raiders = Factions.FactionFactory.CreateBasicFaction(game, "Raiders", "RDR", 1000);
            var friends = Factions.FactionFactory.CreateBasicFaction(game, "Good Neighbours", "GN", 1000);
            // Their ships need their fuel known.
            foreach (var faction in new[] { raiders, friends })
                if (faction.TryGetDataBlob<Factions.FactionInfoDB>(out var theirs))
                    foreach (var good in theirs.Data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
                        theirs.Data.Unlock(good);
            info.Stances[raiders.Id] = FactionStance.Hostile;
            info.Stances[friends.Id] = FactionStance.Friendly;
            var hunter = Sight(raiders, "Mars", "Black Lantern", Sensors.ContactIdLevel.Identified);
            if (contacts.TryGetSensorContact(hunter.Id, out var painter))
                painter!.SensorInfo.GetType().GetProperty("PaintingUsAt", any)!.SetValue(painter.SensorInfo, now);
            Sight(raiders, "Jupiter", "Quiet Knife", Sensors.ContactIdLevel.Class);
            var tracked = Sight(raiders, "Venus", "Long Shadow", Sensors.ContactIdLevel.Identified);
            Sight(friends, "Saturn", "Open Hand", Sensors.ContactIdLevel.Identified);
            var lost = Sight(raiders, "Uranus", "Gone Astray", Sensors.ContactIdLevel.Identified);
            Call("LoseContact", sol, lost.Id);

            var rocks = bodies.Where(b => b.TryGetDataBlob<Galaxy.SystemBodyInfoDB>(out var i) && i.BodyType == DataStructures.BodyType.Asteroid).ToList();
            Log($"{rocks.Count} asteroids");
            for (int i = 0; i < 6; i++)
                if (rocks[i * 40].TryGetDataBlob<GeoSurveys.GeoSurveyableDB>(out var geo))
                {
                    geo.SurveyLevel[player.Id] = (byte)(1 + i % 2);
                    geo.GeoSurveyStatus[player.Id] = 0;
                }

            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            _state.GameClient?.SubmitCommandAsync(new SetContactTrackCommand(player.Id, tracked.Id, true));
            // What was staged reaches the client as a scan's finds do, and the surveys with the next step of the game.
            foreach (int id in staged.Where(id => id != lost.Id))
                typeof(Engine.EntityManager).GetMethod("PublishContactChange", any)!.Invoke(sol, new object[] { player.Id, id, true });
            StepTo(game, now + TimeSpan.FromHours(1));
            yield return 60;

            var io = ImGui.GetIO();
            int wrong = 0;
            void Check(bool ok, string what)
            {
                if (!ok) wrong++;
                Log($"{(ok ? "ok" : "WRONG")}: {what}");
            }
            IEnumerable<int> Click(float x, float y)
            {
                io.AddMousePosEvent(x, y);
                yield return 2;
                io.AddMouseButtonEvent(0, true);
                yield return 2;
                io.AddMouseButtonEvent(0, false);
                yield return SettleFrames;
            }
            IEnumerable<int> Rail(int index) => Click(io.DisplaySize.X - 30f, StatusStrip.Bottom + 12f + 15f + index * 32f);
            float left = io.DisplaySize.X - Navigator.ShownWidth, top = StatusStrip.Bottom + 4f;
            float RowAt(int index) => top + 78f + 22f * index + 11f;

            foreach (int w in Rail(5)) yield return w;
            Shot("list-a-asteroids");
            yield return 2;
            var times = new List<float>();
            for (int i = 0; i < 60; i++)
            {
                times.Add(io.DeltaTime * 1000f);
                yield return 0;
            }
            Log(FormattableString.Invariant($"frame with every asteroid listed: {times.Average():0.0} ms"));
            io.AddMousePosEvent(left + 120f, RowAt(2));
            yield return SettleFrames;
            Shot("list-b-asteroid-tooltip");
            yield return 2;
            foreach (int w in Click(left + 225f, top + 21f)) yield return w;
            Shot("list-c-largest");
            yield return 2;
            io.AddMousePosEvent(left + 120f, RowAt(15));
            yield return 2;
            io.AddMouseWheelEvent(0, -60f);
            yield return SettleFrames;
            Shot("list-d-scrolled");
            yield return 2;
            io.AddMouseWheelEvent(0, 200f);
            yield return SettleFrames;
            foreach (int w in Click(left + 120f, RowAt(2))) yield return w;
            yield return 60;
            var picked = _state.GameClient?.Galaxy?.GetSystem(activation.SystemId)?.GetEntity(_state.LastClickedEntity?.Id ?? -1);
            Check(picked?.Kind == BodyKind.Asteroid, $"a click on a row selects the asteroid: {picked?.GetView<NameView>()?.Name}");
            Shot("list-e-asteroid-selected");
            yield return 2;
            foreach (int w in Click(io.DisplaySize.X - 200f, top + 54f)) yield return w;
            io.AddInputCharactersUTF8("ves");
            yield return SettleFrames;
            Shot("list-f-asteroid-search");
            yield return 2;
            foreach (int w in Click(left + 250f, top + 54f)) yield return w;

            foreach (int w in Rail(6)) yield return w;
            io.AddMousePosEvent(600f, 500f);
            yield return SettleFrames;
            Shot("list-g-contacts");
            yield return 2;
            TutorialHighlight.SetTargets("nav-lists", "selector-ship:" + hunter.Id);
            yield return 6;
            bool found = TutorialHighlight.TryGetLit("selector-ship", out _, out var at);
            TutorialHighlight.SetTargets(null, null);
            Check(found, "the hostile contact has a row");
            io.AddMousePosEvent(at.X, at.Y);
            yield return SettleFrames;
            Shot("list-h-contact-tooltip");
            yield return 2;
            io.AddMousePosEvent(io.DisplaySize.X - 30f, StatusStrip.Bottom + 12f + 15f + 6 * 32f);
            yield return SettleFrames;
            Shot("list-i-contacts-rail");
            yield return 2;
            foreach (int w in Click(at.X, at.Y)) yield return w;
            yield return 60;
            Check(_state.LastClickedEntity?.Id == hunter.Id, "a click on a contact selects it");
            Shot("list-j-contact-selected");
            yield return 2;
            Log(wrong == 0 ? "ALL OK" : $"{wrong} WRONG");
        }
    }
}
