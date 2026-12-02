using System;
using System.Threading.Tasks;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Holds the last "the server refused your command" message for one place in the UI, so a button
    /// that fires a command and forgets the reply can still tell the player why nothing happened
    /// (for example "A seabed mine needs a body with an ocean."). Pure and thread-safe: the command
    /// task may finish on any thread, and the UI thread only reads <see cref="Current"/>.
    /// A message belongs to an owner key (a colony or ship id) so it never leaks onto another entity's screen,
    /// and it fades after <see cref="LifetimeMs"/>.
    /// </summary>
    public sealed class CommandRefusalNotice
    {
        public const long LifetimeMs = 12_000;

        private readonly object _lock = new();
        private readonly Func<long> _clock;
        private string? _message;
        private int _owner;
        private long _setAt;
        private int _generation;

        public CommandRefusalNotice(Func<long>? clock = null)
        {
            _clock = clock ?? (() => Environment.TickCount64);
        }

        /// <summary>The message a refused result carries; null when it was accepted or there is no result.</summary>
        public static string? MessageFor(CommandResult? result)
        {
            if (result == null || result.Accepted)
                return null;
            return string.IsNullOrWhiteSpace(result.RejectionReason)
                ? "The command was refused."
                : result.RejectionReason;
        }

        /// <summary>Start watching a submitted command. A newer submit replaces an older one, and an accepted result clears the notice.</summary>
        public void Watch(int owner, Task<CommandResult>? task)
        {
            if (task == null)
                return;
            int generation;
            lock (_lock)
            {
                generation = ++_generation;
                _message = null;
            }
            if (task.IsCompleted)
            {
                Apply(owner, generation, task);
                return;
            }
            task.ContinueWith(t => Apply(owner, generation, t), TaskScheduler.Default);
        }

        private void Apply(int owner, int generation, Task<CommandResult> task)
        {
            string? message = task.IsCompletedSuccessfully ? MessageFor(task.Result) : null;
            lock (_lock)
            {
                if (generation != _generation)
                    return;
                _message = message;
                _owner = owner;
                _setAt = _clock();
            }
        }

        /// <summary>The message to show for <paramref name="owner"/> now, or null.</summary>
        public string? Current(int owner)
        {
            lock (_lock)
            {
                if (_message == null || _owner != owner)
                    return null;
                if (_clock() - _setAt > LifetimeMs)
                {
                    _message = null;
                    return null;
                }
                return _message;
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _generation++;
                _message = null;
            }
        }
    }
}
