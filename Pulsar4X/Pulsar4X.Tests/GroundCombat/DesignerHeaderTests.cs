using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>In every designer of the Design panel the name is beside the save button, at any width. Pictures are saved when DESIGNER_PICTURES names a folder.</summary>
[TestFixture]
[NonParallelizable]
public class DesignerHeaderTests
{
    byte[] _start = Array.Empty<byte>();

    [OneTimeSetUp]
    public void Start() => _start = ArmyTests.NewWorld();

    [TestCase(820, 700), TestCase(1000, 760), TestCase(1360, 860), TestCase(1920, 1080)]
    public void TheName_IsBesideTheSaveButton(int width, int height)
    {
        var world = new ArmyTests.World(_start);
        var faction = world.Game.Factions[world.Colony("Red home").FactionOwnerID];
        using var screen = new HeadlessClient(world.Game, faction.Id, width, height);
        var lifecycle = GameLifecycle.Instance!;
        typeof(GameLifecycle).GetField("_server", HeadlessClient.Any)!.SetValue(lifecycle, new EngineGameServer(world.Game));
        typeof(GameLifecycle).GetField("_state", HeadlessClient.Any)!.SetValue(lifecycle, UpdateWindowState._uiState);
        UpdateWindowState._uiState.Lifecycle = lifecycle;
        var state = UpdateWindowState._uiState;
        // As DevToolWindows.Register does.
        foreach (var (key, draw, open) in new (string, Action, Action<string?>)[]
        {
            (DesignTabs.Ship, () => ShipDesignWindow.GetInstance().DrawEmbedded(false), id => ShipDesignWindow.GetInstance().Open(id, false)),
            (DesignTabs.Station, () => ShipDesignWindow.GetInstance().DrawEmbedded(true), id => ShipDesignWindow.GetInstance().Open(id, true)),
            (DesignTabs.Component, () => ComponentDesignWindow.GetInstance().DrawEmbedded(false), id => ComponentDesignWindow.GetInstance().Open(id, false)),
            (DesignTabs.Facility, () => ComponentDesignWindow.GetInstance().DrawEmbedded(true), id => ComponentDesignWindow.GetInstance().Open(id, true)),
        })
            state.RegisterDevTool(new DevToolRegistration(key, "", () => { }, () => false, DevToolPlacement.DesignPanel) { DrawDesigner = draw, OpenDesign = open });

        // Every control by its name, those of the unit designer and those of the ship and part designers.
        var rects = new Dictionary<string, (Vector2 Min, Vector2 Max)>();
        var drawn = GroundUnitDesigner.ItemDrawn!;
        GroundUnitDesigner.ItemDrawn = name =>
        {
            drawn(name);
            rects[name] = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        };
        (Vector2 Min, Vector2 Max) Rect(string name)
        {
            if (rects.TryGetValue(name, out var rect))
                return rect;
            Assert.That(DesignerUiHooks.TryGet(name, out var min, out var max), Is.True, name);
            return (min, max);
        }
        var pictureBefore = GroundUnitDesigner.Picture;
        GroundUnitDesigner.Picture = new GroundDesignViewer();
        DesignerUiHooks.Clear();
        DesignerUiHooks.Recording = true;
        try
        {
            FunctionBar.GetInstance().SetActive();
            GroundForcesSource.Refresh();
            var info = faction.Blob<FactionInfoDB>();
            var templates = screen.Client.Galaxy!.ComponentDesigns!.Templates.ToDictionary(t => t.Id);
            string Part(bool facility) => screen.Client.Galaxy!.ComponentDesigns!.Designs.First(d => templates.TryGetValue(d.TemplateId, out var t) && DesignTabs.IsFacility(t) == facility).Id;
            Assert.Multiple(() =>
            {
                foreach (var (tab, design, name, save) in new[]
                {
                    (DesignTabs.Ship, info.ShipDesigns.Values.First(d => !d.Station).UniqueID, "design-name", "save-ship-design"),
                    (DesignTabs.Station, null, "design-name", "save-ship-design"),
                    (DesignTabs.Component, Part(false), "component-name", "component-save"), (DesignTabs.Facility, Part(true), "component-name", "component-save"),
                    (DesignTabs.GroundUnit, "rifle-soldier", "name-bar", "save-bar"), (DesignTabs.GroundKit, "rifle", "kit-name", "kit-save"), (DesignTabs.GroundGroup, "tank-squad", "group-name", "group-save"),
                })
                {
                    DesignPanel.GetInstance().OpenDesigner(tab, design);
                    screen.Frame(4);
                    if (tab == DesignTabs.Station)
                    {
                        typeof(ShipDesignWindow).GetMethod("StartNewDesign", HeadlessClient.Any)!.Invoke(ShipDesignWindow.GetInstance(), new object[] { true });
                        screen.Frame(4);
                    }
                    if (Environment.GetEnvironmentVariable("DESIGNER_PICTURES") is { } folder)
                    {
                        Directory.CreateDirectory(folder);
                        screen.Save(Path.Combine(folder, $"{tab}-{width}.png"));
                    }
                    var (n, s) = (Rect(name), Rect(save));
                    string where = $"{tab} at {width}: name {n}, save {s}";
                    TestContext.Out.WriteLine(where);
                    Assert.That(s.Max.X, Is.LessThanOrEqualTo(width), where);
                    Assert.That(n.Max.X - n.Min.X, Is.GreaterThanOrEqualTo(80), where);
                    // Beside it, or under it where there is no room; never over it.
                    bool under = s.Min.Y >= n.Max.Y;
                    Assert.That(under || s.Min.X >= n.Max.X, where);
                    if (width >= 1360)
                        Assert.That((under, MathF.Abs((n.Min.Y + n.Max.Y - s.Min.Y - s.Max.Y) / 2) < 3), Is.EqualTo((false, true)), where);
                    if (tab == DesignTabs.GroundUnit && rects.TryGetValue("world", out var picker))
                        Assert.That((picker.Min.Y >= n.Max.Y, picker.Max.Y <= rects["tab-Design"].Min.Y), Is.EqualTo((true, true)), where + $", world {picker}");
                }
            });
        }
        finally
        {
            DesignerUiHooks.Recording = false;
            DesignerUiHooks.Clear();
            GroundUnitDesigner.Picture = pictureBefore;
        }
    }
}
