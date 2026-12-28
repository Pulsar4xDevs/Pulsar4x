using System;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Sensors
{
    /// <summary>
    /// Keeps each faction's contacts in a system up to date between scans, once a system (it hangs on the star): contacts no
    /// scanner is left to refresh become ghosts, old ghosts expire, and range triggers are checked.
    /// </summary>
    public class ContactWatchProcessor : IHotloopProcessor
    {
        public TimeSpan RunFrequency => TimeSpan.FromMinutes(5);

        public TimeSpan FirstRunOffset => TimeSpan.FromMinutes(2);

        public Type GetParameterType => typeof(StarInfoDB);

        public void Init(Game game)
        {
        }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            Run(manager, manager.ManagerSubpulses.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds));
            return 1;
        }

        internal static void Run(EntityManager manager, DateTime now)
        {
            foreach (var contacts in manager.AllSensorContacts())
            {
                contacts.LoseUnrefreshed(manager, now);
                contacts.ExpireGhosts(manager, now);
                ContactTracking.CheckRanges(manager, contacts.FactionId, now);
            }
        }
    }
}
