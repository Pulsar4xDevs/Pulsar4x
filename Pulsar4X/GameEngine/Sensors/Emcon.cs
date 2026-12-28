using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Orbital;
using Pulsar4X.Extensions;

namespace Pulsar4X.Sensors
{
    /// <summary>Emission control (docs/plans/sensor-rework.md, "Proposed phase plan", step 5).</summary>
    public enum EmconLevel
    {
        /// <summary>Everything may emit: active sensors' torches and fire-control torches. The default.</summary>
        Active = 0,
        /// <summary>Active sensors' torches are off; fire controls may still light a target to shoot it.</summary>
        PassiveOnly = 1,
        /// <summary>No torch at all, fire controls included: weapons that need an active lock hold fire.</summary>
        Silent = 2,
    }

    /// <summary>A ship's or colony's emission control and its "being painted" memory. Missing: <see cref="EmconLevel.Active"/>.</summary>
    public class EmconDB : BaseDataBlob
    {
        [JsonProperty] public EmconLevel Level = EmconLevel.Active;

        /// <summary>
        /// Go <see cref="EmconLevel.PassiveOnly"/> by itself when painted by a hostile torch. Null: the faction decides (the
        /// AI factions do, the player's ships do not).
        /// </summary>
        [JsonProperty] public bool? GoDarkWhenPainted;

        /// <summary>When this entity was last painted, and by whom (entity id).</summary>
        [JsonProperty] public DateTime LastPaintedAt;
        [JsonProperty] public int LastPaintedBy = -1;

        /// <summary>When each painter was last reported, for <see cref="Emcon.AlertGap"/>.</summary>
        [JsonProperty] public Dictionary<int, DateTime> AlertedAt = new();

        public EmconDB() { }

        public EmconDB(EmconDB db)
        {
            Level = db.Level;
            GoDarkWhenPainted = db.GoDarkWhenPainted;
            LastPaintedAt = db.LastPaintedAt;
            LastPaintedBy = db.LastPaintedBy;
            AlertedAt = new Dictionary<int, DateTime>(db.AlertedAt);
        }

        public override object Clone() => new EmconDB(this);
    }

    /// <summary>
    /// Emission control and the "being painted" alert. An active sensor's torch is on only under
    /// <see cref="EmconLevel.Active"/> (<see cref="SensorScan"/>); a fire control's only below <see cref="EmconLevel.Silent"/>
    /// (<see cref="Pulsar4X.Weapons.FireControlTracking"/>). Setting a fleet sets every ship in it.
    /// </summary>
    public static class Emcon
    {
        /// <summary>A painter is reported to the same ship at most this often.</summary>
        public static readonly TimeSpan AlertGap = TimeSpan.FromHours(1);

        public static EmconLevel LevelOf(Entity entity)
            => entity.TryGetDataBlob<EmconDB>(out var db) ? db.Level : EmconLevel.Active;

        /// <summary>An active sensor's torch may be on.</summary>
        public static bool AllowsSensorTorch(Entity entity) => LevelOf(entity) == EmconLevel.Active;

        /// <summary>A fire control's torch may be on.</summary>
        public static bool AllowsFireControlTorch(Entity entity) => LevelOf(entity) != EmconLevel.Silent;

        /// <summary>
        /// Sets the level on <paramref name="entity"/>, and on every ship of it when it is a fleet. A torch that is now
        /// not allowed goes off at once rather than at the next scan. Returns how many ships or colonies were set.
        /// </summary>
        public static int Set(Entity entity, EmconLevel level)
        {
            if (entity.TryGetDataBlob<FleetDB>(out var fleet))
            {
                int count = 0;
                foreach (var child in fleet.Children)
                    count += Set(child, level);
                if (entity.HasDataBlob<SensorProfileDB>() || entity.HasDataBlob<SensorAbilityDB>())
                    count += SetOne(entity, level);
                return count;
            }
            return SetOne(entity, level);
        }

        static int SetOne(Entity entity, EmconLevel level)
        {
            if (!entity.TryGetDataBlob<EmconDB>(out var db))
            {
                db = new EmconDB();
                entity.SetDataBlob(db);
            }
            db.Level = level;
            DarkenNow(entity);
            return 1;
        }

