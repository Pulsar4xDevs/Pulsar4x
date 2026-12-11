using System;
using System.Collections.Generic;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// Shared power maths used by the ship and colony Power tabs. The tabs themselves stay as
/// sibling classes (<see cref="Pulsar4X.Client.ShipPowerDisplay"/> and
/// <see cref="Pulsar4X.Client.ColonyPowerDisplay"/>): their history, summary rows, and load
/// models are too different to be one class without a large adapter.
/// </summary>
public static class PowerTotals
{
    /// <summary>
    /// Demand if every load ran at once, kW: the sum of finite positive nameplates, never
    /// below current demand. Zero or non-finite nameplates are skipped; nothing is invented.
    /// </summary>
    public static double PotentialLoad_kW(double demand_kW, IEnumerable<double> nameplates_kW)
    {
        double nameplate = 0;
        foreach (var n in nameplates_kW)
        {
            if (double.IsFinite(n) && n > 0)
                nameplate += n;
        }
        double demand = double.IsFinite(demand_kW) ? demand_kW : 0;
        return Math.Max(demand, nameplate);
    }
}
