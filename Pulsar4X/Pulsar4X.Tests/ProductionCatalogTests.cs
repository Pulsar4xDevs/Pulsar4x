using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Storage;
using Pulsar4X.Tests.GroundCombat;

namespace Pulsar4X.Tests;

/// <summary>What Production's cards say: the design cards of Add a job on hover, and the farm cards.</summary>
[TestFixture]
public class ProductionCatalogTests
{
    [TestCase("", "")]
    [TestCase("Makes steel.", "Makes steel.")]
    [TestCase("Makes 2.5 t of steel. Uses coal.", "Makes 2.5 t of steel.")]
    [TestCase("Shreds scrap (e.g. Old hulls) for metal. Slow.", "Shreds scrap for metal.")]
    [TestCase("Makes parts, e.g. Hinges. Slow.", "Makes parts, e.g. Hinges.")]
    [TestCase("A tank\nHolds water.", "A tank")]
    public void TheGist_IsTheFirstSentence(string description, string gist)
        => Assert.That(ProductionPanel.Gist(description), Is.EqualTo(gist));

    [Test]
    public void TheGist_OfALongSentence_IsCutAtAWord()
    {
        string gist = ProductionPanel.Gist(string.Concat(Enumerable.Repeat("shuttlebay ", 60)));
        Assert.That(gist, Does.EndWith("shuttlebay..."));
        Assert.That(gist, Has.Length.LessThanOrEqualTo(153));
    }

    [Test]
    public void TheAdvice_NamesWhatIsShort_AndWhatToBuy()
    {
        static IndustryCostItem Input(string name, long have, bool canMake = true) => new(name, 10, have, canMake);
        static string Advice(params IndustryCostItem[] costs) => ProductionPanel.DesignAdvice(new ConstructibleItemView("d", "Design", 100, 1, false) { Costs = costs });
        Assert.Multiple(() =>
        {
            Assert.That(Advice(Input("Iron", 10)), Is.EqualTo("Everything for one is here."));
            Assert.That(Advice(Input("Iron", 9), Input("Steel", 0), Input("Coal", 50)), Is.EqualTo("The job will wait for Iron and Steel."));
            Assert.That(Advice(Input("Iron", 9), Input("Spice", 0, false)), Does.StartWith("Bring in or buy Spice"));
            Assert.That(Advice(Input("A", 0), Input("B", 0), Input("C", 0), Input("D", 0)), Does.EndWith("A, B and 2 more."));
        });
    }

    [TestCase(PassiveFarmStatus.Growing, 3000, 1000, 30_000, "Store full in about 15 days")]
    [TestCase(PassiveFarmStatus.Growing, 1000, 3000, 30_000, "Food runs out in about 15 days")]
    [TestCase(PassiveFarmStatus.Paused, 0, 3000, 0, "No Food left")]
    [TestCase(PassiveFarmStatus.AtCap, 10, 3000, 60_000, "The store is full")]
    [TestCase(PassiveFarmStatus.Growing, 0, 0, 30_000, "The store holds steady")]
    public void AFarm_SaysWhatBecomesOfTheStore(string status, double grow, double eaten, long stock, string outlook)
        => Assert.That(new ProductionPanel.FarmFigures(Farm(status, grow, stock, 60_000), eaten).Outlook, Is.EqualTo(outlook));

    [Test]
    public void AFarmsFigures_AreAllInOneUnit()
    {
        var big = new ProductionPanel.FarmFigures(Farm(PassiveFarmStatus.Growing, 850, 30_000, 60_000), 0);
        Assert.That((big.AmountUnit(850), big.AmountUnit(30_000)), Is.EqualTo(("0.85 t", "30 t")));
        var small = new ProductionPanel.FarmFigures(Farm(PassiveFarmStatus.Growing, 12, 300, 900), 0);
        Assert.That((small.AmountUnit(12), small.AmountUnit(900)), Is.EqualTo(("12 kg", "900 kg")));
    }

