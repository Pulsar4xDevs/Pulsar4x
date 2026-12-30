using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests.GroundCombat;

public partial class ArmyTests
{
    /// <summary>The cutaway of a building that is fought over: live, played back, and as it is afterwards.</summary>
    [Test]
    public void TheSiegeWindow_FollowsAnAssault_PlaysItBack_AndShowsTheRuins()
    {
        var world = new World(_start);
        var (colony, army) = OnTheMoon(world, Company);
        world.Run(TimeSpan.FromSeconds(63));
        Assert.That(Fight(colony).Over, Is.False);
        using var screen = new HeadlessClient(world.Game, army.FactionOwnerID);
        var forces = GroundForcesWindow.GetInstance();
        forces.Open("");
        screen.Frame(3);
        forces.SetActive(false);

        var window = GroundSiegeWindow.GetInstance();
        InteriorPlayer Player() => (InteriorPlayer)typeof(GroundSiegeWindow).GetField("_player", HeadlessClient.Any)!.GetValue(window)!;
        window.Open(colony.Id);
        screen.Frame(3);
        int fought = Player().View.Beats;
        Assert.That((Player().Follows, Player().AtEnd, fought), Is.EqualTo((true, true, Fight(colony).Fight!.Beat)));
        var view = Player().View;
        var layout = new InteriorLayout(view, default, new System.Numerics.Vector2(800, 600));
        Assert.That(layout.Rooms.All(r => r.Centre.X - r.Half.X >= 0 && r.Centre.X + r.Half.X <= 800 && r.Centre.Y - r.Half.Y >= 0 && r.Centre.Y + r.Half.Y <= 600), Is.True, "all of it is in the picture");
        foreach (var frame in view.Frames)
            foreach (var (at, group) in layout.Places(frame).Zip(frame.Groups))
                Assert.That(group.Room < 0 ? layout.Rooms.All(r => !r.Contains(at)) : layout.Rooms[group.Room].Contains(at), Is.True, "everybody is drawn where they are");

        // It goes on as the clock does.
        world.Run(TimeSpan.FromSeconds(60));
        typeof(GroundSiegeWindow).GetField("_asked", HeadlessClient.Any)!.SetValue(window, 0L);
        screen.Frame(3);
        Assert.That(Player().View.Beats, Is.GreaterThan(fought));
        Assert.That(Player().At, Is.GreaterThan(fought), "the new beats are played");

        world.Run(TimeSpan.FromHours(1), 4);
        window.Open(colony.Id);
        Assert.That(Player().At, Is.Zero, "a fight that is over is shown from its beginning");
        Player().Play();
        screen.Frame(90);
        Assert.That(Player().At, Is.GreaterThan(1));
        foreach (var charge in Player().View.Charges)
        {
            Player().Seek(charge.Beat + 0.3);
            screen.Frame();
        }
        Player().Seek(Player().View.Beats);
        screen.Frame();
        window.Open(colony.Id, now: true);
        screen.Frame(3);
        Assert.That(Player().View.Now!.Passages.Any(p => p.State == InteriorDoor.Breached), Is.True);
        window.SetActive(false);
        forces.Open("");
        screen.Frame(3);
        forces.SetActive(false);
    }

    /// <summary>Both windows drawn without a display over a battle that was fought.</summary>
    [Test]
    public void TheWindows_DrawABattle_AndAHitClickedInTheLog_IsFiredAgain()
    {
        var world = new World(_start).War();
        world.Run(TimeSpan.FromDays(2));
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var client = screen.Client;
        var openBefore = GroundBattleWindow.OpenHit3D;
        try
        {
            FunctionBar.GetInstance().SetActive();
            var forces = GroundForcesWindow.GetInstance();
            foreach (var view in Enum.GetValues<GroundForcesWindow.View>())
            {
                forces.Open(view);
                screen.Frame(3);
            }
            forces.SetActive(false);

            var opened = new List<(int Target, long Sequence)>();
            GroundBattleWindow.OpenHit3D = (target, at, sequence) =>
            {
                opened.Add((target, sequence));
                DamageReplayWindow.OpenIn3D(target, at, sequence);
            };
            var playback = GroundBattleWindow.GetInstance();
            playback.Open(client.GetGroundForces().Battles[0].Id, 0);
            var player = (GroundClashPlayer)typeof(GroundBattleWindow).GetField("_player", HeadlessClient.Any)!.GetValue(playback)!;
            player.Seek(player.Clash.Fire.First(f => f.Hits > 0).Beat + 0.5);
            foreach (int sight in new[] { 1, 0 })
            {
                typeof(GroundBattleWindow).GetField("_sight", HeadlessClient.Any)!.SetValue(playback, sight);
                screen.Frame(3);
                Assert.That(player.SeenBy, Is.EqualTo(sight == 0 ? client.GetGroundForces().Battles[0].YourSide!.Value : (int?)null));
            }
            typeof(GroundBattleWindow).GetField("_onlyHits", HeadlessClient.Any)!.SetValue(playback, true);
            screen.Frame(3);
            // Down the log, till a hit is met.
            for (float y = 480; y < 820 && opened.Count == 0; y += 9)
                screen.Click(1100, y);
            Assert.That(opened, Has.Count.EqualTo(1));
            Assert.That(world.Game.Damage.Replays.Snapshot().Any(r => r.TargetId == opened[0].Target && r.Sequence == opened[0].Sequence), Is.True, "the viewer finds it");
            screen.Frame(20);
            var viewer = DamageReplayWindow.GetInstance();
            Assert.That(typeof(DamageReplayWindow).GetField("_xrayTabShown", HeadlessClient.Any)!.GetValue(viewer), Is.True, "it shows it in 3D");
            Assert.That(typeof(DamageReplayWindow).GetField("_selectedSequence", HeadlessClient.Any)!.GetValue(viewer), Is.EqualTo(opened[0].Sequence));
            viewer.SetActive(false);
            screen.Frame();
            player.Play();
            screen.Frame(90);
            Assert.That(player.At, Is.GreaterThan(0.5));
        }
        finally
        {
            GroundBattleWindow.OpenHit3D = openBefore;
        }
    }
}
