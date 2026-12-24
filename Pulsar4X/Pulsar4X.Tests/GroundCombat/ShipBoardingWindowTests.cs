using System;
using System.IO;
using System.Linq;
using System.Numerics;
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

/// <summary>Boarding as a player of the Ground Combat Test start orders and sees it, drawn without a display.</summary>
[TestFixture]
[NonParallelizable]
public class ShipBoardingWindowTests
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

    static InteriorPlayer Player() => (InteriorPlayer)typeof(GroundSiegeWindow).GetField("_player", HeadlessClient.Any)!.GetValue(GroundSiegeWindow.GetInstance())!;

    static void AssertClear(GroundInteriorView view, Vector2 size)
    {
        var layout = new InteriorLayout(view, default, size);
        for (int a = 0; a < layout.Rooms.Length; a++)
        {
            var room = layout.Rooms[a];
            Assert.That(room.Centre.X - room.Half.X >= 0 && room.Centre.X + room.Half.X <= size.X && room.Centre.Y - room.Half.Y >= 0 && room.Centre.Y + room.Half.Y <= size.Y, Is.True, "all of it is in the picture");
            Assert.That(room.Half.X * 2, Is.GreaterThanOrEqualTo(InteriorLayout.Token.X + 10), $"{view.Rooms[a].Name} has room for a group");
            Assert.That(room.Half.Y * 2, Is.GreaterThanOrEqualTo(34 + InteriorLayout.Token.Y), $"{view.Rooms[a].Name} has room for its name and a group");
            for (int b = a + 1; b < layout.Rooms.Length; b++)
            {
                var apart = Vector2.Abs(room.Centre - layout.Rooms[b].Centre) - room.Half - layout.Rooms[b].Half;
                Assert.That(MathF.Max(apart.X, apart.Y), Is.GreaterThanOrEqualTo(8), $"{view.Rooms[a].Name} and {view.Rooms[b].Name} are apart");
            }
        }
        Assert.That(layout.Passages, Has.Length.EqualTo(view.Passages.Count));
        foreach (var frame in view.Frames)
            foreach (var (at, group) in layout.Places(frame).Zip(frame.Groups))
                Assert.That(group.Room < 0 ? layout.Rooms.All(r => !r.Contains(at)) : layout.Rooms[group.Room].Contains(at), Is.True, "everybody is drawn where they are");
    }

    [Test]
    public void BoardShip_IsOrderedAndWatched_LiveAndPlayedBack()
    {
        var (game, faction) = Start();
        using var screen = new HeadlessClient(game, faction);
        var before = screen.Client.GetGroundForces();
        var ship = before.TroopShips.Single();
        Assert.That((ship.Name, ship.Doing, ship.BoardsId), Is.EqualTo((GroundCombatTestStart.ShipName, "aboard", -1)));
        var target = ship.Targets.Single(t => t.Name == GroundCombatTestStart.EnemyShipName);
        Assert.That(target.Refusal, Is.Empty);
        Assert.That(target.DistanceKm, Is.InRange(10, 200));
        Assert.That(before.Sieges.Any(s => s.IsShip), Is.False);
        var forces = GroundForcesWindow.GetInstance();
        forces.Open("");
        screen.Frame(3);

        Assert.That(screen.Client.SubmitCommandAsync(new BoardShipCommand(ship.ShipId, ship.ShipId)).Result.RejectionReason, Is.EqualTo("That ship is not hostile."));
        var order = screen.Client.SubmitCommandAsync(new BoardShipCommand(ship.ShipId, target.ShipId)).Result;
        Assert.That(order.Accepted, Is.True, order.RejectionReason);
        Assert.That(screen.Client.GetGroundForces().TroopShips.Single().Doing, Does.StartWith("on their way to board " + GroundCombatTestStart.EnemyShipName));
        Run(game, TimeSpan.FromMinutes(game.GroundCombat.Rules.Boarding!.TransitMinutes + 1.6));
        screen.Frame(3);
        Assert.That(screen.Client.GetGroundForces().TroopShips.Single().Doing, Is.EqualTo("fighting inside " + GroundCombatTestStart.EnemyShipName));
        forces.SetActive(false);

        var siege = screen.Client.GetGroundForces().Sieges.Single(s => s.IsShip);
        Assert.That((siege.ColonyId, siege.Over, siege.YourSide, siege.BodyName), Is.EqualTo((target.ShipId, false, (int?)0, "Earth")));
        var window = GroundSiegeWindow.GetInstance();
        window.Open(target.ShipId);
        screen.Frame(3);
        Assert.That((Player().Follows, Player().AtEnd, Player().View.IsShip), Is.EqualTo((true, true, true)));
        Assert.That(Player().View.Rooms, Has.Count.GreaterThan(4));
        Assert.That(Player().View.Rooms.Any(r => r.Objective), Is.True);

        for (int i = 0; i < 70 && !screen.Client.GetGroundForces().Sieges.Single(s => s.IsShip).Over; i++)
            Run(game, TimeSpan.FromMinutes(1));
        window.Open(target.ShipId);
        var view = Player().View;
        TestContext.Out.WriteLine($"{view.State} after {view.Beats} beats, {view.Rooms.Count} rooms, {view.Charges.Count} charges, {view.Shots.Count} shots");
        Assert.That((view.Over, view.Now), Is.EqualTo((true, (InteriorFrame?)null)));
        Assert.That(view.Beats, Is.GreaterThan(5), "there is something to watch");
        Assert.That(view.Charges, Is.Not.Empty);
        Assert.That(view.Log.Any(l => l.Text.Contains("building") || l.Text.Contains("colony")), Is.False);
        AssertClear(view, new Vector2(800, 600));
        Player().Play();
        screen.Frame(90);
        Assert.That(Player().At, Is.GreaterThan(1));
        for (int beat = 0; beat < view.Beats; beat++)
        {
            Player().Seek(beat + 0.3);
            screen.Frame();
        }
        window.SetActive(false);
        forces.Open("");
        screen.Frame(3);
        forces.SetActive(false);
    }

    /// <summary>Every class of ship that people can fight in, large ones with many compartments too, has a picture in which nothing is hidden.</summary>
    [Test]
    public void TheRoomsOfEveryShip_AreApart()
    {
        var (game, factionId) = Start();
        var faction = game.Factions[factionId];
        var rolling = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipTroopsDB>()).First(s => s.FactionOwnerID == factionId);
        int most = 0;
        foreach (var design in faction.Blob<FactionInfoDB>().ShipDesigns.Values.ToList())
        {
            var ship = ShipFactory.CreateShip(design, faction, rolling.Blob<PositionDB>().Parent!, design.Name);
            if (ShipBoarding.MapOf(ship) is not { } map)
                continue;
            most = Math.Max(most, map.Rooms.Count);
            TestContext.Out.WriteLine($"{design.UniqueID}: {map.Rooms.Count} rooms, {map.Passages.Count} passages");
            AssertClear(ViewOf(map), new Vector2(790, 540));
        }
        Assert.That(most, Is.GreaterThan(4));

        // A very long one: forty compartments in three rows.
        var rooms = Enumerable.Range(0, 40).Select(i => new InteriorRoomView(i, $"Compartment {i}", 40 + i * i, i / 3 * 6, i % 3 * 4 - 4, i == 39)).ToList();
        var passages = rooms.Skip(1).Select(r => new InteriorPassageView(r.Id - 1, r.Id - 1, r.Id, true)).Append(new InteriorPassageView(39, 0, -1, true)).ToList();
        AssertClear(GroundInteriorView.None(1, "") with { IsShip = true, Rooms = rooms, Passages = passages }, new Vector2(790, 540));
    }

    static GroundInteriorView ViewOf(InteriorMap map) => GroundInteriorView.None(1, "") with
    {
        IsShip = true, Rooms = map.Rooms.Select(r => new InteriorRoomView(r.Id, r.Name, r.VolumeM3, r.CentreM.X, r.CentreM.Y, r.Objective)).ToList(),
        Passages = map.Passages.Select(p => new InteriorPassageView(p.Id, p.RoomA, p.RoomB, p.Kind == Pulsar4X.Blueprints.PassageKind.Door)).ToList(),
    };

    /// <summary>Pictures of the boarding, in the folder for temporary files. It checks nothing, it is for looking at.</summary>
    [Test, Explicit, Category("Slow")]
    public void Draw()
    {
        var (game, faction) = Start();
        using var screen = new HeadlessClient(game, faction);
        void Save(string name) => screen.Save(Path.Combine(Path.GetTempPath(), $"ground-p2s3-{name}.png"));
        FunctionBar.GetInstance().SetActive();
        var forces = GroundForcesWindow.GetInstance();
        forces.Open("");
        screen.Frame(5);
        Save("forces-ready");
        var ship = screen.Client.GetGroundForces().TroopShips.Single();
        int target = ship.Targets.First(t => t.Refusal.Length == 0).ShipId;
        Assert.That(screen.Client.SubmitCommandAsync(new BoardShipCommand(ship.ShipId, target)).Result.Accepted, Is.True);
        Run(game, TimeSpan.FromMinutes(game.GroundCombat.Rules.Boarding!.TransitMinutes + 1.6));
        forces.Open("");
        screen.Frame(5);
        Save("forces-live");
        forces.SetActive(false);
        var window = GroundSiegeWindow.GetInstance();
        window.Open(target);
        screen.Frame(5);
        Save("live");
        for (int i = 0; i < 70 && !screen.Client.GetGroundForces().Sieges.Single(s => s.IsShip).Over; i++)
            Run(game, TimeSpan.FromMinutes(1));
        window.Open(target);
        var view = Player().View;
        foreach (var line in view.Log)
            TestContext.Out.WriteLine($"{line.Beat}: {line.Text}");
        for (int beat = 0; beat < view.Beats; beat++)
        {
            Player().Seek(beat + 0.35);
            screen.Frame(3);
            Save($"beat-{beat:00}");
        }
        Player().Seek(view.Beats);
        screen.Frame(3);
        Save("end");
        window.SetActive(false);
        forces.Open("");
        screen.Frame(5);
        Save("forces-after");
    }
}
