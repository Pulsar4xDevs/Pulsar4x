using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Tests.GroundCombat;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>The Space Master window's orbit preview on the live system map and picking a spot on the map (item 61 R3, leftovers 5 and 6).</summary>
[TestFixture, NonParallelizable]
public class SmOrbitPreviewTests
{
    const BindingFlags Any = HeadlessClient.Any;

    [Test]
    public void OrbitPreview_ShowsWhileAPlacementIsShown_AndAMapClickPlacesOnlyWhenArmed()
    {
        var (game, faction, colony) = LaunchPanelTests.Start();
        var system = (StarSystem)colony.Manager;
        var earth = colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? info.PlanetEntity : throw new InvalidOperationException("no colony body");
        using var screen = new HeadlessClient(game, faction.Id, 1360, 900);
        var state = UpdateWindowState._uiState;
        typeof(GameLifecycle).GetField("_state", Any)!.SetValue(GameLifecycle.Instance, state);
        typeof(GlobalUIState).GetProperty("SelectedStarSystemId", Any)!.SetValue(state, system.ID);
        // A system map with nothing drawn: only its widgets are looked at.
        var map = (SystemMapRendering)RuntimeHelpers.GetUninitializedObject(typeof(SystemMapRendering));
        map.UIWidgets = new Dictionary<string, IDrawData>();
        var galaxy = (GalacticMapRender)RuntimeHelpers.GetUninitializedObject(typeof(GalacticMapRender));
        typeof(GalacticMapRender).GetField("_state", Any)!.SetValue(galaxy, state);
        typeof(GalacticMapRender).GetField("RenderedMaps", Any)!.SetValue(galaxy, new Dictionary<string, SystemMapRendering> { [system.ID] = map });
        state.GalacticMap = galaxy;
        state.Camera = new Camera(() => new Orbital.Vector2(1360, 900));

        var window = SMWindow.GetInstance();
        window.SetActive();
        typeof(SMWindow).GetField("_spawnReferenceId", Any)!.SetValue(window, earth.Id);
        window.SpawnDesignKey = SpaceMasterDesigns.Catalog(game).First(r => r.Kind == SpawnDesignSource.Stock).Key;
        window.OpenTab = "Spawn Ship";
        screen.Frame(3);
        Assert.That(map.UIWidgets.ContainsKey("sm-orbit-preview"), Is.True, "the Spawn tab's orbit is on the map");
        Assert.That(map.UIWidgets["sm-orbit-preview"], Is.InstanceOf<OrbitOrderIcon>());

        window.OpenTab = "Entities";
        screen.Frame(2);
        Assert.That(map.UIWidgets.ContainsKey("sm-orbit-preview"), Is.False, "another tab clears it");

        // A map click while nothing is armed changes nothing.
        var clicked = typeof(SMWindow).GetMethod("MapClicked", Any)!;
        var position = typeof(SMWindow).GetField("_position_km", Any)!;
        var before = (System.Numerics.Vector3)position.GetValue(window)!;
        var click = new SDL.Event();
        click.Button.Button = 1;
        click.Button.X = 900;
        click.Button.Y = 300;
        typeof(SMWindow).GetField("_downX", Any)!.SetValue(window, 900f);
        typeof(SMWindow).GetField("_downY", Any)!.SetValue(window, 300f);
        clicked.Invoke(window, new object[] { click });
        Assert.That(position.GetValue(window), Is.EqualTo(before));

        // Armed: the click sets a position round the body, under the click, with the circular speed there.
        typeof(SMWindow).GetField("_picking", Any)!.SetValue(window, "spawn");
        clicked.Invoke(window, new object[] { click });
        var world = state.Camera.WorldCoordinate_m(900, 300) - earth.GetDataBlob<PositionDB>().AbsolutePosition;
        var placed = (System.Numerics.Vector3)position.GetValue(window)!;
        Assert.That(placed.X, Is.EqualTo(world.X / 1000).Within(Math.Abs(world.X / 1000) * 1e-4 + 1));
        Assert.That(placed.Y, Is.EqualTo(world.Y / 1000).Within(Math.Abs(world.Y / 1000) * 1e-4 + 1));
        Assert.That(typeof(SMWindow).GetField("_spawnKind", Any)!.GetValue(window), Is.EqualTo(SpawnPlacementKind.PositionVelocity));
        Assert.That(typeof(SMWindow).GetField("_picking", Any)!.GetValue(window), Is.Null, "one click only");
        var velocity = (System.Numerics.Vector3)typeof(SMWindow).GetField("_velocity_ms", Any)!.GetValue(window)!;
        double r = Math.Sqrt(world.X * world.X + world.Y * world.Y);
        double circular = Math.Sqrt(Orbital.GeneralMath.StandardGravitationalParameter(earth.GetDataBlob<MassVolumeDB>().MassDry) / r);
        Assert.That(velocity.Length(), Is.EqualTo(circular).Within(circular * 1e-3));
        Assert.That((string)typeof(SMWindow).GetField("_spawnResult", Any)!.GetValue(window)!, Does.Contain("sphere of influence"));

        // The default camera puts that click far outside the earth's sphere of influence: no orbit to show, and no fault.
        window.OpenTab = "Spawn Ship";
        screen.Frame(2);
        Assert.That(map.UIWidgets.ContainsKey("sm-orbit-preview"), Is.False);
        typeof(SMWindow).GetField("_spawnKind", Any)!.SetValue(window, SpawnPlacementKind.Lagrange);
        screen.Frame(2);
        Assert.That(map.UIWidgets.ContainsKey("sm-orbit-preview"), Is.True, "a Lagrange point's orbit round the sun");
        window.SetActive(false);
        screen.Frame(2);
        Assert.That(map.UIWidgets.ContainsKey("sm-orbit-preview"), Is.False, "closing the window clears it");
    }
}
