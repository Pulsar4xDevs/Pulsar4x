using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using SDL3;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The client's own windows drawn without a display, by SDL's software renderer, as a player of one faction sees them.</summary>
sealed class HeadlessClient : IDisposable
{
    public const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    readonly GlobalUIState _stateBefore = UpdateWindowState._uiState;
    readonly GameLifecycle _lifecycleBefore = GameLifecycle.Instance;
    readonly ImFontPtr _fontBefore = Styles.MediumFont;
    readonly IntPtr _mainBefore = SDL3Window.MainRenderer, _window, _renderer, _context;
    readonly ImGuiSDL3Renderer _imgui;
    readonly GlobalUIState _state;
    // Its textures are of one renderer.
    static readonly FieldInfo _surfaces = typeof(BodySurfaceCache).GetField("s_shared", BindingFlags.Static | BindingFlags.NonPublic)!;
    readonly object? _surfacesBefore = _surfaces.GetValue(null);

    public IGameClient Client { get; }
    /// <summary>Draws the map under the windows, with the renderer.</summary>
    public Action<IntPtr>? Map { get; set; }
    /// <summary>The middle of each control of the unit designer that was in view in the last frame, by its name (<see cref="GroundUnitDesigner.ItemDrawn"/>).</summary>
    public Dictionary<string, Vector2> Items { get; } = new();
    /// <summary>And the middle of its right edge.</summary>
    public Dictionary<string, Vector2> ItemEnds { get; } = new();

    public HeadlessClient(Game game, int factionId, int width = 1360, int height = 860)
    {
        _surfaces.SetValue(null, null);
        // Where the panels are does not hang on the test before: clicks go to places on the screen.
        typeof(DockLayout).GetField("_wideOnlyFrame", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, -10);
        typeof(DockLayout).GetField("_panelWidth", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, 0f);
        DockLayout.BarRight = 0;
        GroundDesignUi.HideStock = false;
        Client = ClientFactory.CreateLocalClient(new EngineGameServer(game));
        Assert.That(Client.ConnectAsync(new ConnectRequest { PlayerName = "Tester", FactionId = factionId }).Result.Success, Is.True);
        Client.Update();
        SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        SDL.SetHint("SDL_RENDER_DRIVER", "software");
        Assume.That(SDL.Init(SDL.InitFlags.Video), Is.True, "no dummy video: " + SDL.GetError());
        Assert.That(SDL.CreateWindowAndRenderer("ground", width, height, 0, out _window, out _renderer), Is.True, SDL.GetError());
        // Nor do the places of the windows, which ImGui keeps there.
        File.Delete("imgui.ini");
        _context = ImGui.CreateContext();
        ImGui.SetCurrentContext(_context);
        var io = ImGui.GetIO();
        io.DisplaySize = new Vector2(width, height);
        io.DeltaTime = 1f / 60;
        _imgui = new ImGuiSDL3Renderer(_renderer);
        Styles.MediumFont = io.Fonts.AddFontFromFileTTF(Path.Combine(TestContext.CurrentContext.TestDirectory, "Resources", "Roboto-Medium.ttf"), 14);

        var viewport = (SDL3Window)RuntimeHelpers.GetUninitializedObject(typeof(PulsarMainWindow));
        // It was never opened, so it cannot be closed.
        GC.SuppressFinalize(viewport);
        typeof(SDL3Window).GetField("Renderer", Any)!.SetValue(viewport, _renderer);
        typeof(SDL3Window).GetProperty("MainRenderer")!.SetValue(null, _renderer);
        _state = (GlobalUIState)RuntimeHelpers.GetUninitializedObject(typeof(GlobalUIState));
        foreach (var (name, value) in new (string, object)[] { ("ViewPort", viewport), ("GameClient", Client), ("WindowManager", new WindowManager()), ("GameSettings", new Pulsar4X.Client.GameSettings()) })
            typeof(GlobalUIState).GetProperty(name, Any)!.SetValue(_state, value);
        typeof(GlobalUIState).GetField("DevTools", Any)!.SetValue(_state, new List<DevToolRegistration>
        {
            new(GroundForcesWindow.FreeArmiesTool, "", () => game.Settings.FreeArmies = !game.Settings.FreeArmies, () => game.Settings.FreeArmies, DevToolPlacement.SMToolbar),
        });
        DevToolWindows.RegisterGroundDesigners(_state);
        _state.SMenabled = true;
        ImGui.StyleColorsDark();
        ImGui.GetStyle().WindowRounding = 10;
        UpdateWindowState._uiState = _state;
        GroundUnitDesigner.ItemDrawn = name =>
        {
            if (!ImGui.IsItemVisible())
                return;
            Items[name] = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
            ItemEnds[name] = new Vector2(ImGui.GetItemRectMax().X, Items[name].Y);
        };
        // The 3D viewers read the game itself.
        var lifecycle = RuntimeHelpers.GetUninitializedObject(typeof(GameLifecycle));
        typeof(GameLifecycle).GetField("_game", Any)!.SetValue(lifecycle, game);
        typeof(GameLifecycle).GetProperty("Instance")!.SetValue(null, lifecycle);
    }

