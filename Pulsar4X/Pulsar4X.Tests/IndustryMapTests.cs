using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Windows;
using Pulsar4X.Energy;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>The Industry Map dev window: its costs are the game's, its edits stay its own, and every view draws.</summary>
[TestFixture]
[NonParallelizable]
public class IndustryMapTests
{
    ModDataStore _store = null!;
    IndustryMapInput _input = null!;
    IndustryMapGraph _graph = null!;

    [OneTimeSetUp]
    public void LoadBasemod()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        _input = IndustryMapData.From(_store);
    }

    [SetUp]
    public void Build() => _graph = new IndustryMapGraph(_input);

    [Test]
    public void EveryTemplate_IsCosted()
    {
        Assert.That(_graph.Failed, Is.Empty);
        Assert.That(_graph.Products.Select(p => p.Id), Is.EquivalentTo(_store.ComponentTemplates.Keys));
        Assert.That(_graph.Products.Where(p => p.Inputs.Count == 0).Select(p => p.Id), Is.Empty);
    }

    [Test]
    public void Energy_IsTheGamesEmbodiedEnergy()
    {
        var game = EmbodiedEnergy.For(new FactionDataStore(_store));
        Assert.Multiple(() =>
        {
            foreach (var good in _graph.Goods)
                Assert.That(_graph.Cost(good.Id).EnergyKWh * good.Mass, Is.EqualTo(game.PerUnit(good.Id)).Within(1e-9 * Math.Max(1, game.PerUnit(good.Id))), good.Id);
        });
    }

    [Test]
    public void TheWholeChain_AddsUp()
    {
        foreach (var item in _graph.Goods.Concat(_graph.Products))
        {
            var cost = _graph.Cost(item.Id);
            Assert.That(cost.Raw.Keys.All(id => _graph.Find(id)!.IsLeaf), Is.True, item.Id);
            if (item.IsLeaf)
                continue;
            Assert.That(_graph.Shares(item.Id).Sum(s => s.Share), Is.EqualTo(1).Within(1e-9), item.Id);
            var blocks = _graph.Breakdown(item.Id);
            Assert.That(blocks.Where(b => _graph.Find(b.Id)!.IsLeaf).Sum(b => b.Share), Is.EqualTo(1).Within(1e-9), item.Id);
        }
    }

    [Test]
    public void TheFlowMap_PutsInputsLeftOfWhatTheyMake_AndNoBoxOnAnother()
    {
        foreach (var edge in _graph.Edges)
            Assert.That(_graph.Node(edge.From)!.Column, Is.LessThan(_graph.Node(edge.To)!.Column), edge.From + " -> " + edge.To);
        foreach (var column in _graph.Nodes.GroupBy(n => n.Column))
        {
            var ys = column.Select(n => n.Y).OrderBy(y => y).ToList();
            for (int i = 1; i < ys.Count; i++)
                Assert.That(ys[i] - ys[i - 1], Is.GreaterThanOrEqualTo(IndustryMapGraph.NodeHeight));
        }
    }

    [Test]
    public void ArmourAndSupports_AreEndsOfTheirMaterials()
    {
        foreach (var use in new[] { "Ship armour", "Ship supports" })
            Assert.That(_graph.Trace(IndustryMapGraph.EndId(use), true), Is.SupersetOf(_store.Armor.Values.Select(a => a.ResourceID).Distinct()));
        Assert.That(_graph.ProductRows(false, new HashSet<string>()).Single(r => r.Label == "Ship supports").PickOne, Is.True);
    }

    [Test]
    public void AnEdit_MovesWhatNeedsIt_AndNeverTheGamesData()
    {
        const string part = "control-unit", input = "aluminium";
        long inGame = _store.ProcessedMaterials[part].ResourceCosts[input];
        var before = _graph.Products.ToDictionary(p => p.Id, p => _graph.Cost(p.Id).RawKg);

        _graph.SetInput(part, input, inGame * 2);
        Assert.That(_graph.EditedItems.Select(i => i.Id), Is.EqualTo(new[] { part }));
        Assert.That(before.Count(p => _graph.Cost(p.Key).RawKg > p.Value + 1e-9), Is.EqualTo(_graph.Cost(part).Reach));
        Assert.That(_store.ProcessedMaterials[part].ResourceCosts[input], Is.EqualTo(inGame));
        Assert.That(Newtonsoft.Json.Linq.JObject.Parse(_graph.EditsJson())[part]!["ResourceCosts"]![input]!.ToObject<long>(), Is.EqualTo(inGame * 2));

        _graph.SetInput(part, input, inGame);
        Assert.That(_graph.Edited, Is.False, "typed back to what it was");
        _graph.SetOutput(part, 0);
        _graph.SetInput(part, input, double.NaN);
        Assert.That(_graph.Edited, Is.False, "a batch of nothing, or no number, is not taken");
    }

    [Test]
    public void EditedPoints_CarryTheEnergyTheDataLeavesToThem()
    {
        // The recipe sets its own energy; no stock component does, so the game takes theirs from the points.
        foreach (var (id, follows) in new[] { ("control-unit", 1), ("ion-engine", 2) })
        {
            var was = _graph.Find(id)!;
            _graph.SetPoints(id, was.Points * 2);
            Assert.That(_graph.Find(id)!.Energy, Is.EqualTo(was.Energy * follows), id);
            Assert.That(_graph.EditsJson(), Does.Not.Contain("EnergyCost"), id);
            _graph.SetPoints(id, was.Points);
        }
        Assert.That(_graph.Edited, Is.False);
    }

    [Test]
    public void ReadingTheData_TakesNoIdsFromTheRunningGame()
    {
        var game = TestingUtilities.CreateTestUniverse(1, new DateTime(2050, 1, 1));
        using var scope = game.EnterScope();
        int before = game.Ids.NextCargo;
        Assert.That(IndustryMapData.From(_store).Failed, Is.Empty);
        Assert.That(game.Ids.NextCargo, Is.EqualTo(before));
    }

    [Test]
    public void ARecipeCycle_IsSurvived()
    {
        IndustryMapItem Make(string id, string input) => new(id, id, IndustryMapKind.Refined) { Inputs = new Dictionary<string, double> { [input] = 1 }, Energy = 10 };
        var graph = new IndustryMapGraph(new IndustryMapInput(new[] { Make("a", "b"), Make("b", "a") }, Array.Empty<IndustryMapUse>(), Array.Empty<IndustryMapPlate>(), Array.Empty<string>()));
        Assert.That(graph.Cost("a").EnergyKWh, Is.EqualTo(20));
        Assert.That(graph.Breakdown("a"), Has.Count.EqualTo(3));
        Assert.That(graph.Checks(), Is.Not.Empty);
    }

    [Test]
    public void TheWindow_DrawsEveryView()
    {
        SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        SDL.SetHint("SDL_RENDER_DRIVER", "software");
        Assume.That(SDL.Init(SDL.InitFlags.Video), Is.True, "no dummy video: " + SDL.GetError());
        IntPtr window = IntPtr.Zero, renderer = IntPtr.Zero, context = IntPtr.Zero;
        try
        {
            Assert.That(SDL.CreateWindowAndRenderer("industry", 1500, 900, 0, out window, out renderer), Is.True, SDL.GetError());
            context = ImGui.CreateContext();
            ImGui.SetCurrentContext(context);
            var io = ImGui.GetIO();
            io.DisplaySize = new Vector2(1500, 900);
            io.DeltaTime = 1f / 60;
            var imgui = new ImGuiSDL3Renderer(renderer);
            var map = new IndustryMapWindow();
            void Frame()
            {
                for (int i = 0; i < 2; i++)
                {
                    imgui.NewFrame();
                    ImGui.NewFrame();
                    ImGui.SetNextWindowPos(Vector2.Zero);
                    ImGui.SetNextWindowSize(io.DisplaySize);
                    ImGui.Begin("industry", ImGuiWindowFlags.NoDecoration);
                    map.DrawContents();
                    ImGui.End();
                    ImGui.Render();
                    imgui.RenderDrawData(ImGui.GetDrawData());
                }
            }

            Frame();
            map.Show(_graph);
            foreach (var view in Enum.GetValues<IndustryMapWindow.View>())
            {
                map.Open(view);
                foreach (var id in new[] { "control-unit", "iron", "ion-engine", "water-electrolysis", IndustryMapGraph.EndId("Engines"), IndustryMapGraph.EndId("Ship supports"), null })
                {
                    map.Select(id);
                    Frame();
                }
            }
            map.Open(IndustryMapWindow.View.Recipes);
            foreach (var style in Enum.GetValues<IndustryMapWindow.RecipeStyle>())
                foreach (bool goods in new[] { false, true })
                    foreach (bool raw in new[] { false, true })
                    {
                        map.Compare(style, goods, raw);
                        Frame();
                    }
            _graph.SetInput("control-unit", "aluminium", 80);
            map.Select("control-unit");
            map.Open(IndustryMapWindow.View.Costs);
            Frame();
            Assert.That(_graph.EditedItems.Count(), Is.EqualTo(1), "drawing edits nothing");
        }
        finally
        {
            if (context != IntPtr.Zero)
                ImGui.DestroyContext(context);
            if (renderer != IntPtr.Zero)
                SDL.DestroyRenderer(renderer);
            if (window != IntPtr.Zero)
                SDL.DestroyWindow(window);
            SDL.Quit();
        }
    }
}