        /// <summary>Takes off the torches the entity's level no longer allows.</summary>
        static void DarkenNow(Entity entity)
        {
            if (!entity.TryGetDataBlob<SensorProfileDB>(out var profile) || profile.TorchEmissions.Count == 0)
                return;
            var level = LevelOf(entity);
            if (level == EmconLevel.Active)
                return;
            var sensorTorches = new HashSet<string>();
            if (entity.TryGetDataBlob<SensorAbilityDB>(out var ability))
                foreach (var state in ability.InstanceStates)
                    sensorTorches.Add(state.ComponentInstance.UniqueID);
            var keys = new List<string>(profile.TorchEmissions.Keys);
            foreach (var key in keys)
            {
                if (level == EmconLevel.Silent || sensorTorches.Contains(key))
                    profile.TorchEmissions.Remove(key);
            }
        }

        /// <summary>
        /// True when <paramref name="listener"/>'s receiver, at <paramref name="listenerPosition"/>, hears one of
        /// <paramref name="painter"/>'s torches at main-beam strength (a sweep, or a beam pointed its way).
        /// </summary>
        public static bool IsPaintedBy(SensorReceiverAtb receiver, Vector3 listenerPosition, Entity painter, Vector3 painterPosition)
        {
            if (!painter.TryGetDataBlob<SensorProfileDB>(out var profile) || profile.TorchEmissions.Count == 0)
                return false;
            double factor = SensorTools.AttenuationFactor((painterPosition - listenerPosition).Length());
            foreach (var torch in profile.TorchEmissions.Values)
            {
                if (SensorTools.BeamShare(torch, painterPosition, listenerPosition) < 1)
                    continue;
                var heard = new Dictionary<EMWaveForm, double> { { torch.WaveForm, torch.Magnitude * factor } };
                if (SensorTools.DetectonQuality(receiver, heard).SignalStrength_W > 0)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// <paramref name="painted"/> was painted by <paramref name="painter"/>: remember it, tell its faction (at most once
        /// an <see cref="AlertGap"/> per painter), and go passive if it is set to (or its faction is an AI).
        /// </summary>
        internal static void NotePainted(Entity painted, Entity painter, DateTime at)
        {
            if (!painted.TryGetDataBlob<EmconDB>(out var db))
            {
                db = new EmconDB();
                painted.SetDataBlob(db);
            }
            db.LastPaintedAt = at;
            db.LastPaintedBy = painter.Id;
            var manager = painted.Manager;
            var game = manager?.Game;
            if (game == null)
                return;
            if (!db.AlertedAt.TryGetValue(painter.Id, out var last) || at - last >= AlertGap)
            {
                db.AlertedAt[painter.Id] = at;
                string who = manager!.GetSensorContacts(painted.FactionOwnerID).TryGetSensorContact(painter.Id, out var contact) && contact != null
                    ? contact.Name
                    : "an unknown emitter";
                string text = $"Being painted: {painted.GetName(painted.FactionOwnerID)} is lit by an active torch from {who}.";
                game.Events.Publish(Event.Create(EventType.BeingPainted, at, text, painted.FactionOwnerID, manager.ManagerID, painted.Id));
                Pulsar4X.GeoSurveys.FleetSurveySystemPlan.WakeFleets(manager, painted.FactionOwnerID);
                if (db.AlertedAt.Count > 64)
                {
                    var stale = new List<int>();
                    foreach (var (id, when) in db.AlertedAt)
                        if (at - when >= AlertGap)
                            stale.Add(id);
                    foreach (var id in stale)
                        db.AlertedAt.Remove(id);
                }
            }
            bool goDark = db.GoDarkWhenPainted ?? Pulsar4X.Factions.NpcGeoPlan.IsNpc(game, painted.FactionOwnerID, out _);
            if (goDark && db.Level == EmconLevel.Active)
            {
                db.Level = EmconLevel.PassiveOnly;
                DarkenNow(painted);
            }
        }
    }
}
