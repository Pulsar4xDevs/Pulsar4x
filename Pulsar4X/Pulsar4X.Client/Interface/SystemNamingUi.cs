using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Which newly entered system the naming prompt offers now. The server keeps the queue
    /// (<see cref="FactionSnapshot.SystemsToName"/>, oldest first); the client shows one prompt at a time, from the front.
    /// </summary>
    public static class SystemNamingUi
    {
        /// <summary>
        /// The system to offer, or null when nothing is waiting. The prompt is small and not modal, so it does not wait
        /// for a tutorial step or a lesson, which can stay open for a long time. <paramref name="answered"/> are systems the
        /// player already answered whose answer the server has not yet taken off the queue.
        /// </summary>
        public static SystemSummary? Next(FactionSnapshot? faction, ICollection<string> answered)
        {
            if (faction == null)
                return null;
            return faction.SystemsToName.FirstOrDefault(s => !answered.Contains(s.SystemId));
        }

        /// <summary>The name to send: the trimmed text, or null (keep the current name) when it is blank or unchanged.</summary>
        public static string? NameToSend(string typed, string current)
        {
            string name = typed.Trim();
            return name.Length == 0 || name == current ? null : name;
        }
    }
}
