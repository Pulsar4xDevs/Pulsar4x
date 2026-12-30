using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Energy;
using Pulsar4X.Storage;
using Pulsar4X.Tests.GroundCombat;

namespace Pulsar4X.Tests;

/// <summary>The Power window (docs/design/ui-power-window.md).</summary>
[TestFixture]
public class PowerPanelTests
{
    // ---- The words ----------------------------------------------------------------------------------------------------

    static ColonyPowerView Colony(double makes, double needs, double stored = 0, bool solar = false, double gets = 1, double flatOut = 0)
        => new("electricity", needs, makes, makes, 1, 1000, 0, 0,
            new[] { new ColonyPowerConsumerRow("factory", "Factory", "Industry", 4, 1, needs, flatOut) },
            new[] { new ColonyPowerPlantRow("plant", "Plant", solar ? "Solar" : "Fuel", 1, makes, makes, null, 0, 0, null) },
            new[] { new ColonyPowerTierRow("Industry", 4, needs, gets) }, Array.Empty<ColonyPowerFuelRow>()) { StoredFraction = stored };

    static ShipPowerView Ship(double makes, double needs, double stored = 0) => new(makes, needs, stored, 1000, true);

    [TestCase(0, "0 kW")]
    [TestCase(0.055, "55 W")]
    [TestCase(0.9996, "1 kW")]
    [TestCase(526.844, "527 kW")]
    [TestCase(999.7, "1 MW")]
    [TestCase(4096, "4.1 MW")]
    [TestCase(13800, "13.8 MW")]
    [TestCase(-151960, "-152 MW")]
    public void Figures_AreShort(double kW, string text) => Assert.That(PowerWords.Kw(kW), Is.EqualTo(text));

