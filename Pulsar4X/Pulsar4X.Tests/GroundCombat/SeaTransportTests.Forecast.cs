using System;
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What the player is told of a crossing before it is ordered (<see cref="MarchForecast"/>).</summary>
public partial class SeaTransportTests
{
    [Test]
    public void AForecast_SaysThatTheSeaIsInTheWay_AndTheOrderIsRefusedForTheSameReason()
    {
        var world = Load();
        var army = Put(world, Inland, "Expedition", Company);
        var march = MarchForecast.Of(army, world.Colony("Blue home"));
        var (colour, line, more) = MarchForecasts.Text(march);
        TestContext.Out.WriteLine(line + "\n" + more);
        Assert.That((colour, line), Is.EqualTo((Kit.Danger, "Can't get there: the sea is in the way.")));
        Assert.That(more, Does.StartWith("You have no sea transports on ").And.Contain("Raise a Transport flotilla first."));
        Assert.That(GroundArmies.Order(army, Island), Does.EndWith(more[1..]));

        using var screen = new HeadlessClient(world.Game, army.FactionOwnerID, 1500, 1100);
        FunctionBar.GetInstance().SetActive();
        GroundForcesSource.Refresh();
        var window = GroundForcesWindow.GetInstance();
        ((System.Collections.Generic.Dictionary<int, int>)typeof(GroundForcesWindow).GetField("_goals", HeadlessClient.Any)!.GetValue(window)!)[army.Id] = world.Colony("Blue home").Id;
        window.Open(GroundForcesWindow.View.Overview);
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 3000)
        {
            screen.FrameUnseen();
            Thread.Sleep(50);
        }
        screen.Frame(2);
        if (TestContext.Parameters["MarchPictures"] is { } folder)
            screen.Save(System.IO.Path.Combine(folder, "march-sea.png"));
    }

    [Test]
    public void AForecast_OfACrossing_IsRight_BeforeIt_OnTheWay_AndAboard()
    {
        var world = Load();
        var (army, _) = Pair(world);
        var goal = world.Colony("Blue home");
        MarchForecast_Is(world, army, goal, out var arrives);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        // While it goes aboard, and at sea, the same order comes to the same.
        RunUntil(world, () => Boards(army));
        MarchForecast_Is(world, army, goal, out var boarding);
        Assert.That(boarding, Is.EqualTo(arrives).Within(TimeSpan.FromMinutes(5)));
        RunUntil(world, () => Db(army).Aboard);
        MarchForecast_Is(world, army, goal, out var atSea);
        Assert.That(atSea, Is.EqualTo(arrives).Within(TimeSpan.FromHours(2)), "from the middle of the sea the way is another one by a little");
        RunUntil(world, () => !Db(army).Aboard);
        RunUntil(world, () => !Db(army).Marching);
        Assert.That(Db(army).RouteStarted, Is.EqualTo(arrives).Within(TimeSpan.FromMinutes(5)));
    }

    static void MarchForecast_Is(ArmyTests.World world, Pulsar4X.Engine.Entity army, Pulsar4X.Engine.Entity goal, out DateTime arrives)
    {
        var watch = Stopwatch.StartNew();
        var march = MarchForecast.Of(army, goal);
        TestContext.Out.WriteLine($"{watch.ElapsedMilliseconds} ms\n{MarchForecasts.Text(march).Line}\n{MarchForecasts.Text(march).More}\n{MarchForecasts.Details(march)}\n");
        Assert.That((march.Refusal, march.Flotilla), Is.EqualTo(("", "Flotilla")));
        Assert.That(march.SeaKm, Is.GreaterThan(100));
        arrives = march.Arrives;
    }
}
