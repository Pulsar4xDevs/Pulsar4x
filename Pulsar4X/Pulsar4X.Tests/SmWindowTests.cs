using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Auth;
using Pulsar4X.Galaxy;
using Pulsar4X.Ships;
using Pulsar4X.Tests.GroundCombat;

namespace Pulsar4X.Tests;

/// <summary>
/// The Space Master window's Spawn Ship and Edit Ship tabs (item 61 R3), drawn without a display. The pictures go to
/// <c>SHIP_PREVIEW_OUT</c> (default: the temp folder).
/// </summary>
[TestFixture, NonParallelizable]
public class SmWindowTests
{
    [Test]
    public void SpawnTab_ListsEveryDesignWithAPreview_AndEditTabDraws()
    {
        string folder = Environment.GetEnvironmentVariable("SHIP_PREVIEW_OUT") ?? Path.GetTempPath();
        Directory.CreateDirectory(folder);
        var (game, faction, colony) = LaunchPanelTests.Start();
        var system = (StarSystem)colony.Manager;
        using var screen = new HeadlessClient(game, faction.Id, 1360, 900);
        // The window reads the system the UI looks at through the game lifecycle.
        var state = UpdateWindowState._uiState;
        typeof(GameLifecycle).GetField("_state", HeadlessClient.Any)!.SetValue(GameLifecycle.Instance, state);
        typeof(GlobalUIState).GetProperty("SelectedStarSystemId", HeadlessClient.Any)!.SetValue(state, system.ID);

        var window = SMWindow.GetInstance();
        window.SetActive();
        // A stock design the player does not hold, so the preview is an SM copy built from the blueprint.
        var row = SpaceMasterDesigns.Catalog(game).First(r => r.Kind == SpawnDesignSource.Stock && !r.HolderFactionIds.Contains(faction.Id)
            && r.Blueprint!.Components.Count > 3 && !r.Blueprint.Station);
        window.SpawnDesignKey = row.Key;
        window.OpenTab = "Spawn Ship";
        screen.Frame(20);
        screen.Save(Path.Combine(folder, "sm-spawn-tab.png"));
        // Item 47 R3: a copy kept as the "before" picture the first time, and as the "after" one from then on.
        File.Copy(Path.Combine(folder, "sm-spawn-tab.png"), Path.Combine(folder, (File.Exists(Path.Combine(folder, "before-sm-spawn-tab.png")) ? "after" : "before") + "-sm-spawn-tab.png"), true);
        var preview = (ShipDesign?)typeof(SMWindow).GetField("_previewDesign", HeadlessClient.Any)!.GetValue(window);
        Assert.That(preview, Is.Not.Null, (string)typeof(SMWindow).GetField("_previewError", HeadlessClient.Any)!.GetValue(window)!);
        Assert.That(typeof(SMWindow).GetField("_previewModel", HeadlessClient.Any)!.GetValue(window), Is.Not.Null, "no 3D figure");

        var body = colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? info.PlanetEntity : throw new InvalidOperationException("no colony body");
        var ship = SpaceMasterShips.Spawn(game, new AuthenticationToken(game.SpaceMaster), row.Key, faction.Id, SpawnTechPreset.Maximum, null,
            ShipPlacement.Circular(body, 900_000), "SM Preview");
        Assert.That(ship, Is.Not.Null);
        Assert.That(SpaceMasterShips.Edit(game, new AuthenticationToken(game.SpaceMaster), ship!, new ShipEdit { ArmorHealth = 0.4f, ComponentHealth = 0.7f }), Is.True);
        window.EditShipId = ship!.Id;
        window.OpenTab = "Edit Ship";
        screen.Frame(10);
        screen.Save(Path.Combine(folder, "sm-edit-tab.png"));
        window.SetActive(false);
        screen.Frame();
    }
}