    [Test]
    public void Colony_StandsAsItsPlantsAndBatteriesSay()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PowerPicture.Of(Colony(100, 60)).State, Is.EqualTo(PowerState.Enough));
            Assert.That(PowerPicture.Of(Colony(60, 100)).State, Is.EqualTo(PowerState.Short));
            Assert.That(PowerPicture.Of(Colony(60, 100, stored: 0.5)).State, Is.EqualTo(PowerState.OnBatteries));
            Assert.That(PowerPicture.Of(Colony(0, 100)).State, Is.EqualTo(PowerState.None));
            Assert.That(PowerPicture.Of(Colony(100, 60, solar: true, gets: 0.5)).State, Is.EqualTo(PowerState.ShortAtNight));
            Assert.That(PowerPicture.Of(Colony(0, 0)).State, Is.EqualTo(PowerState.Enough), "nothing needs power");
        });
    }

    [Test]
    public void AShipOnItsBatteries_IsNotAProblem_AColonyIs()
    {
        Assert.That(PowerPicture.Of(Ship(60, 100, stored: 500)), Has.Property("State").EqualTo(PowerState.OnBatteries).And.Property("NeedsYou").False);
        Assert.That(PowerPicture.Of(Ship(60, 100)), Has.Property("State").EqualTo(PowerState.Short).And.Property("NeedsYou").True);
        Assert.That(PowerPicture.Of(Colony(60, 100, stored: 0.5)).NeedsYou, Is.True);
        Assert.That(PowerPicture.Of(Ship(60, 5) with { AuxDemand_kW = 10, Charging_kW = 55 }).State, Is.EqualTo(PowerState.Charging));
    }

    [Test]
    public void FlatOut_SpeaksUpOnlyWhenItWouldNotBeEnough()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PowerWords.FlatOut(PowerPicture.Of(Colony(100, 60, flatOut: 90))), Is.Empty, "enough even then");
            Assert.That(PowerWords.FlatOut(PowerPicture.Of(Colony(100, 60, flatOut: 150))), Does.EndWith("150 kW: 50 kW too much."));
            Assert.That(PowerWords.FlatOut(PowerPicture.Of(Colony(100, 60, flatOut: 60))), Is.Empty);
        });
    }

    [Test]
    public void AStoppedPlant_AsksForFuel_NotForAnotherPlant()
    {
        var colony = Colony(0, 100) with
        {
            Plants = new[] { new ColonyPowerPlantRow("plant", "Fission Plant", "Fuel", 1, 0, 100, "Fissile fuels", 1, 0, "Out of fuel") },
            Fuel = new[] { new ColonyPowerFuelRow("fissile-fuels", "Fissile fuels", 1) },
        };
        Assert.That(PowerWords.Advice(PowerPicture.Of(colony))!.Value.Title, Is.EqualTo("Out of fissile fuels"));
        Assert.That(PowerWords.Advice(PowerPicture.Of(Colony(60, 100)))!.Value.Body, Does.Contain("Build another power plant"));
        Assert.That(PowerWords.Advice(PowerPicture.Of(Colony(100, 60))), Is.Null);
    }

    [Test]
    public void BatteriesThatGiveTooLittle_DoNotCoverIt()
    {
        Assert.That(PowerPicture.Of(Colony(60, 100, stored: 0.5) with { MaxDischarge_kW = 10 }).State, Is.EqualTo(PowerState.Short));
        Assert.That(PowerPicture.Of(Colony(60, 100, stored: 0.5) with { MaxDischarge_kW = 50 }).State, Is.EqualTo(PowerState.OnBatteries));
    }

    [Test]
    public void OnBatteries_TheTimeLeft_IsAtWhatIsMissingNow()
    {
        // 500 of 1,000 kJ for the 40 kW that are missing: 12.5 s, whatever the last day's average said.
        var power = Colony(60, 100, stored: 0.5) with { TimeToFullOrEmpty_s = 86400 };
        Assert.That(PowerPicture.Of(power).BatteryTime_s, Is.EqualTo(12.5).Within(1e-9));
    }

    [Test]
    public void Batteries_SayHowLongTheyLast_AndWhatFillsThem()
    {
        string Words(double kW, double full, double limit = 100, double? time = null, bool ship = false, bool solar = false)
            => PowerWords.Batteries(kW, full, 3600 * 24 * 100, limit, 100, time, ship, solar);
        Assert.Multiple(() =>
        {
            Assert.That(Words(0, 1), Is.EqualTo("Could run everything here for 24 hours"));
            Assert.That(Words(0, 1, limit: 50), Is.EqualTo("Could add 50 kW for 2 days"), "no more than they can give at once");
            Assert.That(Words(5, 0.5, time: 7200), Is.EqualTo("Filling up: full in 2 hours"));
            Assert.That(Words(-5, 0.5, time: 7200), Is.EqualTo("In use: empty in 2 hours"));
            Assert.That(Words(0, 0), Does.Contain("there is none here"));
            Assert.That(Words(0, 0, solar: true), Does.Contain("spare solar"));
            Assert.That(Words(0, 0, ship: true), Does.Contain("power to spare"));
        });
    }

    [TestCase("Night (occluded), dawn in 9.4 d", "Night now, sunrise in 9.4 d")]
    [TestCase("Night (occluded), dawn in 0 h", "Night now, sunrise within minutes")]
    [TestCase("Day, sets in 5.2 h", "Day now, sunset in 5.2 h")]
    [TestCase("Night (occluded, no sunrise)", "The sun never reaches it")]
    public void Sun_InEverydayWords(string status, string words) => Assert.That(PowerWords.Sun(status), Is.EqualTo(words));

    [Test]
    public void ADayTheBatteriesCarried_IsNotAShortOne()
    {
        var day = new DateTime(2050, 1, 1);
        // The plants gave 30 of 100: the batteries gave the other 70, or none, or solar power went into them.
        var carried = new ColonyPowerSampleView(day, 100, 150, 30, 0, 0, 70);
        var dark = new ColonyPowerSampleView(day, 100, 150, 30, 0);
        var charging = new ColonyPowerSampleView(day, 100, 150, 130, 0, 30, 0);
        Assert.That(new[] { carried, dark, charging }.Select(PowerWords.WentShort), Is.EqualTo(new[] { false, true, false }));
        Assert.That(PowerWords.Got_kW(dark), Is.EqualTo(30));
    }

    [Test]
    public void AColonyWithNoDaysYet_IsDrawnAsItStands()
    {
        // 100 kW needed: batteries give up to 30 before any fuel is burnt.
        var fresh = Colony(200, 100, stored: 1) with { MaxDischarge_kW = 30, HasDispatched = false };
        var now = ColonyPowerDisplay.Now(fresh);
        Assert.That((now.Made_kW!["plant"], now.Discharge_kW, now.Used_kW![4]), Is.EqualTo((70.0, 30.0, 100.0)));
        // After a daily pass, what that pass did.
        var ran = ColonyPowerDisplay.Now(fresh with { HasDispatched = true, BatteryDischarge_kW = 10,
            Plants = new[] { fresh.Plants[0] with { ActualOutput_kW = 90 } } });
        Assert.That((ran.Made_kW!["plant"], ran.Discharge_kW), Is.EqualTo((90.0, 10.0)));
        Assert.That(PowerWords.WentShort(ran), Is.False);
    }

    [Test]
    public void AShipsUnevenHistory_IsDrawnEvenly()
    {
        var start = new DateTime(2050, 1, 1);
        ShipPowerSampleView Stretch(double from, double to, double engines)
            => new(start.AddHours(from), start.AddHours(to), 0, 0, 0, 0, 0, 0, engines, 0, 0);
        // Ten hours at 10 kW, a second of a warp bubble at 36,000, and ten more hours at 20.
        var even = PowerWords.Even(new[] { Stretch(0, 10, 10), Stretch(10, 10 + 1 / 3600.0, 36000), Stretch(10 + 1 / 3600.0, 20, 20) }, 20);
        Assert.That(even, Has.Count.EqualTo(20));
        Assert.That(even[0].Engines, Is.EqualTo(10).Within(1e-6));
        Assert.That(even[10].Engines, Is.EqualTo(30).Within(0.01), "the bubble's energy over its hour");
        Assert.That(even[^1].Engines, Is.EqualTo(20).Within(1e-6));
        Assert.That(even[^1].To, Is.EqualTo(start.AddHours(20)));
        Assert.That(PowerWords.Even(new[] { Stretch(0, 0.1, 10) }), Has.Count.EqualTo(1), "too short to divide: how it stands");
    }

    [TestCase(250_000_000, "250 GJ")]
    [TestCase(2_800_100, "2.8 GJ")]
    [TestCase(250_000, "250 MJ")]
    public void StoredEnergy_IsInTheRightUnit(double kJ, string text) => Assert.That(Stringify.Energy(kJ, "0.#"), Is.EqualTo(text));

    // ---- Pictures -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Pictures of what the start does not show, in the folder in PULSAR_SHOTS: a colony on its batteries, one short of power, the order to
    /// drag, a hover, and the Power tab of the fleet window.
    /// </summary>
    [Test, Explicit, Category("Slow")]
    public void DrawTrouble()
    {
        string folder = Environment.GetEnvironmentVariable("PULSAR_SHOTS") ?? Path.GetTempPath();
        var (game, faction, _) = LaunchPanelTests.Start();
        var colonies = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyPowerDB>()).Where(c => c.FactionOwnerID == faction.Id).ToList();
        // Two good days, then no fuel: the first colony lives off its batteries, the second has none left and only its solar power.
        static List<PowerPriority> Order(Pulsar4X.Engine.Entity colony)
            => colony.TryGetDataBlob<ColonyPowerDB>(out var power) ? ColonyPowerProcessor.PriorityOrder(power).ToList() : new();
        void Days(int days) => game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(days));
        Days(2);
        foreach (var colony in colonies)
        {
            Assert.That(colony.TryGetDataBlob<CargoStorageDB>(out var store) & faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info)
                & colony.TryGetDataBlob<ColonyPowerDB>(out var power), Is.True);
            var fuel = info!.Data.CargoGoods.GetAny("fissile-fuels")!;
            store!.RemoveCargoByUnit(fuel, store.GetUnitsStored(fuel, false));
            power!.Stored_kJ = colony == colonies[0] ? power.StoreMax_kJ * 4 : 0;
        }
        for (int day = 0; day < 3; day++)
        {
            Days(1);
            // The start runs its days in batches; the history wants each.
            colonies.ForEach(c => ColonyPowerProcessor.RunDay(c));
            // Kept from running dry, for the picture.
            if (colonies[0].TryGetDataBlob<ColonyPowerDB>(out var power))
                power.Stored_kJ = power.StoreMax_kJ * 0.6;
        }
        colonies.ForEach(ColonyPowerProcessor.Recalc);
        using var screen = new HeadlessClient(game, faction.Id, height: 1500);
        FunctionBar.GetInstance().SetActive();
        var panel = PowerPanel.GetInstance();
        void Shot(string name)
        {
            screen.Client.Update();
            screen.Frame(25);
            screen.Save(Path.Combine(folder, name + ".png"));
        }
        panel.Open(colonies[0].Id);
        Shot("trouble-batteries");
        panel.Open(colonies[1].Id);
        Shot("trouble-short");

        var ordering = (HashSet<int>)typeof(PowerCards).GetField("Ordering", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        // The buttons themselves, where the picture before shows them.
        screen.Click(726, 821);
        Assert.That(ordering, Does.Contain(colonies[1].Id), "Change order");
        Shot("order-colony");
        // Mining, the sixth row, dragged to the upper half of life support, the second: it lands above it.
        const float first = 997f, row = 30f;
        var io = ImGuiNET.ImGui.GetIO();
        var before = Order(colonies[1]);
        io.AddMousePosEvent(400, first + 5 * row);
        screen.Frame(2);
        io.AddMouseButtonEvent(0, true);
        screen.Frame(2);
        for (int step = 1; step <= 10; step++)
        {
            io.AddMousePosEvent(400, first + 5 * row - (4 * row + 6) * step / 10);
            screen.Frame(2);
        }
        Shot("order-dragging");
        io.AddMouseButtonEvent(0, false);
        screen.Frame(3);
        Shot("order-dragged");
        var after = before.Where(p => p != PowerPriority.Mining).ToList();
        after.Insert(after.IndexOf(PowerPriority.LifeSupport), PowerPriority.Mining);
        Assert.That(Order(colonies[1]), Is.EqualTo(after), "mining dragged above life support");
        screen.Click(745, 821);
        Assert.That(ordering, Is.Empty, "Done");

        var ship = screen.Client.Galaxy.KnownSystems.Select(s => screen.Client.Galaxy.GetSystem(s.SystemId)).SelectMany(s => s!.Entities)
            .First(e => e.Relation == OwnerRelation.Owned && e.GetView<ShipPowerView>() is { StoreMax_kJ: > 0 });
        panel.Open(ship.Id);
        ordering.Add(ship.Id);
        Shot("order-ship");
        ordering.Clear();
        ImGuiNET.ImGui.GetIO().AddMousePosEvent(400, 420);
        Shot("hover-ship");
        panel.SetActive(false);
        FleetWindow.GetInstance().ShowSummary(ship.Id);
        FleetWindow.GetInstance().SetActive();
        Shot("fleet");
        screen.Click(406, 674);
        Shot("fleet-power");
        FleetWindow.GetInstance().SetActive(false);
    }

    /// <summary>Pictures of a game that has not run yet, and of a colony whose plants make most of what it needs. It checks nothing.</summary>
    [Test, Explicit, Category("Slow")]
    public void DrawFresh()
    {
        string folder = Environment.GetEnvironmentVariable("PULSAR_SHOTS") ?? Path.GetTempPath();
        var (game, faction, _) = LaunchPanelTests.Start();
        var colonies = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyPowerDB>()).Where(c => c.FactionOwnerID == faction.Id).ToList();
        using var screen = new HeadlessClient(game, faction.Id, height: 1200);
        FunctionBar.GetInstance().SetActive();
        var panel = PowerPanel.GetInstance();
        void Shot(string name)
        {
            ImGuiNET.ImGui.GetIO().AddMousePosEvent(1300, 1190);
            screen.Client.Update();
            screen.Frame(25);
            screen.Save(Path.Combine(folder, name + ".png"));
        }
        panel.Open(colonies[0].Id);
        Shot("fresh-colony");
        var ship = screen.Client.Galaxy.KnownSystems.Select(s => screen.Client.Galaxy.GetSystem(s.SystemId)).SelectMany(s => s!.Entities)
            .First(e => e.Relation == OwnerRelation.Owned && e.GetView<ShipPowerView>() is { StoreMax_kJ: > 0 });
        panel.Open(ship.Id);
        Shot("fresh-ship");
        panel.SetActive(false);

        // The bar alone, from plenty to nothing.
        ImGuiNET.ImGui.GetIO().AddMousePosEvent(1300, 1190);
        FunctionBar.GetInstance().SetActive(false);
        screen.Map = _ =>
        {
            ImGuiNET.ImGui.SetNextWindowPos(new System.Numerics.Vector2(20, 20));
            ImGuiNET.ImGui.SetNextWindowSize(new System.Numerics.Vector2(600, 700));
            ImGuiNET.ImGui.Begin("bars");
            int id = 0;
            foreach (var p in new[] { Colony(100, 30), Colony(100, 96), Colony(75, 100, stored: 0.5), Colony(75, 100), Colony(97, 100), Colony(97, 100, stored: 0.5), Colony(5, 100), Colony(0, 100), Colony(0, 0), Colony(100, 60, solar: true, gets: 0.5) })
            {
                ImGuiNET.ImGui.PushID(id++);
                PowerCards.Overview(PowerPicture.Of(p), "");
                ImGuiNET.ImGui.PopID();
            }
            ImGuiNET.ImGui.End();
        };
        screen.Frame(3);
        screen.Map = null;
        screen.Save(Path.Combine(folder, "bars.png"));
    }

    /// <summary>Pictures of the Power window on the start's colonies and a ship, narrow and wide, in the folder in PULSAR_SHOTS. It checks nothing.</summary>
    [Test, Explicit, Category("Slow")]
    public void Draw()
    {
        string folder = Environment.GetEnvironmentVariable("PULSAR_SHOTS") ?? Path.GetTempPath();
        var (game, faction, colony) = LaunchPanelTests.Start();
        // The plants and the batteries have their first daily pass, and the history a few days.
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(12));
        using var screen = new HeadlessClient(game, faction.Id, height: 1200);
        FunctionBar.GetInstance().SetActive();
        var panel = PowerPanel.GetInstance();
        var mine = screen.Client.Galaxy.KnownSystems.Select(s => screen.Client.Galaxy.GetSystem(s.SystemId)).Where(s => s != null)
            .SelectMany(s => s!.Entities).Where(e => e.Relation == OwnerRelation.Owned).ToList();
        foreach (var e in mine.Where(e => e.GetView<ColonyPowerView>() != null || e.GetView<ShipPowerView>() != null))
            TestContext.Out.WriteLine($"{e.Id} {e.Kind} {e.GetView<NameView>()?.Name}");
        var ship = mine.FirstOrDefault(e => e.GetView<ShipPowerView>() is { StoreMax_kJ: > 0 }) ?? mine.FirstOrDefault(e => e.GetView<ShipPowerView>() != null);
        var colonies = mine.Where(e => e.GetView<ColonyPowerView>() != null).ToList();
        foreach (bool wide in new[] { false, true })
        {
            DockLayout.Wide = wide;
            foreach (var place in colonies.Append(ship).Where(e => e != null))
            {
                panel.Open(place!.Id);
                ImGuiNET.ImGui.GetIO().AddMousePosEvent(1300, 1190);
                screen.Client.Update();
                screen.Frame(25);
                string name = (place.GetView<NameView>()?.Name ?? "x").Replace(' ', '-').Replace('/', '-');
                screen.Save(Path.Combine(folder, $"power-{(wide ? "wide" : "narrow")}-{name}.png"));
                if (wide)
                    continue;
                // The pointer on a producer, on a consumer and on a graph.
                foreach (var (what, y) in new[] { ("producer", 515), ("consumer", 990), ("graph", 420) })
                {
                    ImGuiNET.ImGui.GetIO().AddMousePosEvent(500, y);
                    screen.Frame(40);
                    screen.Save(Path.Combine(folder, $"hover-{what}-{name}.png"));
                }
            }
        }
        DockLayout.Wide = false;
        panel.SetActive(false);
    }
}
