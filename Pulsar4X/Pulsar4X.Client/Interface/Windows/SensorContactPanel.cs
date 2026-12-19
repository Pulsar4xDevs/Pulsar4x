using System;
using System.Collections.Generic;
using System.Globalization;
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

        /// <summary>The panel's text lines.</summary>
        public static List<string> Lines(ContactView contact)
        {
            var lines = new List<string>
            {
                "Contact: " + contact.Label,
                "Identification: " + LevelName(contact.Level)
                    + string.Format(Inv, " (quality {0:0} %, SNR {1:0.#}, {2:0.#} resolution elements)", contact.Quality * 100, contact.SignalToNoise, contact.ResolutionElements),
                contact.RangeKnown
                    ? string.Format(Inv, "Range known (±{0:0.###} %)", contact.RangeRelativeError * 100)
                    : string.Format(Inv, "Bearing only: range uncertain (±{0:0} %)", contact.RangeRelativeError * 100),
            };
            if (contact.MassEstimateKg is { } mass)
                lines.Add(string.Format(Inv, "Mass ~{0:N0} t ± {1:N0} t", mass / 1000, contact.MassErrorKg / 1000));
            if (contact.SpeedEstimate_ms is { } speed)
                lines.Add(string.Format(Inv, "Speed ~{0:N0} m/s ± {1:N0} m/s", speed, contact.SpeedError_ms));
            if (contact.PaintingUs)
                lines.Add("Painting us: its active torch is on one of our ships or colonies.");
            return lines;
        }

        public static void Display(ContactView contact)
        {
            var lines = Lines(contact);
            for (int i = 0; i < lines.Count; i++)
            {
                bool warn = contact.PaintingUs && i == lines.Count - 1;
                if (warn)
                    ImGui.TextColored(Styles.BadColor, lines[i]);
                else
                    ImGui.TextUnformatted(lines[i]);
            }
            if (contact.Spectrum.Count > 0 && ImGui.CollapsingHeader("Spectrum##contactSpectrum"))
                SensorTriangleView.Draw("##contactTriangles", contact.BestSensor, contact.Spectrum);
        }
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
                    ImGui.SetTooltip(Help[i]);
                if (i < Labels.Length - 1)
                    ImGui.SameLine();
            }
            if (view.Mixed)
                ImGui.TextColored(Styles.DescriptiveColor, "Ships in this fleet differ.");
            if (view.LastPaintedAt is { } at)
                ImGui.TextColored(Styles.BadColor, "Last painted " + at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " by " + view.LastPaintedBy + ".");

            if (view.ActiveSensors.Count == 0)
                return;
            DisplayHelpers.Header("Active sensors", "A sweep lights the whole sky each scan and everyone hears it. A lock holds the beam on one contact: more echo gain from the longer dwell, and others hear only the 2 % sidelobes.");
            foreach (var row in view.ActiveSensors)
            {
                ImGui.PushID(row.ComponentInstanceId);
                ImGui.TextUnformatted(row.Name + (row.TorchOn ? " (torch on)" : " (torch off)"));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(string.Format(CultureInfo.InvariantCulture, "Torch {0:N0} W. A full sweep takes {1:N0} beam positions, {2:0.###} s on each.", row.TorchPower_W, row.SweepPointings, row.SweepDwell_s));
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
