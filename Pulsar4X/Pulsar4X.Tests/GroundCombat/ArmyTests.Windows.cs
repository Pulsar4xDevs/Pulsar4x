using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests.GroundCombat;

public partial class ArmyTests
{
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