    [Test]
    public void AColonysFarms_AreOneCard_WithTheirGrowthAddedUp()
    {
        var one = Farm(PassiveFarmStatus.Growing, 600, 5000, 60_000);
        var all = ProductionPanel.Together(new[] { one, one with { CurrentPerDay = 300, MaxPerDay = 400 } });
        Assert.That(all, Is.EqualTo(one with { CurrentPerDay = 900, MaxPerDay = 1300 }), "one store and one state, not two");
    }

    static PassiveFarmView Farm(string status, double grow, long stock, long cap)
        => new("food", "Food", status == PassiveFarmStatus.Paused, status, grow, 900, stock, cap);

    /// <summary>Pictures of the farm cards, growing, on hover and paused, in the folder in PULSAR_SHOTS.</summary>
    [Test, Explicit, Category("Slow")]
    public void DrawFarms()
    {
        string folder = Environment.GetEnvironmentVariable("PULSAR_SHOTS") ?? Path.GetTempPath();
        var (game, faction, colony) = LaunchPanelTests.Start();
        Assert.That(colony.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var store), Is.True);
        Assert.That(faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info), Is.True);
        store!.RemoveCargoByUnit(info!.Data.CargoGoods.GetAny("food")!, 400_000);
        using var screen = new HeadlessClient(game, faction.Id, height: 1400);
        FunctionBar.GetInstance().SetActive();
        ProductionPanel.GetInstance().Open(colony.Id, colony.Manager!.ManagerID);
        void Shot(string name, float x, float y)
        {
            ImGuiNET.ImGui.GetIO().AddMousePosEvent(x, y);
            screen.Client.Update();
            screen.Frame(25);
            screen.Save(Path.Combine(folder, name + ".png"));
        }
        float farmY = float.Parse(Environment.GetEnvironmentVariable("PULSAR_FARM_Y") ?? "520");
        Shot("farm-1", 1300, 1300);
        Shot("farm-2-tip", 400, farmY);
        screen.Client.SubmitCommandAsync(new SetFarmsPausedCommand(colony.Id, true)).Wait();
        Shot("farm-3-paused", 400, farmY);
        DockLayout.Wide = true;
        Shot("farm-4-wide", 1300, 1300);
        DockLayout.Wide = false;
        ProductionPanel.GetInstance().SetActive(false);
    }

    [TestCase(1.05, "+5%")]
    [TestCase(1.025, "+2.5%")]
    [TestCase(0.5, "-50%")]
    public void AnEfficiencyPart_SaysWhatItGainsOrCosts(double factor, string text)
        => Assert.That(ProductionPanel.PartText(new EfficiencyPart("Practised", factor)), Is.EqualTo(text));

    /// <summary>Pictures of a practised smelter's designs, one that gains and one that loses under the pointer, and one chosen, in the folder in PULSAR_SHOTS. It checks nothing.</summary>
    [Test, Explicit, Category("Slow")]
    public void DrawEfficiency()
    {
        string folder = Environment.GetEnvironmentVariable("PULSAR_SHOTS") ?? Path.GetTempPath();
        var (game, faction, colony) = LaunchPanelTests.Start();
        Assert.That(colony.TryGetDataBlob<Pulsar4X.Industry.IndustryAbilityDB>(out var industry), Is.True);
        using var screen = new HeadlessClient(game, faction.Id, height: 1000);
        FunctionBar.GetInstance().SetActive();
        var panel = ProductionPanel.GetInstance();
        void Set(string field, object? value) => typeof(ProductionPanel).GetField(field, HeadlessClient.Any)!.SetValue(panel, value);
        var line = screen.Client.Galaxy.GetSystem(colony.Manager!.ManagerID)!.GetEntity(colony.Id)!.GetView<IndustryView>()!.ProductionLines
            .First(l => l.Constructibles.Any(d => d.DesignId == "stainless-steel"));
        (industry!.ProductionLines[line.Id].Sector, industry.ProductionLines[line.Id].RepeatItemId, industry.ProductionLines[line.Id].RepeatBatches) = ("smelting", "stainless-steel", 4);
        // Any command on the place sends its new state to the client.
        screen.Client.SubmitCommandAsync(new SetFarmsPausedCommand(colony.Id, true)).Wait();
        foreach (var (search, chosen) in new[] { ("Stainless", ""), ("Hydrolox", ""), ("", line.Constructibles[0].DesignId) })
        {
            panel.Open(colony.Id, colony.Manager!.ManagerID);
            Set("_lineId", line.Id);
            Set("_page", Enum.Parse(typeof(ProductionPanel).GetNestedType("Page", HeadlessClient.Any)!, "Catalog"));
            Set("_search", search);
            Set("_designId", chosen.Length > 0 ? chosen : null);
            ImGuiNET.ImGui.GetIO().AddMousePosEvent(1300, 900);
            screen.Client.Update();
            screen.Frame(4);
            if (chosen.Length == 0)
                ImGuiNET.ImGui.GetIO().AddMousePosEvent(260, 340);
            screen.Frame(25);
            screen.Save(Path.Combine(folder, $"efficiency-{(chosen.Length > 0 ? "chosen" : search)}.png"));
        }
        panel.SetActive(false);
    }

    /// <summary>Pictures of the chosen design's card (longest description, most inputs, longest name), narrow and wide, in the folder in PULSAR_SHOTS. It checks nothing.</summary>
    [Test, Explicit, Category("Slow")]
    public void DrawChosen()
    {
        string folder = Environment.GetEnvironmentVariable("PULSAR_SHOTS") ?? Path.GetTempPath();
        var (game, faction, colony) = LaunchPanelTests.Start();
        using var screen = new HeadlessClient(game, faction.Id, height: 1000);
        FunctionBar.GetInstance().SetActive();
        var panel = ProductionPanel.GetInstance();
        void Set(string field, object? value) => typeof(ProductionPanel).GetField(field, HeadlessClient.Any)!.SetValue(panel, value);
        var lines = screen.Client.Galaxy.GetSystem(colony.Manager!.ManagerID)!.GetEntity(colony.Id)!.GetView<IndustryView>()!.ProductionLines;
        foreach (bool wide in new[] { false, true })
        foreach (var line in lines.Where(l => l.Constructibles.Count > 0))
        {
            DockLayout.Wide = wide;
            var picks = new[] { line.Constructibles.MaxBy(d => d.Description.Length)!, line.Constructibles.MaxBy(d => d.Costs.Count)!, line.Constructibles.MaxBy(d => d.Name.Length)! };
            for (int n = 0; n < picks.Length; n++)
            {
                panel.Open(colony.Id, colony.Manager!.ManagerID);
                Set("_lineId", line.Id);
                Set("_page", Enum.Parse(typeof(ProductionPanel).GetNestedType("Page", HeadlessClient.Any)!, "Catalog"));
                Set("_search", "");
                Set("_designId", picks[n].DesignId);
                Set("_quantity", n == 2 ? 25 : 1);
                Set("_repeat", n == 2);
                ImGuiNET.ImGui.GetIO().AddMousePosEvent(1300, 990);
                screen.Frame(4);
                // The first of each is shown with its cut description under the pointer.
                if (n == 0)
                    ImGuiNET.ImGui.GetIO().AddMousePosEvent(260, 700);
                screen.Frame(25);
                screen.Save(Path.Combine(folder, $"chosen-{(wide ? "wide" : "narrow")}-{line.Name.Replace(' ', '-')}-{n}.png"));
            }
        }
        DockLayout.Wide = false;
        Set("_repeat", false);
        panel.SetActive(false);
    }

    /// <summary>Pictures of a shipyard's card, idle, short of inputs and in a wide panel, in the folder in PULSAR_SHOTS. It checks nothing.</summary>
    [Test, Explicit, Category("Slow")]
    public void DrawYard()
    {
        string folder = Environment.GetEnvironmentVariable("PULSAR_SHOTS") ?? Path.GetTempPath();
        var (game, faction, colony) = LaunchPanelTests.Start();
        using var screen = new HeadlessClient(game, faction.Id, height: 1400);
        FunctionBar.GetInstance().SetActive();
        ProductionPanel.GetInstance().Open(colony.Id, colony.Manager!.ManagerID);
        void Shot(string name)
        {
            ImGuiNET.ImGui.GetIO().AddMousePosEvent(1300, 1300);
            screen.Client.Update();
            screen.Frame(25);
            screen.Save(Path.Combine(folder, name + ".png"));
        }
        Shot("yard-1");
        var yard = screen.Client.Galaxy.GetSystem(colony.Manager!.ManagerID)!.GetEntity(colony.Id)!.GetView<IndustryView>()!.ProductionLines.First(l => l.IsShipyard);
        var ship = yard.Constructibles.First(d => d.Costs.Any(c => c.Available < c.PerUnit));
        screen.Client.SubmitCommandAsync(new QueueIndustryJobCommand(colony.Id, yard.Id, ship.DesignId, 1, false, false)).Wait();
        game.TimePulse.Ticklength = TimeSpan.FromDays(1);
        game.TimePulse.TimeStep();
        Shot("yard-2-stuck");
        DockLayout.Wide = true;
        Shot("yard-3-wide");
        DockLayout.Wide = false;
        ProductionPanel.GetInstance().SetActive(false);
    }

    /// <summary>Pictures of the page for each kind of line, a card under the pointer, in the folder in PULSAR_SHOTS. It checks nothing.</summary>
    [Test, Explicit, Category("Slow")]
    public void Draw()
    {
        string folder = Environment.GetEnvironmentVariable("PULSAR_SHOTS") ?? Path.GetTempPath();
        var (game, faction, colony) = LaunchPanelTests.Start();
        using var screen = new HeadlessClient(game, faction.Id, height: 1000);
        FunctionBar.GetInstance().SetActive();
        var panel = ProductionPanel.GetInstance();
        void Set(string field, object? value) => typeof(ProductionPanel).GetField(field, HeadlessClient.Any)!.SetValue(panel, value);
        var lines = screen.Client.Galaxy.GetSystem(colony.Manager!.ManagerID)!.GetEntity(colony.Id)!.GetView<IndustryView>()!.ProductionLines;
        foreach (var line in lines.Where(l => l.Constructibles.Count > 0))
        {
            // The longest description, the one short of the most, then the first.
            var picks = line.Constructibles.OrderByDescending(d => d.Description.Length).Take(1)
                .Concat(line.Constructibles.OrderByDescending(d => d.Costs.Count(c => c.Available < c.PerUnit)).Take(1)).Append(line.Constructibles[0]);
            int n = 0;
            foreach (var design in picks)
            {
                panel.Open(colony.Id, colony.Manager!.ManagerID);
                Set("_lineId", line.Id);
                Set("_page", Enum.Parse(typeof(ProductionPanel).GetNestedType("Page", HeadlessClient.Any)!, "Catalog"));
                Set("_search", n == 2 ? "" : design.Name);
                ImGuiNET.ImGui.GetIO().AddMousePosEvent(1300, 900);
                screen.Frame(4);
                ImGuiNET.ImGui.GetIO().AddMousePosEvent(260, line.IsShipyard ? 385 : line.Constructibles.All(d => d.IsMaterial) ? 340 : 480);
                screen.Frame(25);
                screen.Save(Path.Combine(folder, $"catalog-{line.Name.Replace(' ', '-')}-{n++}.png"));
            }
        }
        panel.SetActive(false);
    }
}
