using System;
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

/// <summary>The parts list of the open design in the Ship Design window, with the mouse. A picture of it is saved when DESIGNER_PICTURES names a folder.</summary>
[TestFixture]
[NonParallelizable]
public class ShipDesignPartsTableTests
{
    byte[] _start = Array.Empty<byte>();

    [OneTimeSetUp]
    public void Start() => _start = ArmyTests.NewWorld();

    [TestCase(1360, 860), TestCase(1920, 1080)]
    public void XStandsNextToCount_AndRowsAreReorderedByDragging(int width, int height)
    {
        var world = new ArmyTests.World(_start);
        var faction = world.Game.Factions[world.Colony("Red home").FactionOwnerID];
        using var screen = new HeadlessClient(world.Game, faction.Id, width, height);
        var lifecycle = GameLifecycle.Instance!;
        typeof(GameLifecycle).GetField("_server", HeadlessClient.Any)!.SetValue(lifecycle, new EngineGameServer(world.Game));
        typeof(GameLifecycle).GetField("_state", HeadlessClient.Any)!.SetValue(lifecycle, UpdateWindowState._uiState);
        UpdateWindowState._uiState.Lifecycle = lifecycle;
        DesignerUiHooks.Clear();
        DesignerUiHooks.Recording = true;
        try
        {
            var designer = ShipDesignWindow.GetInstance();
            designer.SetActive();
            designer.AutotestSelect(faction.Blob<FactionInfoDB>().ShipDesigns.Values.First(d => !d.Station && d.Hull == null && d.Components.Count >= 4));
            screen.Frame(5);
            string[] Rows() => designer.AutotestWorkingDesign!.Components.Select(c => c.design.UniqueID).ToArray();
            (Vector2 Min, Vector2 Max) Item(string name)
            {
                Assert.That(DesignerUiHooks.TryGet(name, out var min, out var max), Is.True, name);
                Assert.That(DesignerUiHooks.IsClipped(name), Is.False, name);
                return (min, max);
            }
            void Drag(int from, int to, bool below)
            {
                var io = ImGui.GetIO();
                var (start, target) = (Item("row-name:" + from), Item("row-name:" + to));
                var end = new Vector2(target.Min.X + 20, below ? target.Max.Y - 2 : target.Min.Y + 2);
                io.AddMousePosEvent(start.Min.X + 20, (start.Min.Y + start.Max.Y) / 2);
                screen.Frame(2);
                io.AddMouseButtonEvent(0, true);
                screen.Frame(2);
                io.AddMousePosEvent(end.X, (start.Min.Y + end.Y) / 2);
                screen.Frame(2);
                io.AddMousePosEvent(end.X, end.Y);
                screen.Frame(2);
                io.AddMouseButtonEvent(0, false);
                screen.Frame(3);
            }

            if (Environment.GetEnvironmentVariable("DESIGNER_PICTURES") is { } folder)
            {
                Directory.CreateDirectory(folder);
                screen.Save(Path.Combine(folder, $"ship-design-{width}.png"));
            }
            var (minus, x) = (Item("row-minus:0"), Item("row-remove:0"));
            Assert.That(x.Min.X - minus.Max.X, Is.InRange(1, 30), "x is the next thing after + and -");
            Assert.That(DesignerUiHooks.TryGet("row-up:1", out _, out _) || DesignerUiHooks.TryGet("row-down:0", out _, out _), Is.False);

            var before = Rows();
            Drag(0, 2, below: true);
            Assert.That(Rows(), Is.EqualTo(new[] { before[1], before[2], before[0] }.Concat(before.Skip(3))));
            Drag(2, 0, below: false);
            Assert.That(Rows(), Is.EqualTo(before));

            x = Item("row-remove:1");
            screen.Click((x.Min.X + x.Max.X) / 2, (x.Min.Y + x.Max.Y) / 2);
            screen.Frame(2);
            Assert.That(Rows(), Is.EqualTo(before.Take(1).Concat(before.Skip(2))));
        }
        finally
        {
            DesignerUiHooks.Recording = false;
            DesignerUiHooks.Clear();
        }
    }
}
