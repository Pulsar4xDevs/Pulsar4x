using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Movement;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Planetfall, missiles at roofs, and lasers in smoke, as a player of the Ground Combat Test start orders and sees them, drawn without a display.</summary>
[TestFixture]
[NonParallelizable]
public class PlanetfallWindowTests
{
    static void Run(Game game, TimeSpan time)
    {
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + time);
        Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.ExceptionText ?? "");
    }

    static (Game Game, int Faction) Start()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.GroundCombatTest", NewGameRequests.DefaultMasterSeed);
        created.Game.Settings.EnforceSingleThread = true;
        return (created.Game, created.Faction.Id);
    }

    static void Order(HeadlessClient screen, GameCommand command)
    {
        var result = screen.Client.SubmitCommandAsync(command).Result;
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
    }

    static GroundClashPlayer Player() => (GroundClashPlayer)typeof(GroundBattleWindow).GetField("_player", HeadlessClient.Any)!.GetValue(GroundBattleWindow.GetInstance())!;

    static GroundBattle Battle(Game game) => game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<GroundBattleDB>()).Single().Blob<GroundBattleDB>().Battle;

    /// <param name="x">Where the button is across the panel: Land, and Drop Pods beside it.</param>
    [TestCase(265, "is landing on Earth")]
    [TestCase(335, "is dropping on Earth")]
    public void LandAndDropPods_AreClickedInThePanel_AndEmbarkIsThere(float x, string doing)
    {
        var (game, faction) = Start();
        using var screen = new HeadlessClient(game, faction);
        var forces = GroundForcesWindow.GetInstance();
        FunctionBar.GetInstance().SetActive();
        forces.Open("");
        screen.Frame(3);
        var view = screen.Client.GetGroundForces();
        var ship = view.TroopShips.Single();
        Assert.That((ship.BodyName, ship.NoLanding, ship.TakenKg > 0 && ship.TakenKg < ship.RoomKg), Is.EqualTo(("Earth", "", true)));
        Assert.That(ship.Landings.Count(l => l.LandRefusal == "" && l.DropRefusal == ""), Is.GreaterThan(0));
        Assert.That(ship.Landings.Single(l => l.Name.EndsWith("(hostile)")).LandRefusal, Does.StartWith("The enemy is within "));
        var guard = view.Armies.Single(a => a.Name == GroundCombatTestStart.PlayerGuard);
        Assert.That(guard.Ships.Single(s => s.ShipId == ship.ShipId).Refusal, Is.Empty);
        Assert.That(guard.BerthKg, Is.GreaterThan(1000));

        // Up the column that the button is in, till the troops are off. What opens on the way closes again with the next click.
        for (float y = 840; y > 200 && screen.Client.GetGroundForces().Flights.Count == 0; y -= 8)
            screen.Click(x, y);
        Assert.That(screen.Client.GetGroundForces().Flights.SingleOrDefault()?.Doing, Is.EqualTo(doing));
        screen.Frame(3);
        Assert.That(screen.Client.GetGroundForces().TroopShips, Is.Empty, "they have left the ship");
        Run(game, TimeSpan.FromMinutes((x < 300 ? game.GroundCombat.Rules.Planetfall!.LanderMinutes : game.GroundCombat.Rules.Planetfall!.PodMinutes) + 1));
        Assert.That(screen.Client.GetGroundForces().Armies.Select(a => a.Name), Has.Member(GroundCombatTestStart.ShipName + " landing force"));

        Order(screen, new EmbarkArmyCommand(ship.ShipId, guard.Id));
        screen.Frame(3);
        Assert.That(screen.Client.GetGroundForces().Flights.Single().Doing, Is.EqualTo("goes aboard " + GroundCombatTestStart.ShipName));
        Run(game, TimeSpan.FromMinutes(game.GroundCombat.Rules.Planetfall!.EmbarkMinutes + 1));
        screen.Frame(3);
        Assert.That(screen.Client.GetGroundForces().TroopShips.Single().Groups.Sum(g => g.Count), Is.EqualTo(guard.Groups.Sum(g => g.Count)));
        screen.Frame(3);
        forces.SetActive(false);
    }

    [Test]
    public void AShipsMissiles_ComeDownOnTheBattle_AtWhatTheyWereToldTo_AndThePlaybackShowsRoofsAndSmoke()
    {
        var (game, faction) = Start();
        using var screen = new HeadlessClient(game, faction);
        var forces = screen.Client.GetGroundForces();
        var fleet = forces.Fleets.Single(f => f.Name == GroundCombatTestStart.FleetName);
        Assert.That((fleet.CanSupport, fleet.HasMissiles), Is.EqualTo((true, true)));
        int battle = forces.Battles.Single().Id;
        Order(screen, new SupportGroundBattleCommand(fleet.Id, battle) { Profile = AttackProfile.BunkerBuster });
        Order(screen, new SupportGroundBattleCommand(fleet.Id, battle) { Profile = AttackProfile.TopAttack });
        fleet = screen.Client.GetGroundForces().Fleets.Single(f => f.Id == fleet.Id);
        Assert.That((fleet.SupportsBattleId, fleet.Profile), Is.EqualTo((battle, AttackProfile.TopAttack)));

        var window = GroundBattleWindow.GetInstance();
        window.Open(battle, 0);
        screen.Frame(3);
        var clash = Player().Clash;
        Assert.That(clash.Smoke, Is.Not.Empty);
        Assert.That(clash.Fire.Any(f => f.BeamShare is > 0 and < 1), Is.True);
        Assert.That(clash.Fire.Any(f => f.FromAbove), Is.True);
        for (int beat = 0; beat < clash.Beats; beat++)
        {
            Player().Seek(beat + 0.3);
            screen.Frame();
        }
        window.SetActive(false);

        var strikes = Battle(game).StrikeLedger;
        for (int i = 0; i < 40 && !strikes.Any(s => s.Weapon == "Ground Attack Missile"); i++)
            Run(game, TimeSpan.FromMinutes(5));
        var missiles = strikes.Where(s => s.Weapon == "Ground Attack Missile").ToList();
        TestContext.Out.WriteLine(string.Join("\n", missiles.Select(m => $"{m.At:HH:mm:ss} {m.Profile}, {m.BlastKg:0.0} kg at {m.SpeedMs:0} m/s and {m.AngleDeg:0} degrees, {m.ScatterM.Length:0} m off")));
        Assert.That(missiles, Is.Not.Empty.And.All.Matches<StrikeEntry>(m => m.Profile == AttackProfile.TopAttack && m.BlastKg > 0));
        Assert.That(strikes.Where(s => s.Weapon != "Ground Attack Missile"), Is.Not.Empty.And.All.Matches<StrikeEntry>(s => s.Profile == AttackProfile.Direct), "a gun has no aim point");
    }

    /// <summary>Pictures for looking at, in the folder for temporary files. It checks nothing.</summary>
    [Test, Explicit, Category("Slow")]
    public void Draw()
    {
        var (game, faction) = Start();
        using var screen = new HeadlessClient(game, faction);
        void Save(string name) => screen.Save(Path.Combine(Path.GetTempPath(), $"ground-p2s4-{name}.png"));
        FunctionBar.GetInstance().SetActive();
        var forces = GroundForcesWindow.GetInstance();
        var window = GroundBattleWindow.GetInstance();
        void Show(string name)
        {
            forces.Open("");
            screen.Frame(5);
            Save(name);
            forces.SetActive(false);
        }
        void Clash(int battle, int clash, string name)
        {
            window.Open(battle, clash);
            screen.Frame(3);
            var view = Player().Clash;
            typeof(GroundBattleWindow).GetField("_sight", HeadlessClient.Any)!.SetValue(window, 1);
            int laser = view.Fire.Where(f => f.BeamShare != null).OrderBy(f => f.BeamShare).Select(f => f.Beat).DefaultIfEmpty(-1).First(), roof = view.Fire.Where(f => f.FromAbove).Select(f => f.Beat).DefaultIfEmpty(-1).First(),
                strike = view.Strikes.Where(s => s.Profile != AttackProfile.Direct).Select(s => s.Beat).DefaultIfEmpty(-1).First();
            TestContext.Out.WriteLine($"{name}: laser in smoke at beat {laser}, missile from above {roof}, missile from orbit {strike}; {string.Join(", ", view.Strikes.GroupBy(s => s.Profile).Select(s => $"{s.Count()} {s.Key}"))}");
            foreach (var line in view.Log.Where(l => l.Text.Contains("from above") || l.Text.Contains("lays smoke") || l.Text.Contains("light gets")).GroupBy(l => l.Text.Contains("from above") ? 0 : l.Text.Contains("lays") ? 1 : 2).SelectMany(g => g.Take(4)))
                TestContext.Out.WriteLine($"  {line.Beat}: {line.Text}");
            foreach (var (what, beat) in new[] { ("smoke", laser), ("roof", roof), ("orbit", strike) })
                if (beat >= 0)
                {
                    Player().Seek(beat + 0.3);
                    // Close by what the picture is of.
                    var (x, y) = what == "orbit" ? view.Strikes.Where(s => s.Beat == beat && s.Profile != AttackProfile.Direct).Select(s => (s.XM, s.YM)).First()
                        : view.Fire.Where(f => f.Beat == beat && (what == "smoke" ? f.BeamShare != null : f.FromAbove)).Select(f => (view.Frames[beat][f.To].XM, view.Frames[beat][f.To].YM)).First();
                    typeof(GroundBattleWindow).GetField("_middle", HeadlessClient.Any)!.SetValue(window, new System.Numerics.Vector2((float)(x / view.Map.LengthM), (float)(y / view.Map.WidthM)));
                    typeof(GroundBattleWindow).GetField("_zoom", HeadlessClient.Any)!.SetValue(window, 3f);
                    screen.Frame(4);
                    Save($"{name}-{what}");
                }
            window.SetActive(false);
        }

        Show("forces-ready");
        var view = screen.Client.GetGroundForces();
        var battle = view.Battles.Single();
        Clash(battle.Id, 0, "clash1");
        Order(screen, new SupportGroundBattleCommand(view.Fleets.Single(f => f.Name == GroundCombatTestStart.FleetName).Id, battle.Id) { Profile = AttackProfile.TopAttack });
        var ship = view.TroopShips.Single();
        var camp = ship.Landings.First(l => l.Name.EndsWith("(hostile)"));
        Order(screen, new DropPodAssaultCommand(ship.ShipId, camp.LatitudeDeg, camp.LongitudeDeg));
        Order(screen, new EmbarkArmyCommand(ship.ShipId, view.Armies.Single(a => a.Name == GroundCombatTestStart.PlayerGuard).Id));
        Run(game, TimeSpan.FromMinutes(2));
        Show("forces-under-way");
        Run(game, TimeSpan.FromMinutes(12));
        Show("forces-pods-down");
        Run(game, TimeSpan.FromHours(4.2));
        Show("forces-after");
        Clash(battle.Id, 1, "clash2");
    }
}
