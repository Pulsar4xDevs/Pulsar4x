using System;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Client;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>Settings opened from the title screen stays open when the mouse moves, and closing it brings the title screen back.</summary>
[TestFixture, NonParallelizable]
public class TitleScreenSettingsTests
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    [TestCase(false)]
    [TestCase(true)]
    public void Settings_StaysOpenThroughInput_AndClosingReturnsToTheRightScreen(bool inGame)
    {
        SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        SDL.SetHint("SDL_RENDER_DRIVER", "software");
        Assume.That(SDL.Init(SDL.InitFlags.Video), Is.True, "no dummy video: " + SDL.GetError());

        var stateBefore = UpdateWindowState._uiState;
        var fontBefore = Styles.MediumFont;
        bool saveBefore = GameSettings.SaveDisabled;
        IntPtr window = IntPtr.Zero, renderer = IntPtr.Zero, context = IntPtr.Zero;
        try
        {
            GameSettings.SaveDisabled = true;
            Assert.That(SDL.CreateWindowAndRenderer("title-settings", 1360, 900, 0, out window, out renderer), Is.True, SDL.GetError());
            context = ImGui.CreateContext();
            ImGui.SetCurrentContext(context);
            var io = ImGui.GetIO();
            io.DisplaySize = new Vector2(1360, 900);
            io.DeltaTime = 1f / 60;
            var imgui = new ImGuiSDL3Renderer(renderer);
            Styles.MediumFont = io.Fonts.AddFontFromFileTTF(Path.Combine(TestContext.CurrentContext.TestDirectory, "Resources", "Roboto-Medium.ttf"), 14);

            var main = (PulsarMainWindow)RuntimeHelpers.GetUninitializedObject(typeof(PulsarMainWindow));
            GC.SuppressFinalize(main);
            var state = (GlobalUIState)RuntimeHelpers.GetUninitializedObject(typeof(GlobalUIState));
            typeof(GlobalUIState).GetProperty("WindowManager", Any)!.SetValue(state, new WindowManager());
            typeof(GlobalUIState).GetField("UserOrbitSettingsMtx", Any)!.SetValue(state, new System.Collections.Generic.List<System.Collections.Generic.List<UserOrbitSettings>>());
            typeof(GlobalUIState).GetField("DevTools", Any)!.SetValue(state, new System.Collections.Generic.List<DevToolRegistration>());
            typeof(GlobalUIState).GetProperty("ViewPort", Any)!.SetValue(state, main);
            typeof(GlobalUIState).GetProperty("GameSettings", Any)!.SetValue(state, new GameSettings());
            if (inGame)
                typeof(GlobalUIState).GetProperty("GameClient", Any)!.SetValue(state, DispatchProxy.Create<Pulsar4X.Api.IGameClient, UnusedGameClient>());
            typeof(PulsarMainWindow).GetField("_state", Any)!.SetValue(main, state);
            UpdateWindowState._uiState = state;

            var menu = MainMenuItems.GetInstance();
            menu.SetActive(false);
            var settings = SettingsWindow.GetInstance();
            if (inGame)
                settings.ToggleActive();
            else
                settings.OpenFromTitle();

            void Frames(int count)
            {
                for (int i = 0; i < count; i++)
                {
                    imgui.NewFrame();
                    ImGui.NewFrame();
                    settings.Display();
                    ImGui.Render();
                }
            }

            void Input()
            {
                var mouse = new SDL.Event { Type = (uint)SDL.EventType.MouseMotion };
                if (!inGame)
                    main.HandleEvent(mouse);
            }

            Frames(5);
            for (int i = 0; i < 3; i++)
            {
                Input();
                Frames(1);
                Assert.That(settings.GetActive(), Is.True);
                Assert.That(menu.GetActive(), Is.False, "the menu must not cover Settings");
            }

            settings.SetActive(false);
            Frames(1);
            Input();
            Assert.That(menu.GetActive(), Is.EqualTo(!inGame));

            // Opening it again works the same way.
            if (inGame)
            {
                settings.ToggleActive();
            }
            else
            {
                menu.SetActive(false);
                settings.OpenFromTitle();
            }
            Frames(3);
            Input();
            Assert.That(settings.GetActive(), Is.True);
            Assert.That(menu.GetActive(), Is.False);
        }
        finally
        {
            UpdateWindowState._uiState = stateBefore;
            Styles.MediumFont = fontBefore;
            GameSettings.SaveDisabled = saveBefore;
            if (context != IntPtr.Zero)
                ImGui.DestroyContext(context);
            if (renderer != IntPtr.Zero)
                SDL.DestroyRenderer(renderer);
            if (window != IntPtr.Zero)
                SDL.DestroyWindow(window);
            SDL.Quit();
        }
    }


    public class UnusedGameClient : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.ReturnType is { IsValueType: true } type && type != typeof(void)
                ? Activator.CreateInstance(type) : null;
    }
}
