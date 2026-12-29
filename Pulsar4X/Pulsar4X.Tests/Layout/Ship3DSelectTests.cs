using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.Layout;

/// <summary>Selecting a ship's parts by clicking them in the ship designer's 3D view.</summary>
[TestFixture]
[NonParallelizable]
public class Ship3DSelectTests
{
    static readonly Vector2 Canvas = new(800, 600);

    static ReplayModule3D Part(string id, double y, string category = "Reactor")
        => new(id, id, category, new Vec3d(-1, y - 1, -1), new Vec3d(1, y + 1, 1), 1);

    /// <summary>A hull plate across y = 4, in front of a near part at y = 2 and a far one at y = -2, seen from +y.</summary>
    static (ReplayModel3D Model, XRayCamera Cam, XRayOptions Opt) Scene(params ReplayModule3D[] parts)
    {
        var v = new List<Vec3d> { new(-10, 4, -10), new(10, 4, -10), new(0, 4, 10) };
        var plates = new List<ReplayPlate3D> { new(0, 1, 2, new Vec3d(0, 1, 0), "Broadside", "Broadside", false, 0, "steel", 10, 10, null, 0) };
        var model = new ReplayModel3D(v, plates, parts.Length > 0 ? parts : new[] { Part("far", -2), Part("near", 2) }, 20, 8, 20);
        var cam = new XRayCamera { Target = Vector3.Zero, Distance = 30 };
        cam.SetView(90, 0);
        cam.Update(Vector2.Zero, Canvas);
        return (model, cam, new XRayOptions { HullAlpha = 0.18f, ModuleAlpha = 1 });
    }

    static string? Pick((ReplayModel3D Model, XRayCamera Cam, XRayOptions Opt) s, Vector2? at = null, Func<string, bool>? pickable = null)
        => new Model3DPicking().PartAt(s.Cam, new XRayRenderer(), s.Model, s.Opt, at ?? Canvas / 2, pickable ?? (_ => true));

    [Test]
    public void AClick_GoesThroughASeeThroughHull_ToTheNearestPart()
    {
        Assert.That(Pick(Scene()), Is.EqualTo("near"));
        Assert.That(Pick(Scene(), pickable: id => id != "near"), Is.EqualTo("far"), "what cannot be selected is clicked through");
        Assert.That(Pick(Scene(), new Vector2(5, 5)), Is.Null, "empty space");
    }

    [Test]
    public void ASolidHull_HidesThePartsBehindIt_ButNotOneInFront()
    {
        var s = Scene();
        s.Opt.HullAlpha = 1;
        Assert.That(Pick(s), Is.Null);
        var outside = Scene(Part("in", 0), Part("out", 7));
        outside.Opt.HullAlpha = 1;
        Assert.That(Pick(outside), Is.EqualTo("out"));
    }

    [Test]
    public void ACutaway_LetsAClickThroughWhereTheHullIsCutAway_AndNotWhereItIsLeft()
    {
        var s = Scene();
        s.Opt.Cut = new Plane(Vector3.UnitY, 0);
        Assert.That(Pick(s), Is.EqualTo("near"), "the plate is on the side cut away");
        s.Opt.Cut = new Plane(-Vector3.UnitY, 0);
        Assert.That(Pick(s), Is.Null, "the plate left standing is solid");
    }

    [Test]
    public void ASeeThroughHullSection_GivesWayToThePartInside()
    {
        var s = Scene(Part("section", 2, "HullSection"), Part("inside", -2));
        Assert.That(Pick(s), Is.EqualTo("section"));
        s.Opt.SectionAlpha = 0.2f;
        Assert.That(Pick(s), Is.EqualTo("inside"));
        var alone = Scene(Part("section", 2, "HullSection"));
        alone.Opt.SectionAlpha = 0.2f;
        Assert.That(Pick(alone), Is.EqualTo("section"));
    }

