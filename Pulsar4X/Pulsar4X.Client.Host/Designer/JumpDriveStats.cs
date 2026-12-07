using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.JumpPoints;

namespace Pulsar4X.Client
{
    /// <summary>One row of the designer's jump-drive figures. <see cref="Short"/> colours the value as a problem.</summary>
    public readonly record struct JumpDriveStatRow(string Label, string Value, string Tooltip, bool Short);

    /// <summary>
    /// The jump drive's figures for the ship designer (the fitted drives) and the component designer (one drive).
    /// A drive stores the heaviest dry mass it can jump and the energy per tonne of dry mass a jump draws, not a flat
    /// cost per jump, so the per-jump figure is worked out for a given hull. No ImGui, so it can be tested without a GUI.
    /// </summary>
    public static class JumpDriveStats
    {
        /// <summary>
        /// The ship designer's Jump section: max hull mass, energy per tonne, and the energy one jump of this design
        /// takes. The drives combine as on a built ship (<see cref="JumpDriveAtb.OnComponentInstallation"/>): rated
        /// masses add up and the hungriest drive sets the energy per tonne. Empty when no jump drive is fitted.
        /// </summary>
        public static IReadOnlyList<JumpDriveStatRow> ForShipDesign(IEnumerable<(ComponentDesign design, int count)> parts,
            double dryMass_kg)
        {
            var fitted = parts.Where(p => p.count > 0 && p.design != null).ToList();
            double maxMass = 0;
            double perTonne = 0;
            string energyType = "";
            foreach (var (design, count) in fitted)
            {
                if (!design.TryGetAttribute<JumpDriveAtb>(out var drive))
                    continue;
                maxMass += drive.MaxJumpMass_kg * count;
                perTonne = Math.Max(perTonne, drive.EnergyPerTonne_kJ);
                energyType = drive.EnergyType;
            }
            if (maxMass <= 0)
                return Array.Empty<JumpDriveStatRow>();

            double store = 0;
            foreach (var (design, count) in fitted)
            {
                if (design.TryGetAttribute<EnergyStoreAtb>(out var battery) && battery.EnergyTypeID == energyType)
                    store += battery.MaxStore * count;
            }

            double perJump = perTonne * dryMass_kg / 1000.0;
            bool tooHeavy = dryMass_kg > maxMass;
            bool storeShort = perJump > 0 && store + 1e-6 < perJump;
            return new[]
            {
                new JumpDriveStatRow("Max hull mass", Stringify.Mass(maxMass),
                    "Heaviest dry mass the jump drives can take; drives add up.\nThis design: " + Stringify.Mass(dryMass_kg)
                    + (tooHeavy ? ".\nToo heavy: ships of this design cannot jump." : "."),
                    tooHeavy),
                new JumpDriveStatRow("Jump energy per tonne", Stringify.Energy(perTonne) + "/t",
                    "Energy a jump draws per tonne of the ship's dry mass (cargo does not count).\nWith more than one drive the hungriest sets it.",
                    false),
                new JumpDriveStatRow("Energy per jump", Stringify.Energy(perJump),
                    "At this design's dry mass, " + Stringify.Mass(dryMass_kg) + ", drawn from the " + energyType + " store.\nStore: "
                    + Stringify.Energy(store)
                    + (storeShort ? ".\nThe store can never hold a jump: ships of this design cannot jump." : ". A short store waits to charge."),
                    storeShort),
            };
        }

        /// <summary>
        /// The component designer's extra row for one drive: what a jump of the heaviest hull it can take costs. The
        /// template's own rows already show the max jump mass and the energy per tonne. Empty for any other part.
        /// </summary>
        public static IReadOnlyList<JumpDriveStatRow> ForComponent(JumpDriveAtb? drive)
        {
            if (drive == null)
                return Array.Empty<JumpDriveStatRow>();
            double atMax = drive.EnergyPerTonne_kJ * drive.MaxJumpMass_kg / 1000.0;
            return new[]
            {
                new JumpDriveStatRow("Energy per jump at max hull", Stringify.Energy(atMax),
                    "Energy per tonne " + Stringify.Energy(drive.EnergyPerTonne_kJ) + "/t × max hull " + Stringify.Mass(drive.MaxJumpMass_kg)
                    + ".\nA lighter ship pays less: the cost is per tonne of its dry mass.",
                    false),
            };
        }

        /// <summary>
        /// The component designer's current jump-drive attribute, or null when the template makes none. A freshly
        /// opened template has not built its attributes yet, so that is done here (as <see cref="SolarAt1AU.LivePanel"/>).
        /// </summary>
        public static JumpDriveAtb? LiveDrive(ComponentDesigner designer)
        {
            if (designer.TryGetAttribute<JumpDriveAtb>(out var drive))
                return drive;
            if (!designer.ComponentDesignProperties.Values.Any(p => p.AttributeType == typeof(JumpDriveAtb) && p.IsEnabled))
                return null;
            designer.SetAttributes();
            return designer.TryGetAttribute(out drive) ? drive : null;
        }
    }
}