    /// <summary>
    /// All that the client does for a frame, without handing it to SDL. Its software renderer takes 100 ms for a screen, and does so in the middle of the
    /// next frame that changes a texture: with <see cref="Frame"/> nothing else could be timed.
    /// </summary>
    public void FrameUnseen()
    {
        _imgui.NewFrame();
        ImGui.NewFrame();
        Items.Clear();
        _state.WindowManager.RenderActiveWindows();
        ImGui.Render();
    }

    public void Frame(int times = 1)
    {
        for (int i = 0; i < times; i++)
        {
            SDL.SetRenderDrawColor(_renderer, 0, 0, 0, 255);
            SDL.RenderClear(_renderer);
            _imgui.NewFrame();
            ImGui.NewFrame();
            Map?.Invoke(_renderer);
            Items.Clear();
            _state.WindowManager.RenderActiveWindows();
            ImGui.Render();
            _imgui.RenderDrawData(ImGui.GetDrawData());
        }
    }

    /// <summary>What is on the screen now, as a picture.</summary>
    public void Save(string path)
    {
        var surface = SDL.RenderReadPixels(_renderer, null);
        Assert.That(surface, Is.Not.EqualTo(IntPtr.Zero), SDL.GetError());
        Assert.That(SDL.SavePNG(surface, path), Is.True, SDL.GetError());
        SDL.DestroySurface(surface);
    }

    public void Click(float x, float y)
    {
        var io = ImGui.GetIO();
        io.AddMousePosEvent(x, y);
        Frame();
        io.AddMouseButtonEvent(0, true);
        Frame();
        io.AddMouseButtonEvent(0, false);
        Frame();
    }

    /// <summary>On a control of the unit designer, and what comes of it is drawn.</summary>
    public void Click(string item)
    {
        Assert.That(Items.Keys, Does.Contain(item));
        Click(Items[item].X, Items[item].Y);
        Frame(3);
    }

    public void Dispose()
    {
        GroundUnitDesigner.ItemDrawn = null;
        _surfaces.SetValue(null, _surfacesBefore);
        Styles.MediumFont = _fontBefore;
        UpdateWindowState._uiState = _stateBefore;
        typeof(SDL3Window).GetProperty("MainRenderer")!.SetValue(null, _mainBefore);
        typeof(GameLifecycle).GetProperty("Instance")!.SetValue(null, _lifecycleBefore);
        ImGui.DestroyContext(_context);
        SDL.DestroyRenderer(_renderer);
        SDL.DestroyWindow(_window);
        SDL.Quit();
        Client.DisconnectAsync();
    }
}
