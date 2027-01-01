using System;
using System.Globalization;
using System.IO;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Hosting;

/// <summary>Why a server cannot be started right now.</summary>
public enum HostBlock { None, ExistingServer, InvalidSettings, PortInUse, ServerNotFound }

/// <summary>The answer to "can a server start": <see cref="Message"/> is player-facing and says whether a game was written.</summary>
public sealed record HostPreflight(HostBlock Block, string? Message, HostedServerRecord? Existing)
{
    public bool Ok => Block == HostBlock.None;
}

/// <summary>The player-facing text for the things that stop a server starting. Pure.</summary>
public static class HostStartMessages
{
    public static string ExistingServer(HostedServerRecord record, string consequence)
    {
        string save = HostDisplayText.Safe(Path.GetFileName(record.SavePath));
        string started = record.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return $"A hosted server is already running on this computer (port {record.Port}, hosting {save}, started {started}). "
            + $"Only one can run at a time. {consequence}";
    }

    public static string PortInUse(int port, string consequence)
        => $"Port {port} is already in use on this computer, by another program or by a server this game does not know about. "
            + $"{consequence} Pick another port.";

    public static string ServerNotFound(string consequence)
        => $"Could not find {ServerHostCommand.ProgramName} next to the game. {consequence} Set {ServerHostCommand.OverrideVariable} to its path.";

    /// <summary>The error after a game was written and the server then failed to start. The save is kept (it is a good game).</summary>
    public static string StartFailedAfterSave(string saveFileName, string error)
        => $"The game was saved as {HostDisplayText.Safe(saveFileName)}, but the server did not start: {error} "
            + "The save is kept: use Host a Save from the main menu to try again.";
}

/// <summary>
/// The errors on the New Game screen, in two places so one cannot wipe the other. The scenario/mod catalog check
/// clears and sets its own error every time the screen's catalog reloads; a failure to host must survive that (and the
/// screen being rebuilt after the game was created), so it lives apart until the player tries again.
/// </summary>
public sealed class NewGameErrorState
{
    public string Catalog { get; set; } = "";
    public string Host { get; set; } = "";

    /// <summary>What the screen shows: the catalog problem, then the hosting one.</summary>
    public string Text => Catalog.Length > 0 && Host.Length > 0 ? Catalog + "\n" + Host : Catalog.Length > 0 ? Catalog : Host;
}

public enum HostNewGameOutcome { Started, ExistingServer, Blocked, CreateFailed, StartFailed }

public sealed record HostNewGameResult(HostNewGameOutcome Outcome, string? Error, HostedServerRecord? Existing = null, string? SavePath = null);

/// <summary>
/// Create the game and host it, in the order that leaves nothing behind when hosting cannot work: check for an
/// existing server, the port and Server.Host first; only then write the save; then start the server. Pure but for its
/// collaborators, so tests drive it without the UI.
/// </summary>
public static class HostNewGameFlow
{
    public static HostNewGameResult Run(IGameLifecycle lifecycle, HostingSession session, NewGameRequest request,
        HostSettings settings, string savePath, string modsPath)
    {
        var pre = session.Preflight(settings, newGame: true);
        if (!pre.Ok)
            return new HostNewGameResult(pre.Block == HostBlock.ExistingServer ? HostNewGameOutcome.ExistingServer : HostNewGameOutcome.Blocked,
                pre.Message, pre.Existing);

        HostedGameResult created;
        try { created = lifecycle.CreateGameForHosting(request, savePath); }
        catch (Exception e) { return new HostNewGameResult(HostNewGameOutcome.CreateFailed, "Could not create the game: " + e.Message); }
        if (!created.Success)
            return new HostNewGameResult(HostNewGameOutcome.CreateFailed, "Could not create the game: " + (created.Error ?? "unknown error."));

        string? error = session.Start(savePath, modsPath, settings, created.Factions);
        if (error != null)
            return new HostNewGameResult(HostNewGameOutcome.StartFailed,
                HostStartMessages.StartFailedAfterSave(Path.GetFileName(savePath), error), null, savePath);
        return new HostNewGameResult(HostNewGameOutcome.Started, null, null, savePath);
    }
}
