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
        /// The system to offer, or null: nothing waiting, or a first-steps tutorial step or a lesson is running (the prompt
        /// waits for it, and the system keeps its generated name meanwhile). <paramref name="answered"/> are systems the
        /// player already answered whose answer the server has not yet taken off the queue.
        /// </summary>
        public static SystemSummary? Next(FactionSnapshot? faction, CommsSnapshot comms, ICollection<string> answered)
        {
            if (faction == null || comms.TutorialStepId != null || comms.LessonId != null)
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