    [Test]
    public void AFigure_IsPickedByItsTriangles_NotItsBox()
    {
        var s = Scene(Part("figure", 2), Part("behind", -2));
        // A triangle in a corner of the figure's box: the middle of the box is empty.
        s.Opt.ModuleMesh = id => id == "figure"
            ? new[] { new XRayRenderer.ModuleTri(new Vector3(0.5f, 2, 0.5f), new Vector3(1, 2, 0.5f), new Vector3(1, 2, 1), Vector3.UnitY, Vector3.One) }
            : null;
        Assert.That(Pick(s), Is.EqualTo("behind"));
        s.Cam.Project(new Vector3(0.9f, 2, 0.6f), out var corner, out _);
        Assert.That(Pick(s, corner), Is.EqualTo("figure"));
    }

    [Test]
    public void ADrag_IsNoClick()
    {
        var click = new Model3DClick();
        var at = new Vector2(100, 100);
        click.Press(at);
        Assert.That(click.Release(at + new Vector2(2, 1)), Is.True, "a little wobble is still a click");
        click.Press(at);
        click.Move(at + new Vector2(20, 0));
        Assert.That(click.Release(at), Is.False, "dragged away and back");
        click.Press(at);
        Assert.That(click.Release(at + new Vector2(0, 10)), Is.False);
        click.Press(at, ignore: true);
        Assert.That(click.Release(at), Is.False, "a double-click's second press");
        click.Press(at);
        click.Cancel();
        Assert.That(click.Release(at), Is.False);
        Assert.That(click.Release(at), Is.False, "a release with no press here");
    }

    [Test]
    public void OtherViews_StayViewOnly()
    {
        var view = new Model3DView();
        Assert.That(view.Selection, Is.Null);
        Assert.That(view.Hint, Does.StartWith("View only."));
        view.Selection = new Model3DSelection();
        Assert.That(view.Hint, Does.Contain("click: select"));
    }

