using System;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// Colony power totals for the Power tab summary. Potential load is the sum of each
/// consumer's nameplate (<see cref="ColonyPowerConsumerRow.Nameplate_kW"/>), never below
/// current demand. The projector already fills nameplate with draw when a line has no
/// separate nameplate (life support, mining); idle production draws a fraction of its nameplate.
/// </summary>
public static class ColonyPowerTotals
{
    /// <summary>
    /// Demand if every load ran at once, kW: each consumer at its nameplate (idle production
    /// included). Never less than current demand. A line with no nameplate uses its current
    /// draw; zero or non-finite figures are skipped.
    /// </summary>
    public static double PotentialLoad_kW(ColonyPowerView p)
        => PowerTotals.PotentialLoad_kW(p.Demand_kW, p.Consumers.Select(Nameplate_kW));

    /// <summary>
    /// The consumer's nameplate draw, kW. Uses <see cref="ColonyPowerConsumerRow.Nameplate_kW"/>
    /// when it is a finite positive figure; otherwise the current <see cref="ColonyPowerConsumerRow.Draw_kW"/>.
    /// Returns 0 when neither is a usable nameplate (nothing is invented).
    /// </summary>
    public static double Nameplate_kW(ColonyPowerConsumerRow c)
    {
        if (double.IsFinite(c.Nameplate_kW) && c.Nameplate_kW > 0)
            return c.Nameplate_kW;
        if (double.IsFinite(c.Draw_kW) && c.Draw_kW > 0)
            return c.Draw_kW;
        return 0;
    }
}
