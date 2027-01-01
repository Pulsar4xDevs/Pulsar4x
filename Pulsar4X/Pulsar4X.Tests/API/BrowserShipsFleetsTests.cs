using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.People;
using Pulsar4X.Server.Web;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// The browser's Ships, People and fleet-organising panels over the real bridge: a ship's power, crew rows and officer seats reach
    /// the page, the roster and comms are no longer dropped, and the page's commands (power order, seating a captain, forming a fleet,
    /// moving and renaming a ship) are carried out.
    /// </summary>
    [TestFixture]
    public class BrowserShipsFleetsTests : MultiplayerTestBase
    {
        private FactionTokenStore _tokens = null!;
        private NetworkGameHost _host = null!;
        private WebGameHost _web = null!;
        private Entity _ship = null!, _officer = null!;
        private int _designs;

        [SetUp]
        public void SetUpHost()
        {
            _ship = BuildShip();
            _officer = CommanderFactory.Create(_game.Systems[0], _human, new CommanderDB("Ada Quill", 3, CommanderTypes.Navy)
            {
                CommissionedOn = _game.TimePulse.GameGlobalDateTime.AddYears(-5), RankedOn = _game.TimePulse.GameGlobalDateTime.AddYears(-1),
            });
            _tokens = new FactionTokenStore(null);
            _tokens.GetOrCreate(_human);
            _tokens.GetOrCreate(_grey);
            _game.LocalHumanFactionId = _human;
            _host = new NetworkGameHost(_game, _server, _tokens, IPAddress.Loopback, 0);
            _host.Start();
            _web = new WebGameHost(_host, _server, _tokens, IPAddress.Loopback, 0);
            _web.Start();
        }

        [TearDown]
        public void TearDownHost()
        {
            _host.Dispose();
            _web.Dispose();
        }

        private FactionInfoDB Info => _game.Factions[_human].TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(FactionInfoDB));

        private ComponentDesign Design(string templateId)
        {
            Info.Data.Unlock(templateId);
            var blueprint = new ComponentDesignBlueprint { UniqueID = templateId + "-web-" + (++_designs), Name = templateId, TemplateId = templateId };
            ComponentDesigner.StartResearched = true;
            try { return ComponentDesignFromJson.Create(_game.Factions[_human], Info.Data, blueprint); }
            finally { ComponentDesigner.StartResearched = false; }
        }

        /// <summary>A crewed hull with a reactor, a bridge and a sensor at the colony's planet.</summary>
        private Entity BuildShip()
        {
            Info.Data.Unlock("plastic-armor");
            var components = new List<(ComponentDesign, int)> { (Design("steam-turbine-reactor"), 1), (Design("ship-command"), 1), (Design("passive-sensor"), 1) };
            var design = new ShipDesign(Info, "Web Inspector Class", components, (Info.Data.Armor["plastic-armor"], 0f));
            design.Initialise(Info);
            return ShipFactory.CreateShip(design, _game.Factions[_human], _planet, "Inspectable");
        }

        private async Task<BrowserTab> Join(int faction)
        {
            var tab = await BrowserTab.Open(_web.Port);
            var result = await tab.Connect(faction, _tokens.GetOrCreate(faction));
            Assert.That(result.GetProperty("Success").GetBoolean(), Is.True, result.ToString());
            await tab.Send("subscribe");
            await tab.Event("FactionChanged");
            await tab.Ask("lobby", new { });
            return tab;
        }

        private static IEnumerable<JsonElement> Events(BrowserTab tab, string type)
            => tab.Raw.Select(r => JsonDocument.Parse(r).RootElement)
                .Where(f => f.GetProperty("Op").GetString() == "event" && f.GetProperty("Body").GetProperty("Type").GetString() == type)
                .Select(f => f.GetProperty("Body"));

        /// <summary>The views of an entity as the page last received them, by type name.</summary>
        private static Dictionary<string, JsonElement> Views(BrowserTab tab, int id)
        {
            JsonElement? last = null;
            foreach (var frame in tab.Raw.Select(r => JsonDocument.Parse(r).RootElement).Where(f => f.GetProperty("Op").GetString() == "event"))
            {
                var body = frame.GetProperty("Body");
                if (body.TryGetProperty("System", out var system) && system.ValueKind == JsonValueKind.Object)
                    foreach (var e in system.GetProperty("Entities").EnumerateArray()) if (e.GetProperty("Id").GetInt32() == id) last = e;
                if (body.TryGetProperty("Entity", out var entity) && entity.ValueKind == JsonValueKind.Object && entity.GetProperty("Id").GetInt32() == id) last = entity;
            }
            Assert.That(last, Is.Not.Null, "the page never received the ship");
            return last!.Value.GetProperty("Views").EnumerateArray().ToDictionary(v => v.GetProperty("$type").GetString()!, v => v);
        }

        private static Task<JsonElement> Command(BrowserTab tab, string type, Dictionary<string, object?> fields)
        {
            fields["$type"] = type;
            return tab.Ask("command", fields);
        }

        private static void Accepted(JsonElement result) => Assert.That(result.GetProperty("Accepted").GetBoolean(), Is.True, result.ToString());

        [TestCase("/js/modules/ships-detail.js", "text/javascript")]
        [TestCase("/js/modules/commanders.js", "text/javascript")]
        [TestCase("/js/modules/fleets-manage.js", "text/javascript")]
        [TestCase("/css/ships-fleets.css", "text/css")]
        public async Task Serves_the_panels_scripts_and_styles(string path, string type)
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://localhost:{_web.Port}") };
            var response = await http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
            Assert.That(await http.GetStringAsync("/"), Does.Contain("/css/ships-fleets.css").And.Contain("data-tab=\"ships\"").And.Contain("data-tab=\"people\""));
        }

        [Test]
        public async Task The_ship_inspector_gets_power_crew_rows_and_officer_seats_and_others_do_not()
        {
            using var human = await Join(_human);
            var views = Views(human, _ship.Id);

            Assert.That(views, Does.ContainKey("ShipPowerView"));
            var power = views["ShipPowerView"];
            Assert.That(power.GetProperty("HasPlant").GetBoolean(), Is.True);
            Assert.That(power.GetProperty("Sources").EnumerateArray().Select(s => s.GetProperty("Kind").GetString()), Does.Contain("Reactor"));
            Assert.That(power.GetProperty("PriorityOrder").GetArrayLength(), Is.EqualTo(4));
            Assert.That(power.GetProperty("LoadGroups").GetArrayLength(), Is.GreaterThan(0));

            var ship = views["ShipView"];
            Assert.That(ship.GetProperty("CrewByComponent").GetArrayLength(), Is.GreaterThan(0), "where the crew comes from");
            Assert.That(ship.GetProperty("OfficerSlotsByComponent").GetArrayLength(), Is.GreaterThan(0), "the bridge's officer slots");
            Assert.That(ship.TryGetProperty("HullOutlineM", out var hull) && hull.ValueKind != JsonValueKind.Null, Is.False, "the map's hull outline stays out");
            Assert.That(views, Does.ContainKey("OfficerSeatsView"));
            Assert.That(views["OfficerSeatsView"].GetProperty("Seats").EnumerateArray().Select(s => s.GetProperty("Role").GetString()), Does.Contain("Captain"));
            Assert.That(views, Does.ContainKey("EmconView"));

            using var grey = await Join(_grey);
            Assert.That(string.Concat(grey.Raw), Does.Not.Contain("ShipPowerView").And.Not.Contain("OfficerSeatsView").And.Not.Contain("Ada Quill"));
        }

        [Test]
        public async Task The_roster_and_comms_reach_the_page_and_a_captain_is_seated_from_it()
        {
            using var human = await Join(_human);
            var roster = Events(human, "CommandersChanged").LastOrDefault();
            Assert.That(roster.ValueKind, Is.EqualTo(JsonValueKind.Object), "the roster is no longer dropped");
            var ada = roster.GetProperty("Commanders").EnumerateArray().Single(c => c.GetProperty("Id").GetInt32() == _officer.Id);
            Assert.That(ada.GetProperty("Kind").GetString(), Is.EqualTo("Navy"));
            Assert.That(ada.GetProperty("IsAssigned").GetBoolean(), Is.False);
            Assert.That(Events(human, "CommsChanged"), Is.Not.Empty, "the officers' messages are no longer dropped");

            // The page's seat picker.
            int seat = Views(human, _ship.Id)["OfficerSeatsView"].GetProperty("Seats").EnumerateArray()
                .First(s => s.GetProperty("Role").GetString() == "Captain" && s.GetProperty("Active").GetBoolean()).GetProperty("SeatId").GetInt32();
            Accepted(await Command(human, "AssignOfficerSeatCommand", new() { ["TargetEntityId"] = _ship.Id, ["SeatId"] = seat, ["CommanderId"] = _officer.Id }));
            await human.Send("time", new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromHours(1)));
            await human.Event("CommandersChanged", e => e.GetProperty("Commanders").EnumerateArray()
                .Any(c => c.GetProperty("Id").GetInt32() == _officer.Id && c.GetProperty("IsAssigned").GetBoolean()));
            await human.Ask("lobby", new { });
            Assert.That(Views(human, _ship.Id)["ShipView"].GetProperty("CommanderName").GetString(), Is.EqualTo("Ada Quill"), "the inspector names the new captain");

            // And emptied again with the captain's own command.
            Accepted(await Command(human, "AssignCaptainCommand", new() { ["TargetEntityId"] = _ship.Id, ["CommanderId"] = -1 }));
            using var grey = await Join(_grey);
            var refused = await Command(grey, "AssignCaptainCommand", new() { ["TargetEntityId"] = _ship.Id, ["CommanderId"] = _officer.Id });
            Assert.That(refused.GetProperty("Accepted").GetBoolean(), Is.False, "not their ship");
        }

        [Test]
        public async Task The_power_order_is_changed_from_the_page_and_a_bad_one_refused()
        {
            using var human = await Join(_human);
            Accepted(await Command(human, "SetShipPowerPriorityCommand", new() { ["TargetEntityId"] = _ship.Id, ["Order"] = new[] { "MustRun", "BatteryDischarge", "Loads", "BatteryCharge" } }));
            await human.Send("time", new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromHours(1)));
            await human.Until(f => f.ToString().Contains("\"PriorityOrder\":[\"MustRun\",\"BatteryDischarge\",\"Loads\",\"BatteryCharge\"]"), "the new order");

            var bad = await Command(human, "SetShipPowerPriorityCommand", new() { ["TargetEntityId"] = _ship.Id, ["Order"] = new[] { "Loads", "MustRun" } });
            Assert.That(bad.GetProperty("Accepted").GetBoolean(), Is.False);
        }

        [Test]
        public async Task A_fleet_is_formed_and_the_ship_moved_into_it_and_renamed_from_the_page()
        {
            using var human = await Join(_human);
            Accepted(await Command(human, "CreateFleetCommand", new() { ["TargetEntityId"] = _human, ["SystemId"] = _game.Systems[0].ID }));
            await human.Send("time", new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromHours(1)));
            var fleets = (await human.Event("FleetsChanged", e => e.GetProperty("Fleets").GetArrayLength() > 0)).GetProperty("Fleets");
            int fleet = fleets[fleets.GetArrayLength() - 1].GetProperty("Id").GetInt32();

            Accepted(await Command(human, "ReassignShipCommand", new() { ["TargetEntityId"] = _ship.Id, ["ToFleetId"] = fleet }));
            Accepted(await Command(human, "RenameCommand", new() { ["TargetEntityId"] = _ship.Id, ["NewName"] = "Renamed Hull" }));
            Accepted(await Command(human, "SetFlagshipCommand", new() { ["TargetEntityId"] = fleet, ["ShipId"] = _ship.Id }));
            await human.Send("time", new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromHours(1)));
            await human.Event("FleetsChanged", e => e.GetProperty("Fleets").EnumerateArray().Any(f => f.GetProperty("Id").GetInt32() == fleet
                && f.GetProperty("FlagshipId").ValueKind == JsonValueKind.Number && f.GetProperty("FlagshipId").GetInt32() == _ship.Id
                && f.GetProperty("Ships").EnumerateArray().Any(s => s.GetProperty("Name").GetString() == "Renamed Hull")));

            Accepted(await Command(human, "DisbandFleetCommand", new() { ["TargetEntityId"] = fleet }));
        }
    }
}