    /// <summary>The ship designer's 3D view, headless: a click selects the part under it, a drag and a double-click's framing do not, empty space clears.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void TheLayoutEditors3DView_SelectsAsThePlanDoes(bool station)
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        var (game, faction) = (created!.Value.game, created.Value.faction);
        game.Settings.EnforceSingleThread = true;
        var data = game.StartingGameData;
        Assert.That(faction.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        var design = info.ShipDesigns.Values.Single(d => d.Name == "Cargo Courier").Clone(info);
        design.Station = station;
        var layout = design.GetOrCreateLayout(data)!;
        var model = DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, data)!);

        var editor = new ShipLayoutEditor();
        editor.AutotestShow3D();
        var view = editor.AutotestView3D;
        SDL3.SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        SDL3.SDL.SetHint("SDL_RENDER_DRIVER", "software");
        Assume.That(SDL3.SDL.Init(SDL3.SDL.InitFlags.Video), Is.True, "no dummy video: " + SDL3.SDL.GetError());
        IntPtr window = IntPtr.Zero, renderer = IntPtr.Zero, context = IntPtr.Zero;
        try
        {
            Assert.That(SDL3.SDL.CreateWindowAndRenderer("layout3d", 1400, 800, 0, out window, out renderer), Is.True, SDL3.SDL.GetError());
            context = ImGuiNET.ImGui.CreateContext();
            ImGuiNET.ImGui.SetCurrentContext(context);
            var io = ImGuiNET.ImGui.GetIO();
            io.DisplaySize = new Vector2(1400, 800);
            io.DeltaTime = 1f / 60;
            var imgui = new ImGuiSDL3Renderer(renderer);
            bool edited = false;
            void Frame(int n = 1)
            {
                for (int i = 0; i < n; i++)
                {
                    imgui.NewFrame();
                    ImGuiNET.ImGui.NewFrame();
                    ImGuiNET.ImGui.SetNextWindowPos(Vector2.Zero);
                    ImGuiNET.ImGui.SetNextWindowSize(io.DisplaySize);
                    ImGuiNET.ImGui.Begin("layout3d", ImGuiNET.ImGuiWindowFlags.NoDecoration);
                    edited |= editor.Display(design, data, new Vector2(1380, 780));
                    ImGuiNET.ImGui.End();
                    ImGuiNET.ImGui.Render();
                    imgui.RenderDrawData(ImGuiNET.ImGui.GetDrawData());
                }
            }
            void Click(Vector2 at)
            {
                io.AddMousePosEvent(at.X, at.Y);
                Frame(30);
                io.AddMouseButtonEvent(0, true);
                Frame();
                io.AddMouseButtonEvent(0, false);
                Frame(2);
            }
            Frame(2);
            Assert.That(view.Selection, Is.Not.Null);

            var picking = new Model3DPicking();
            var xray = new XRayRenderer();
            var opt = new XRayOptions { HullAlpha = view.HullAlpha, ModuleAlpha = 1 };
            string? At(Vector2 p) => picking.PartAt(view.Camera, xray, model, opt, p, id => layout.Find(id) != null);

            // The biggest part whose middle shows it.
            var (slot, point) = model.Modules.Where(m => layout.Find(m.SlotId) != null)
                .OrderByDescending(m => (m.Max - m.Min).Dot(m.Max - m.Min))
                .Select(m =>
                {
                    var c = (m.Min + m.Max) * 0.5;
                    view.Camera.Project(new Vector3((float)c.X, (float)c.Y, (float)c.Z), out var p, out _);
                    return (m.SlotId, p);
                })
                .First(x => At(x.p) == x.SlotId);
            Assert.That(model.Modules.Where(m => layout.Find(m.SlotId) == null).All(m => view.Selection!.NameOf(m.SlotId) == null), Is.True,
                "supports and the truss cannot be selected");

            Click(point);
            Assert.That(editor.SelectedSlotId, Is.EqualTo(slot), "a click selects the part under it");
            Assert.That(editor.HasSelection, Is.True, "the part's controls show");

            // A drag from there pans and leaves the selection.
            editor.SelectedSlotId = null;
            Frame();
            var target = view.Camera.Target;
            io.AddMouseButtonEvent(0, true);
            Frame();
            io.AddMousePosEvent(point.X + 30, point.Y);
            Frame();
            io.AddMousePosEvent(point.X, point.Y);
            Frame();
            io.AddMousePosEvent(point.X + 30, point.Y);
            Frame();
            io.AddMouseButtonEvent(0, false);
            Frame(2);
            Assert.That(editor.SelectedSlotId, Is.Null, "a drag is no click");
            Assert.That(view.Camera.Target, Is.Not.EqualTo(target), "the drag still pans");

            // A double-click frames; its second press selects nothing more.
            view.Camera.Frame(model);
            io.AddMousePosEvent(point.X, point.Y);
            Frame(30);
            io.AddMouseButtonEvent(0, true);
            Frame();
            io.AddMouseButtonEvent(0, false);
            Frame();
            Assert.That(editor.SelectedSlotId, Is.EqualTo(slot));
            string other = layout.Slots.First(s => s.SlotId != slot).SlotId;
            editor.SelectedSlotId = other;
            view.Camera.Distance *= 2;
            io.AddMouseButtonEvent(0, true);
            Frame();
            io.AddMouseButtonEvent(0, false);
            Frame(2);
            Assert.That(editor.SelectedSlotId, Is.EqualTo(other), "the framing press leaves the selection");
            Assert.That(view.Selection!.Selected, Is.EqualTo(other), "a part selected elsewhere is the one highlighted in 3D");
            var framed = new XRayCamera();
            framed.Frame(model);
            Assert.That(view.Camera.Distance, Is.EqualTo(framed.Distance).Within(1e-3), "a double-click still frames");

            var empty = new Vector2(20, 760);
            Assume.That(view.Camera.Contains(empty) && At(empty) == null, Is.True);
            Click(empty);
            Assert.That(editor.SelectedSlotId, Is.Null, "empty space clears the selection");
            Assert.That(edited, Is.False, "selecting moves nothing");
        }
        finally
        {
            if (context != IntPtr.Zero)
                ImGuiNET.ImGui.DestroyContext(context);
            if (renderer != IntPtr.Zero)
                SDL3.SDL.DestroyRenderer(renderer);
            if (window != IntPtr.Zero)
                SDL3.SDL.DestroyWindow(window);
            SDL3.SDL.Quit();
        }
    }
}
