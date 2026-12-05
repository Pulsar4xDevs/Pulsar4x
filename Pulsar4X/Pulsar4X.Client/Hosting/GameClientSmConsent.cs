using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Hosting;

/// <summary>
/// <see cref="ISmConsentClient"/> over a player's <see cref="IGameClient"/>: the server's SmConsentVote and SmLog events
/// become prompts and log lines (they arrive during <see cref="IGameClient.Update"/>, on the UI thread), and an answer is a
/// <see cref="SmConsentVoteCommand"/>.
/// </summary>
public sealed class GameClientSmConsent : ISmConsentClient
{
    private readonly IGameClient _client;

    public GameClientSmConsent(IGameClient client)
    {
        _client = client;
        _client.EventReceived += OnEvent;
    }

    public bool IsSupported => true;
    public event Action<SmConsentPrompt>? PromptReceived;
    public event Action<SmLogEntry>? LogEntryReceived;

    private void OnEvent(GameEventEnvelope e)
    {
        if (e.Type == GameEventType.SmConsentVote)
        {
            if (HostAdminMapping.ToPrompt(e.SmVote) is { } prompt) PromptReceived?.Invoke(prompt);
        }
        else if (e.Type == GameEventType.SmLog && e.SmLog != null)
        {
            foreach (var entry in e.SmLog) LogEntryReceived?.Invoke(HostAdminMapping.ToLogEntry(entry));
        }
    }

    public async Task<bool> RespondAsync(string requestId, bool approve, CancellationToken ct = default)
    {
        if (!Guid.TryParse(requestId, out var id)) return false;
        var result = await _client.SubmitCommandAsync(new SmConsentVoteCommand(0, id, approve), ct).ConfigureAwait(false);
        return result.Accepted;
    }

    public void Dispose() => _client.EventReceived -= OnEvent;
}
