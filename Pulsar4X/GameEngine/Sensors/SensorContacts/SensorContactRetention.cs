using System;
using System.Collections.Generic;
using Pulsar4X.Engine;
using Pulsar4X.Factions;

namespace Pulsar4X.Sensors
{
    /// <summary>
    /// Keeps a faction's contact list (<see cref="FactionInfoDB.SensorContacts"/>) from holding every entity it has ever
    /// seen (backlog item 10, docs/plans/data-retention.md, audit #6). A contact on an entity that no longer exists is
    /// forgotten <see cref="DataRetentionSettings.ForgetDestroyedContactDays"/> after its last detection. A contact on a
    /// live entity is kept, seen or not.
    /// </summary>
    public static class SensorContactRetention
    {
        /// <summary>
        /// Forgets the faction's contacts on gone entities last detected at least the setting's days before
        /// <paramref name="now"/>. Runs at most once per game day per faction. Returns how many were forgotten.
        /// </summary>
        internal static int ForgetDestroyed(FactionInfoDB info, DateTime now, DataRetentionSettings? settings)
        {
            int days = settings?.ForgetDestroyedContactDays ?? DataRetentionSettings.DefaultForgetDestroyedContactDays;
            if (days <= 0 || info.SensorContacts == null)
                return 0;
            if (info.LastContactForgetDay == now.Date)
                return 0;
            info.LastContactForgetDay = now.Date;

            List<int>? gone = null;
            foreach (var (id, contact) in info.SensorContacts)
            {
                if (contact == null)
                {
                    (gone ??= new()).Add(id);
                    continue;
                }
                bool exists = contact.ActualEntity != null && contact.ActualEntity.IsValid;
                DateTime lastSeen = contact.SensorInfo?.LastDetection ?? DateTime.MinValue;
                if (!exists && (now - lastSeen).TotalDays >= days)
                    (gone ??= new()).Add(id);
            }
            if (gone == null)
                return 0;
            foreach (var id in gone)
            {
                info.SensorContacts[id]?.Unsubscribe();
                info.SensorContacts.Remove(id);
            }
            return gone.Count;
        }

        /// <summary>After a load: each faction forgets what a long-running game would already have forgotten.</summary>
        public static void AfterLoad(Game game)
        {
            var now = game.TimePulse.GameGlobalDateTime;
            foreach (var faction in game.Factions.Values)
            {
                if (faction.TryGetDataBlob<FactionInfoDB>(out var info))
                    ForgetDestroyed(info, now, game.Settings.Retention);
            }
        }
    }
}
