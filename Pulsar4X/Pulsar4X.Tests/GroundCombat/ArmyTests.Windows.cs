using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine.Api;
using SDL3;

namespace Pulsar4X.Tests.GroundCombat;

public partial class ArmyTests
{
    /// <summary>Both windows drawn without a display, by SDL's software renderer, over a battle that was fought.</summary>
    [Test]
    public void TheWindows_DrawABattle_AndAHitClickedInTheLog_IsFiredAgain()
    {
        var world = new World(_start).War();
        world.Run(TimeSpan.FromDays(2));
        var client = ClientFactory.CreateLocalClient(new EngineGameServer(world.Game));
        Assert.That(client.ConnectAsync(new ConnectRequest { PlayerName = "Tester", FactionId = world.Colony("Red home").FactionOwnerID }).Result.Success, Is.True);

        SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        SDL.SetHint("SDL_RENDER_DRIVER", "software");
        Assume.That(SDL.Init(SDL.InitFlags.Video), Is.True, "no dummy video: " + SDL.GetError());
        IntPtr window = IntPtr.Zero, renderer = IntPtr.Zero, context = IntPtr.Zero;
        var stateBefore = UpdateWindowState._uiState;
        var lifecycleBefore = GameLifecycle.Instance;
        var fontBefore = Styles.MediumFont;
        var openBefore = GroundBattleWindow.OpenHit3D;
        try
        {
            Assert.That(SDL.CreateWindowAndRenderer("ground", 1360, 860, 0, out window, out renderer), Is.True, SDL.GetError());
            context = ImGui.CreateContext();
            ImGui.SetCurrentContext(context);
            var io = ImGui.GetIO();
            io.DisplaySize = new Vector2(1360, 860);
            io.DeltaTime = 1f / 60;
            var imgui = new ImGuiSDL3Renderer(renderer);
            Styles.MediumFont = io.Fonts.AddFontFromFileTTF(Path.Combine(TestContext.CurrentContext.TestDirectory, "Resources", "Roboto-Medium.ttf"), 14);

            const BindingFlags any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var viewport = (SDL3Window)RuntimeHelpers.GetUninitializedObject(typeof(PulsarMainWindow));
            // It was never opened, so it cannot be closed.
            GC.SuppressFinalize(viewport);
            typeof(SDL3Window).GetField("Renderer", any)!.SetValue(viewport, renderer);
            var state = (GlobalUIState)RuntimeHelpers.GetUninitializedObject(typeof(GlobalUIState));
            foreach (var (name, value) in new (string, object)[] { ("ViewPort", viewport), ("GameClient", client), ("WindowManager", new WindowManager()), ("GameSettings", new GameSettings()) })
                typeof(GlobalUIState).GetProperty(name, any)!.SetValue(state, value);
            typeof(GlobalUIState).GetField("DevTools", any)!.SetValue(state, new List<DevToolRegistration>
            {
                new(GroundForcesWindow.FreeArmiesTool, "", () => world.Game.Settings.FreeArmies = !world.Game.Settings.FreeArmies, () => world.Game.Settings.FreeArmies, DevToolPlacement.SMToolbar),
            });
            state.SMenabled = true;
            ImGui.StyleColorsDark();
            ImGui.GetStyle().WindowRounding = 10;
            UpdateWindowState._uiState = state;
            // The 3D viewer reads the game's store of replays itself.
            var lifecycle = RuntimeHelpers.GetUninitializedObject(typeof(GameLifecycle));
            typeof(GameLifecycle).GetField("_game", any)!.SetValue(lifecycle, world.Game);
            typeof(GameLifecycle).GetProperty("Instance")!.SetValue(null, lifecycle);

            void Frame()
            {
                SDL.SetRenderDrawColor(renderer, 0, 0, 0, 255);
                SDL.RenderClear(renderer);
                imgui.NewFrame();
                ImGui.NewFrame();
                state.WindowManager.RenderActiveWindows();
                ImGui.Render();
                imgui.RenderDrawData(ImGui.GetDrawData());
            }
            void Click(float x, float y)
            {
                io.AddMousePosEvent(x, y);
                Frame();
                io.AddMouseButtonEvent(0, true);
                Frame();
                io.AddMouseButtonEvent(0, false);
                Frame();
            }

            FunctionBar.GetInstance().SetActive();
            var forces = GroundForcesWindow.GetInstance();
            foreach (var view in Enum.GetValues<GroundForcesWindow.View>())
            {
                forces.Open(view);
                for (int i = 0; i < 3; i++)
                    Frame();
            }
            forces.SetActive(false);

            var opened = new List<(int Target, long Sequence)>();
            GroundBattleWindow.OpenHit3D = (target, at, sequence) =>
            {
                opened.Add((target, sequence));
                DamageReplayWindow.OpenIn3D(target, at, sequence);
            };
            var playback = GroundBattleWindow.GetInstance();
            playback.Open(client.GetGroundForces().Battles[0].Id, 0);
            var player = (GroundClashPlayer)typeof(GroundBattleWindow).GetField("_player", any)!.GetValue(playback)!;
            player.Seek(player.Clash.Fire.First(f => f.Hits > 0).Beat + 0.5);
            foreach (int sight in new[] { 1, 0 })
            {
                typeof(GroundBattleWindow).GetField("_sight", any)!.SetValue(playback, sight);
                for (int i = 0; i < 3; i++)
                    Frame();
                Assert.That(player.SeenBy, Is.EqualTo(sight == 0 ? client.GetGroundForces().Battles[0].YourSide!.Value : (int?)null));
            }
            typeof(GroundBattleWindow).GetField("_onlyHits", any)!.SetValue(playback, true);
            for (int i = 0; i < 3; i++)
                Frame();
            // Down the log, till a hit is met.
            for (float y = 480; y < 820 && opened.Count == 0; y += 9)
                Click(1100, y);
            Assert.That(opened, Has.Count.EqualTo(1));
            Assert.That(world.Game.Damage.Replays.Snapshot().Any(r => r.TargetId == opened[0].Target && r.Sequence == opened[0].Sequence), Is.True, "the viewer finds it");
            for (int i = 0; i < 20; i++)
                Frame();
            var viewer = DamageReplayWindow.GetInstance();
            Assert.That(typeof(DamageReplayWindow).GetField("_xrayTabShown", any)!.GetValue(viewer), Is.True, "it shows it in 3D");
            Assert.That(typeof(DamageReplayWindow).GetField("_selectedSequence", any)!.GetValue(viewer), Is.EqualTo(opened[0].Sequence));
            viewer.SetActive(false);
            Frame();
            player.Play();
            for (int i = 0; i < 90; i++)
                Frame();
            Assert.That(player.At, Is.GreaterThan(0.5));
        }
        finally
        {
            GroundBattleWindow.OpenHit3D = openBefore;
            Styles.MediumFont = fontBefore;
            UpdateWindowState._uiState = stateBefore;
            typeof(GameLifecycle).GetProperty("Instance")!.SetValue(null, lifecycleBefore);
            if (context != IntPtr.Zero)
                ImGui.DestroyContext(context);
            if (renderer != IntPtr.Zero)
                SDL.DestroyRenderer(renderer);
            if (window != IntPtr.Zero)
                SDL.DestroyWindow(window);
            SDL.Quit();
            client.DisconnectAsync();
        }
    }
}
