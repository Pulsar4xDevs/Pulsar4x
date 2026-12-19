using System;
using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>One row of the jump-drive figures. <see cref="Short"/> colours the value as a problem.</summary>
    public readonly record struct JumpDriveStatRow(string Label, string Value, string Tooltip, bool Short);

    /// <summary>
    /// A built ship's jump drive from its snapshot, for the fleet window. The designer's figures are
    /// <c>JumpDriveStats</c> (Client.Host). No ImGui, so it can be tested without a GUI.
    /// </summary>
    public static class JumpDriveSnapshotStats
    {
        /// <summary>
        /// Max hull mass ("no limit" for an older save's drive), energy per tonne, and the energy this ship's jump
        /// takes. Max hull is flagged when the hull is too heavy, and the jump energy when the store can never hold it.
        /// Empty when the ship has no drive.
        /// </summary>
        public static IReadOnlyList<JumpDriveStatRow> ForShip(ShipSnapshot ship)
        {
            var drive = ship.JumpDrive;
            if (drive == null)
                return Array.Empty<JumpDriveStatRow>();
            bool noLimit = drive.MaxJumpMassKg == double.MaxValue;
            bool tooHeavy = ship.JumpRefusal == JumpRefusalReason.HullTooHeavy;
            bool storeShort = ship.JumpRefusal == JumpRefusalReason.BatteriesTooSmall;
            return new[]
            {
                new JumpDriveStatRow("Max hull mass", noLimit ? "no limit" : Stringify.Mass(drive.MaxJumpMassKg),
                    "Heaviest dry mass the jump drives can take."
                    + (tooHeavy ? "\nToo heavy: this ship cannot jump." : ""),
                    tooHeavy),
                new JumpDriveStatRow("Jump energy per tonne", Stringify.Energy(drive.EnergyPerTonneKJ) + "/t",
                    "Energy a jump draws per tonne of the ship's dry mass (cargo does not count).",
                    false),
                new JumpDriveStatRow("Energy per jump", Stringify.Energy(drive.EnergyForJumpKJ),
                    "At this ship's dry mass, drawn from the " + drive.EnergyTypeId + " store."
                    + (storeShort ? "\nThe store can never hold a jump: this ship cannot jump." : " A short store waits to charge."),
                    storeShort),
            };
        }
    }
}
