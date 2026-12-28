using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// What the faction's sensors make of a contact it does not own (docs/plans/sensor-rework.md, the identification
    /// ladder and the player triangle view): its level and label, bearing-only or ranged, estimates with error bars, a
    /// warning when it is painting us, and its spectrum against our best sensor's V. Text is built by
    /// <see cref="Lines"/> (no ImGui, tested); <see cref="Display"/> draws it.
    /// </summary>
    public static class SensorContactPanel
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string LevelName(ContactIdLevelView level) => level switch
        {
            ContactIdLevelView.Blip => "Blip (bearing and brightness)",
            ContactIdLevelView.Size => "Size",
            ContactIdLevelView.Class => "Class",
            _ => "Identified",
        };

        /// <summary>How long ago, to two units at most: "just now", "35m", "4h", "2d 3h".</summary>
        public static string Age(TimeSpan age)
        {
            if (age < TimeSpan.FromMinutes(1))
                return "just now";
            string text = age.TotalHours < 1 ? string.Format(Inv, "{0}m", age.Minutes)
                : age.TotalDays < 1 ? string.Format(Inv, "{0}h", age.Hours)
                : age.Hours == 0 ? string.Format(Inv, "{0}d", age.Days)
                : string.Format(Inv, "{0}d {1}h", age.Days, age.Hours);
            return text + " ago";
        }

        /// <summary>What a ghost's map label adds to its name: "Ghost · 4h ago".</summary>
        public static string GhostTag(ContactView ghost, DateTime now) => "Ghost · " + Age(now - ghost.LastDetection);

        /// <summary>The panel's text lines.</summary>
        public static List<string> Lines(ContactView contact, DateTime? now = null)
        {
            string seen = contact.LastDetection.ToString("yyyy-MM-dd HH:mm", Inv) + (now is { } at ? " (" + Age(at - contact.LastDetection) + ")" : "");
            var lines = new List<string>
            {
                "Contact: " + contact.Label,
                contact.IsGhost ? "Ghost: our sensors have lost it. Last seen " + seen + "." : "Live: last detected " + seen + ".",
            };
            if (contact.IsGhost)
                lines.Add("Its place on the map is predicted from its last seen course.");
            if (contact.SharedBy != null)
                lines.Add("Seen by the sensors of " + contact.SharedBy + ".");
            lines.AddRange(new[]
            {
                "Identification: " + LevelName(contact.Level)
                    + string.Format(Inv, " (quality {0:0} %, SNR {1:0.#}, {2:0.#} resolution elements)", contact.Quality * 100, contact.SignalToNoise, contact.ResolutionElements),
                contact.RangeKnown
                    ? string.Format(Inv, "Range known (±{0:0.###} %)", contact.RangeRelativeError * 100)
                    : string.Format(Inv, "Bearing only: range uncertain (±{0:0} %)", contact.RangeRelativeError * 100),
            });
            if (contact.MassEstimateKg is { } mass)
                lines.Add(string.Format(Inv, "Mass ~{0:N0} t ± {1:N0} t", mass / 1000, contact.MassErrorKg / 1000));
            if (contact.SpeedEstimate_ms is { } speed)
                lines.Add(string.Format(Inv, "Speed ~{0:N0} m/s ± {1:N0} m/s", speed, contact.SpeedError_ms));
            if (contact.PaintingUs)
                lines.Add("Painting us: its active torch is on one of our ships or colonies.");
            return lines;
        }

        public static void Display(ContactView contact, DateTime? now = null)
        {
            var lines = Lines(contact, now);
            for (int i = 0; i < lines.Count; i++)
            {
                bool warn = contact.PaintingUs && i == lines.Count - 1;
                if (warn)
                    PlainText.Colored(Styles.BadColor, lines[i]);
                else
                    ImGui.TextUnformatted(lines[i]);
            }
            if (contact.Spectrum.Count > 0 && ImGui.CollapsingHeader("Spectrum##contactSpectrum"))
                SensorTriangleView.Draw("##contactTriangles", contact.BestSensor, contact.Spectrum);
        }
    }

    /// <summary>
    /// The entity card's tracking controls for a ship contact of our own sensors, live or ghost: a Track box, and the range
    /// alert of a tracked one.
    /// </summary>
    public sealed class ContactTrackControls
    {
        int _contactId = -1;
        int _targetId = -1;
        double _rangeKm = 1_000_000;

        public void Display(IClientSystem system, EntitySnapshot entity, ContactView contact, int factionId, Action<GameCommand> submit)
        {
            if (_contactId != entity.Id)
            {
                _contactId = entity.Id;
                _targetId = contact.RangeAlert?.TargetId ?? -1;
                _rangeKm = (contact.RangeAlert?.Range_m ?? 1e9) / 1000;
            }

            bool tracked = contact.Tracked;
            if (ImGui.Checkbox("Track this contact##contactTrack", ref tracked))
                submit(new SetContactTrackCommand(factionId, entity.Id, tracked));
            if (ImGui.IsItemHovered())
                PlainText.Tooltip("Alerts when it changes course, enters or leaves warp, turns up away from its predicted track, or its track is lost.\n"
                    + "The game log's pause options say whether an alert stops the clock.");
            if (!contact.Tracked)
                return;

            ImGui.SetNextItemWidth(200);
            if (ImGui.BeginCombo("##contactRangeTarget", system.GetEntity(_targetId)?.GetView<NameView>()?.Name ?? "Alert near..."))
            {
                foreach (var target in Targets(system, entity.Id))
                    if (ImGui.Selectable(target.GetView<NameView>()?.Name + "##" + target.Id, target.Id == _targetId))
                        _targetId = target.Id;
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            ImGui.SetNextItemWidth(120);
            ImGui.InputDouble("km##contactRange", ref _rangeKm, 0, 0, "%.0f");
            ImGui.BeginDisabled(system.GetEntity(_targetId) == null || !(_rangeKm > 0));
            if (ImGui.Button("Set range alert##contactRangeSet"))
                submit(new SetContactRangeAlertCommand(factionId, entity.Id, _targetId, _rangeKm * 1000));
            ImGui.EndDisabled();
            if (contact.RangeAlert is not { } alert)
                return;
            ImGui.SameLine();
            if (ImGui.Button("Clear##contactRangeClear"))
                submit(new SetContactRangeAlertCommand(factionId, entity.Id, alert.TargetId, 0));
            ImGui.TextUnformatted("Alert within " + Stringify.Distance(alert.Range_m) + " of " + alert.TargetName + (alert.Inside ? " (inside now)" : ""));
        }

        /// <summary>What a range alert can be measured from: our colonies and ships first, then the system's bodies, by name.</summary>
        internal static List<EntitySnapshot> Targets(IClientSystem system, int contactId)
            => system.Entities
                .Where(e => e.Id != contactId && e.Kind != BodyKind.Unknown
                    && (e.Relation == OwnerRelation.Owned || e.Kind is not (BodyKind.Ship or BodyKind.Colony)))
                .OrderBy(e => e.Relation == OwnerRelation.Owned ? 0 : 1)
                .ThenBy(e => e.GetView<NameView>()?.Name, StringComparer.CurrentCulture)
                .ToList();
    }

    /// <summary>
    /// The ship and fleet window's Sensors tab: emission control (Active, Passive only, Silent), each active sensor's
    /// pointing (sweep or lock on a contact), and the last time the ship was painted.
    /// </summary>
    public static class SensorEmconDisplay
    {
        static readonly string[] Labels = { "Active", "Passive only", "Silent" };
        static readonly string[] Help =
        {
            "Active sensors' torches and fire controls' torches may be on. Everyone with a receiver in band hears them, far beyond their echo range.",
            "Active sensors' torches are off; fire controls may still light a target to shoot it.",
            "No torch at all, fire controls included: weapons that need an active lock hold fire. Only passive sensors.",
        };

        public static void Display(EmconView view, int entityId, Action<GameCommand> submit, IReadOnlyList<(int id, string name)> contacts)
        {
            DisplayHelpers.Header("Emission control", "What this ship, colony or fleet may emit. A fleet's setting is applied to each of its ships.");
            for (int i = 0; i < Labels.Length; i++)
            {
                bool on = (int)view.Level == i && !view.Mixed;
                if (ImGui.RadioButton(Labels[i] + "##emcon", on))
                    submit(new SetEmconCommand(entityId, (EmconSetting)i));
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(Help[i]);
                if (i < Labels.Length - 1)
                    ImGui.SameLine();
            }
            if (view.Mixed)
                ImGui.TextColored(Styles.DescriptiveColor, "Ships in this fleet differ.");
            if (view.LastPaintedAt is { } at)
                PlainText.Colored(Styles.BadColor, "Last painted " + at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " by " + view.LastPaintedBy + ".");

            if (view.ActiveSensors.Count == 0)
                return;
            DisplayHelpers.Header("Active sensors", "Sweep: lights the whole sky each scan; everyone hears it. Lock: more echo on one contact; others hear only its 2 % sidelobes.");
            foreach (var row in view.ActiveSensors)
            {
                ImGui.PushID(row.ComponentInstanceId);
                ImGui.TextUnformatted(row.Name + (row.TorchOn ? " (torch on)" : " (torch off)"));
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(string.Format(CultureInfo.InvariantCulture, "Torch {0:N0} W. A full sweep takes {1:N0} beam positions, {2:0.###} s on each.", row.TorchPower_W, row.SweepPointings, row.SweepDwell_s));
                ImGui.SameLine();
                string current = row.Pointing == SensorPointingSetting.Lock ? "Lock: " + row.LockTargetName : row.Pointing.ToString();
                ImGui.SetNextItemWidth(200);
                if (ImGui.BeginCombo("##pointing", current))
                {
                    if (ImGui.Selectable("Sweep", row.Pointing == SensorPointingSetting.Sweep))
                        submit(new SetSensorPointingCommand(entityId, row.ComponentInstanceId, SensorPointingSetting.Sweep));
                    foreach (var (id, name) in contacts)
                        if (ImGui.Selectable("Lock: " + name + "##" + id, row.Pointing == SensorPointingSetting.Lock && row.LockTargetId == id))
                            submit(new SetSensorPointingCommand(entityId, row.ComponentInstanceId, SensorPointingSetting.Lock, id));
                    ImGui.EndCombo();
                }
                ImGui.PopID();
            }
        }
    }
}
