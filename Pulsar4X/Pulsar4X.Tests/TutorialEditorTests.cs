using System;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Comms;
using Pulsar4X.Engine;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>Editing the tutorial while a game runs: the running step stays put, and the editor window draws with and without a game.</summary>
[TestFixture]
[NonParallelizable]
public class TutorialEditorTests
{
    Game _game = null!;
    Entity _player = null!;

    [OneTimeSetUp]
    public void CreateGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        _game = created.game;
        _player = created.faction;
    }

    [SetUp]
    public void Start()
    {
        if (_player.HasDataBlob<FactionCommsDB>())
            _player.RemoveDataBlob<FactionCommsDB>();
        Assert.That(TutorialDirector.Start(_player, Now), Is.Null);
        Assert.That(TutorialDirector.Advance(_player, "welcome", Now), Is.Null);
    }

    [TearDown]
    public void RestoreSteps() => Assert.That(TutorialDirector.ReloadSteps(), Is.Null);

    DateTime Now => _game.TimePulse.GameGlobalDateTime;
    FactionCommsDB Db => FactionComms.Of(_player);
    string? CurrentId => TutorialDirector.Current(Db)?.Id;
    CommsMessage[] Pending => Db.Messages.Where(m => !m.Dismissed).ToArray();

    [Test]
    public void MovingTheRunningStep_KeepsItRunning()
    {
        var steps = TutorialDirector.Steps.ToList();
        var message = Pending.Single();
        steps.Reverse();
        Assert.That(TutorialDirector.ApplySteps(steps, _game), Is.Null);
        Assert.That(CurrentId, Is.EqualTo("find-home"));
        Assert.That(Pending.Single(), Is.SameAs(message));
    }

    [Test]
    public void EditingOrRenamingTheRunningStep_UpdatesItsMessage()
    {
        var steps = TutorialDirector.Steps.ToList();
        int messageId = Pending.Single().Id;
        steps[1] = steps[1] with { Id = "renamed", Title = "To {planet}" };
        Assert.That(TutorialDirector.ApplySteps(steps, _game), Is.Null);
        Assert.That(CurrentId, Is.EqualTo("renamed"));
        var message = Pending.Single();
        Assert.That((message.Id, message.TutorialStepId, message.Title), Is.EqualTo((messageId, "renamed", "To Earth")));
        Assert.That(TutorialDirector.Advance(_player, "renamed", Now), Is.Null);
        Assert.That(CurrentId, Is.EqualTo("pin-zoom"));
    }

    [Test]
    public void DeletingTheRunningStep_PostsTheNext_OrCompletes()
    {
        var steps = TutorialDirector.Steps.ToList();
        steps.RemoveAt(1);
        Assert.That(TutorialDirector.ApplySteps(steps, _game), Is.Null);
        Assert.That(CurrentId, Is.EqualTo("pin-zoom"));
        Assert.That(Pending.Single().TutorialStepId, Is.EqualTo("pin-zoom"));

        Assert.That(TutorialDirector.ApplySteps(steps.Take(1).ToList(), _game), Is.Null);
        Assert.That(Db.TutorialState, Is.EqualTo(TutorialState.Completed));
        Assert.That(Pending, Is.Empty);
    }

    [Test]
    public void JumpingBack_PostsEveryStepAgain()
    {
        Assert.That(TutorialDirector.JumpTo(_player, "colony", Now), Is.Null);
        Assert.That(TutorialDirector.StatusOf(_player, 0), Is.EqualTo(TutorialStepStatus.Done));
        Assert.That(TutorialDirector.StatusOf(_player, 2), Is.EqualTo(TutorialStepStatus.PassedOver));
        Assert.That(TutorialDirector.StatusOf(_player, 3), Is.EqualTo(TutorialStepStatus.Active));
        Assert.That(TutorialDirector.StatusOf(_player, 4), Is.EqualTo(TutorialStepStatus.Pending));

        TutorialDirector.Skip(_player);
        Assert.That(TutorialDirector.StatusOf(_player, 3), Is.EqualTo(TutorialStepStatus.Skipped));
        Assert.That(TutorialDirector.JumpTo(_player, "nowhere", Now), Is.Not.Null);
        Assert.That(TutorialDirector.JumpTo(_player, "welcome", Now), Is.Null, "a skipped tutorial restarts");
        Assert.That(Pending.Single().TutorialStepId, Is.EqualTo("welcome"));
        Assert.That(TutorialDirector.Advance(_player, "welcome", Now), Is.Null);
        Assert.That(Pending.Single().TutorialStepId, Is.EqualTo("find-home"), "posted again, not the old dismissed message");
    }

    [Test]
    public void TheWindow_DrawsEveryStep_WithAndWithoutAGame()
    {
        SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        SDL.SetHint("SDL_RENDER_DRIVER", "software");
        Assume.That(SDL.Init(SDL.InitFlags.Video), Is.True, "no dummy video: " + SDL.GetError());
        IntPtr window = IntPtr.Zero, renderer = IntPtr.Zero, context = IntPtr.Zero;
        try
        {
            Assert.That(SDL.CreateWindowAndRenderer("tutorial", 1200, 1600, 0, out window, out renderer), Is.True, SDL.GetError());
            context = ImGui.CreateContext();
            ImGui.SetCurrentContext(context);
            var io = ImGui.GetIO();
            io.DisplaySize = new Vector2(1200, 1600);
            io.DeltaTime = 1f / 60;
            var imgui = new ImGuiSDL3Renderer(renderer);
            var editor = new TutorialEditorWindow();
            void Frame(Game? game, Entity? faction)
            {
                imgui.NewFrame();
                ImGui.NewFrame();
                ImGui.SetNextWindowPos(Vector2.Zero);
                ImGui.SetNextWindowSize(io.DisplaySize);
                ImGui.Begin("tutorial", ImGuiWindowFlags.NoDecoration);
                editor.DrawContents(game, faction);
                ImGui.End();
                ImGui.Render();
                imgui.RenderDrawData(ImGui.GetDrawData());
            }

            for (int i = 0; i < TutorialDirector.Steps.Count; i++)
            {
                editor.Select(i);
                Frame(null, null);
                Frame(_game, null);
                Frame(_game, _player);
            }
            Assert.That(editor.Dirty, Is.False, "drawing a step does not edit it");

            // Delete down to nothing: never applied, never thrown.
            var running = TutorialDirector.Steps;
            editor.Select(0);
            while (editor.Draft.Count > 0)
                editor.Delete();
            editor.Apply(_game);
            Frame(_game, _player);
            Assert.That(TutorialDirector.Steps, Is.SameAs(running));

            editor.Insert(running[0]);
            editor.Insert(running[1]);
            editor.Move(-1);
            editor.Apply(_game);
            Frame(_game, _player);
            Assert.That(TutorialDirector.Steps.Select(s => s.Id), Is.EqualTo(new[] { "find-home", "welcome" }));
            Assert.That(editor.Dirty, Is.True);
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
