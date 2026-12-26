using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>
/// Discord #game-feedback fixes: the clock's step chip follows a loaded save's tick length, and the Follow Shuttle pill
/// stays behind regular windows.
/// </summary>
[TestFixture]
public class FeedbackFixes1226Tests
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    // ---- Time step after reload ------------------------------------------------------------------------------

    [TestCase(1, 0, 0, 0, "1 day", 1, 4)]
    [TestCase(0, 1, 0, 0, "1 hour", 1, 3)]
    [TestCase(0, 6, 0, 0, "6 hours", 6, 3)]
    [TestCase(7, 0, 0, 0, "1 week", 1, 5)]
    [TestCase(30, 0, 0, 0, "1 month", 1, 6)]
    [TestCase(0, 0, 5, 0, "5 minutes", 5, 2)]
    [TestCase(0, 0, 0, 250, "250 milliseconds", 250, 0)]
    [TestCase(3, 0, 0, 0, "3 days", 3, 4)]
    public void SplitStep_PicksTheLargestWholeUnit(int days, int hours, int minutes, int ms, string text, int value, int unit)
    {
        var span = new TimeSpan(days, hours, minutes, 0) + TimeSpan.FromMilliseconds(ms);
        Assert.That(TimeControl.SplitStep(span), Is.EqualTo((value, unit)));
        var clock = NewClock(null);
        Set(clock, "_timeSpanValue", value);
        Set(clock, "_timeSpanType", unit);
        Assert.That(clock.StepLengthText, Is.EqualTo(text));
    }

    [Test]
    public void LoadedSave_WithAOneDayStep_ShowsOneDay_OnceTheGalaxyHasIt()
    {
        // Built before any game: the controls keep their defaults.
        var clock = NewClock(null);
        clock.SyncFromGame();
        Assert.That(clock.StepLengthText, Is.EqualTo("1 hour"));

        // A game is bound; the client galaxy still holds its default 1 hour until the first push.
        var galaxy = new Galaxy();
        Bind(galaxy);
        clock.SyncFromGame();
        Assert.That(clock.StepLengthText, Is.EqualTo("1 hour"));

        // The loaded save's clock arrives: 1 day.
        galaxy.Time = galaxy.Time with { TickLength = TimeSpan.FromDays(1) };
        clock.SyncFromGame();
        Assert.That(clock.StepLengthText, Is.EqualTo("1 day"));
        Assert.That(clock.ShowsTimeOfDay, Is.False);
    }

    [Test]
    public void BuiltWhileTheSaveIsLoaded_AOneDayStep_ShowsOneDayNotTwentyFourHours()
    {
        var galaxy = new Galaxy { Time = new TimeState(default, false, false, TimeSpan.FromDays(1), TimeSpan.FromMilliseconds(100)) };
        Bind(galaxy);
        var clock = NewClock(galaxy);
        Assert.That(clock.StepLengthText, Is.EqualTo("1 day"));
    }

    [Test]
    public void ManualStepChange_IsKeptUntilEchoed_AndKeepsItsUnit()
    {
        var galaxy = new Galaxy { Time = new TimeState(default, false, false, TimeSpan.FromDays(1), TimeSpan.FromSeconds(1)) };
        Bind(galaxy);
        var clock = NewClock(galaxy);
        Assert.That(clock.StepLengthText, Is.EqualTo("1 day"));

        // The player picks 24 hours.
        Set(clock, "_timeSpanValue", 24);
        Set(clock, "_timeSpanType", 3);
        typeof(TimeControl).GetMethod("AdjustTimeSpan", Any)!.Invoke(clock, null);
        Assert.That(galaxy.LastRequest?.TickLength, Is.EqualTo(TimeSpan.FromHours(24)));

        // Not echoed yet: the sync leaves the player's choice alone.
        clock.SyncFromGame();
        Assert.That(clock.StepLengthText, Is.EqualTo("24 hours"));

        // Echoed (same length as 1 day): still 24 hours.
        galaxy.Time = galaxy.Time with { TickLength = TimeSpan.FromHours(24) };
        clock.SyncFromGame();
        Assert.That(clock.StepLengthText, Is.EqualTo("24 hours"));

        // Later the game's step changes from elsewhere: follow it.
        galaxy.Time = galaxy.Time with { TickLength = TimeSpan.FromMinutes(5) };
        clock.SyncFromGame();
        Assert.That(clock.StepLengthText, Is.EqualTo("5 minutes"));
    }

    [Test]
    public void LoadingAnotherSave_WhileAChangeIsPending_FollowsTheLoadedStep()
    {
        var galaxy = new Galaxy { Time = new TimeState(default, false, false, TimeSpan.FromHours(1), TimeSpan.FromSeconds(1)) };
        Bind(galaxy);
        var clock = NewClock(galaxy);
        Set(clock, "_timeSpanValue", 2);
        typeof(TimeControl).GetMethod("AdjustTimeSpan", Any)!.Invoke(clock, null);

        galaxy.Time = galaxy.Time with { TickLength = TimeSpan.FromDays(1) };
        clock.SyncFromGame();
        Assert.That(clock.StepLengthText, Is.EqualTo("1 day"));
    }

    [Test]
    public void Frequency_FollowsTheGame_AndKeepsTheUnitPickedInTheCombo()
    {
        var galaxy = new Galaxy();
        Bind(galaxy);
        var clock = NewClock(galaxy);
        galaxy.Time = galaxy.Time with { TickFrequency = TimeSpan.FromMilliseconds(100) };
        clock.SyncFromGame();
        Assert.That(Get<float>(clock, "_freqTimeSpanValue"), Is.EqualTo(100f));
        Assert.That(Get<int>(clock, "_freqSpanType"), Is.EqualTo(0));

        // Combo switched to seconds: ReadFreqency shows 0.1 seconds; the sync must not flip it back.
        Set(clock, "_freqSpanType", 1);
        typeof(TimeControl).GetMethod("ReadFreqency", Any)!.Invoke(clock, null);
        clock.SyncFromGame();
        Assert.That(Get<int>(clock, "_freqSpanType"), Is.EqualTo(1));
        Assert.That(Get<float>(clock, "_freqTimeSpanValue"), Is.EqualTo(0.1f).Within(1e-6));
    }

    static void Set(object target, string field, object value) => typeof(TimeControl).GetField(field, Any)!.SetValue(target, value);
    static T Get<T>(object target, string field) => (T)typeof(TimeControl).GetField(field, Any)!.GetValue(target)!;

    static GlobalUIState _state = null!;

    static void Bind(Galaxy? galaxy)
    {
        _state = (GlobalUIState)RuntimeHelpers.GetUninitializedObject(typeof(GlobalUIState));
        typeof(GlobalUIState).GetProperty("GameClient", Any)!.SetValue(_state, galaxy == null ? null : MakeClient(galaxy));
        typeof(UpdateWindowState).GetField("_uiState", Any)!.SetValue(null, _state);
    }

    static TimeControl NewClock(Galaxy? galaxy)
    {
        Bind(galaxy);
        return (TimeControl)Activator.CreateInstance(typeof(TimeControl), nonPublic: true)!;
    }

    public sealed class Galaxy : IClientGalaxy
    {
        public TimeState Time { get; set; } = new(default, false, false, TimeSpan.FromHours(1), TimeSpan.FromSeconds(1));
        public TimeControlRequest? LastRequest;
        public IReadOnlyCollection<SystemSummary> KnownSystems => Array.Empty<SystemSummary>();
        public IClientSystem? GetSystem(string systemId) => null;
        public IReadOnlyList<FleetSnapshot> Fleets => Array.Empty<FleetSnapshot>();
        public IReadOnlyList<ShipSnapshot> UnattachedShips => Array.Empty<ShipSnapshot>();
        public FactionSnapshot? Faction => null;
        public ResearchSnapshot? Research => null;
        public ComponentDesignsSnapshot? ComponentDesigns => null;
        public IReadOnlyList<CommanderSnapshot> Commanders => Array.Empty<CommanderSnapshot>();
        public IReadOnlyList<FactionStanceRow> Stances => Array.Empty<FactionStanceRow>();
        public IReadOnlyList<FreeAgentSnapshot> FreeAgents => Array.Empty<FreeAgentSnapshot>();
        public IReadOnlyList<LogEvent> EventLog => Array.Empty<LogEvent>();
        public CommsSnapshot Comms => CommsSnapshot.Empty;
    }

    public class ClientProxy : DispatchProxy
    {
        public Galaxy Galaxy = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case "get_Galaxy": return Galaxy;
                case "SetTimeControlAsync":
                    Galaxy.LastRequest = (TimeControlRequest)args![0]!;
                    return Task.CompletedTask;
            }
            throw new NotSupportedException(method.Name);
        }
    }

    static IGameClient MakeClient(Galaxy galaxy)
    {
        var client = DispatchProxy.Create<IGameClient, ClientProxy>();
        ((ClientProxy)(object)client).Galaxy = galaxy;
        return client;
    }

    // ---- Follow Shuttle pill behind regular windows ----------------------------------------------------------

    [Test]
    public void FollowPill_SentToBack_IsUnderARegularWindow_ButWorksWhenUncovered()
    {
        SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        SDL.SetHint("SDL_RENDER_DRIVER", "software");
        Assume.That(SDL.Init(SDL.InitFlags.Video), Is.True, "no dummy video: " + SDL.GetError());
        IntPtr window = IntPtr.Zero, renderer = IntPtr.Zero, context = IntPtr.Zero;
        try
        {
            Assert.That(SDL.CreateWindowAndRenderer("follow-pill", 1000, 600, 0, out window, out renderer), Is.True, SDL.GetError());
            context = ImGui.CreateContext();
            ImGui.SetCurrentContext(context);
            var io = ImGui.GetIO();
            io.DisplaySize = new Vector2(1000, 600);
            io.DeltaTime = 1f / 60;
            var imgui = new ImGuiSDL3Renderer(renderer);

            bool regularOpen = true;
            bool regularHovered = false, pillHovered = false, regularClicked = false, pillClicked = false;

            void Frame()
            {
                imgui.NewFrame();
                ImGui.NewFrame();
                regularHovered = pillHovered = regularClicked = pillClicked = false;
                // Regular windows first, as PulsarMainWindow.RenderUI does.
                if (regularOpen)
                {
                    ImGui.SetNextWindowPos(new Vector2(300, 300), ImGuiCond.Always);
                    ImGui.SetNextWindowSize(new Vector2(400, 300), ImGuiCond.Always);
                    ImGui.Begin("Fleets & Orders", ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBringToFrontOnFocus);
                    ImGui.SetCursorScreenPos(new Vector2(470, 540));
                    regularClicked = ImGui.Button("Execute", new Vector2(80, 30));
                    regularHovered = ImGui.IsItemHovered();
                    ImGui.End();
                }
                // Then the pill at bottom centre, sent to the back.
                ImGui.SetNextWindowPos(new Vector2(500, 588), ImGuiCond.Always, new Vector2(0.5f, 1f));
                ImGui.Begin("###traffic-follow-bar", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBringToFrontOnFocus);
                TrafficFollowBar.SendCurrentWindowToBack();
                pillClicked = ImGui.Button("Follow Shuttle");
                pillHovered = ImGui.IsItemHovered();
                ImGui.End();
                ImGui.Render();
                imgui.RenderDrawData(ImGui.GetDrawData());
            }

            for (int i = 0; i < 4; i++) Frame();

            // Over the Execute button, which the pill overlaps.
            io.AddMousePosEvent(510, 566);
            for (int i = 0; i < 3; i++) Frame();
            Assert.That(regularHovered, Is.True, "Execute is the one under the mouse");
            Assert.That(pillHovered, Is.False, "the pill behind does not take the hover");
            io.AddMouseButtonEvent(0, true);
            Frame();
            io.AddMouseButtonEvent(0, false);
            Frame();
            Assert.That(regularClicked, Is.True, "Execute gets the click");
            Assert.That(pillClicked, Is.False);

            // Close the regular window: the pill is clickable again.
            regularOpen = false;
            for (int i = 0; i < 3; i++) Frame();
            Assert.That(pillHovered, Is.True, "uncovered pill is hovered");
            io.AddMouseButtonEvent(0, true);
            Frame();
            io.AddMouseButtonEvent(0, false);
            Frame();
            Assert.That(pillClicked, Is.True, "uncovered pill gets the click");
        }
        finally
        {
            if (context != IntPtr.Zero) ImGui.DestroyContext(context);
            if (renderer != IntPtr.Zero) SDL.DestroyRenderer(renderer);
            if (window != IntPtr.Zero) SDL.DestroyWindow(window);
            SDL.Quit();
        }
    }
}
