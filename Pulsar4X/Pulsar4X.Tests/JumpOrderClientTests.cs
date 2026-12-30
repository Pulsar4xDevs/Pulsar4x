using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Tests.GroundCombat;
using static Pulsar4X.Tests.JumpRevealOnTransitTests;

namespace Pulsar4X.Tests;

/// <summary>
/// The player's own jump orders, sent as the client sends them (<see cref="JumpCommand"/>), through a jump point whose
/// far system is not known yet: a fleet and a single ship with a captain both go through, the system is revealed, and a
/// connected client gets the new system and the naming queue at once, while paused. The naming prompt is then drawn by
/// the window manager, as the real client draws its windows.
/// </summary>
[TestFixture]
[NonParallelizable]
public class JumpOrderClientTests
{
    static void SeatCaptain(Scene s)
    {
        var captain = CommanderFactory.CreateShipCaptain(s.Game);
        s.Ship.Blob<ShipInfoDB>().CommanderID = CommanderFactory.Create(s.Sol, s.Faction, captain).Id;
        captain.AssignedTo = s.Ship.Id;
    }

    static Entity FleetOf(Scene s) =>
        s.Sol.GetAllEntitiesWithDataBlob<FleetDB>().First(f => f.FactionOwnerID == s.Faction && f.Blob<FleetDB>().Children.Contains(s.Ship));

    async Task<(Scene s, HeadlessClient screen, StarSystem far)> JumpByCommand(bool fleetOrder)
    {
        var s = Build();
        SurveyAndBuild(s);
        SeatCaptain(s);
        var screen = _screen = new HeadlessClient(s.Game, s.Faction, height: 1000);
        var state = UpdateWindowState._uiState;
        state.SMenabled = false;
        // What ActivateGameUI does for this window; ActivateGameUI itself needs the map, which the headless state lacks.
        SystemNamingWindow.GetInstance();
        s.Ship.Blob<PositionDB>().SetParent(s.Gate.OwningEntity);
        int target = fleetOrder ? FleetOf(s).Id : s.Ship.Id;
        var result = await screen.Client.SubmitCommandAsync(new JumpCommand(target, s.Gate.OwningEntity!.Id));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        for (int i = 0; i < 20 && s.Ship.Manager == s.Sol; i++)
            await screen.Client.SetTimeControlAsync(new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromHours(6)));
        await Task.Delay(300);
        screen.Client.Update();
        Assert.That(s.Ship.Manager, Is.Not.SameAs(s.Sol), "the ship went through");
        return (s, screen, (StarSystem)s.Ship.Manager!);
    }

    [Test]
    public async Task AFleetJumpOrder_RevealsTheSystem_AndTheClientGetsItAndTheNamingQueue_WhilePaused(
        [Values(true, false)] bool fleetOrder)
    {
        var (s, screen, far) = await JumpByCommand(fleetOrder);
        using (screen)
        {
            Assert.That(s.Game.TimePulse.IsRunning, Is.False, "the jump exit pauses the clock by default");
            Assert.That(Info(s).KnownSystems, Does.Contain(far.ManagerID));
            if (fleetOrder)
                Assert.That(FleetOf(s).Manager, Is.SameAs(far), "the fleet followed its ships");
            var galaxy = screen.Client.Galaxy;
            Assert.That(galaxy.KnownSystems.Select(k => k.SystemId), Does.Contain(far.ManagerID), "the client has the new system");
            Assert.That(galaxy.GetSystem(far.ManagerID), Is.Not.Null);
            Assert.That(galaxy.Faction!.SystemsToName.Select(x => x.SystemId), Is.EqualTo(new[] { far.ManagerID }),
                "the naming queue reached the client without waiting for a later update");

            // Drawn through the window manager, while the window is not marked active.
            Assert.That(UpdateWindowState._uiState.WindowManager.TryGetUniqueWindow<SystemNamingWindow>(out var window), Is.True);
            Assert.That(window!.GetActive(), Is.False);
            screen.Frame(4);
            Assert.That(PromptDrawn(), Is.True, "the naming prompt is drawn");

            // Closing every window does not hide a prompt that is waiting.
            UpdateWindowState._uiState.WindowManager.CloseAllWindows();
            screen.Frame(3);
            Assert.That(PromptDrawn(), Is.True, "still drawn after CloseAllWindows");

            // A save brought on screen again registers the window again (ActivateGameUI runs on load too).
            UpdateWindowState._uiState.WindowManager.UnloadAllWindows();
            Assert.That(UpdateWindowState._uiState.WindowManager.TryGetUniqueWindow<SystemNamingWindow>(out _), Is.False);
            SystemNamingWindow.GetInstance();
            screen.Frame(3);
            Assert.That(PromptDrawn(), Is.True, "drawn again after the windows were unloaded and registered again");
        }
    }

    /// <summary>Whether the naming prompt is on screen: its box, in the upper middle, is not the empty background.</summary>
    bool PromptDrawn()
    {
        string path = Path.Combine(Path.GetTempPath(), "jump-order-prompt-" + Guid.NewGuid().ToString("N") + ".png");
        _screen!.Save(path);
        var surface = SDL3.SDL.LoadPNG(path);
        File.Delete(path);
        Assert.That(surface, Is.Not.EqualTo(IntPtr.Zero), SDL3.SDL.GetError());
        int lit = 0;
        // The prompt sits centred across the top fifth to third of a 1360x1000 screen.
        for (int y = 170; y < 330; y++)
            for (int x = 500; x < 860; x++)
            {
                SDL3.SDL.ReadSurfacePixel(surface, x, y, out byte r, out byte g, out byte b, out _);
                if (r + g + b > 90)
                    lit++;
            }
        SDL3.SDL.DestroySurface(surface);
        return lit > 2000;
    }

    HeadlessClient? _screen;
}
