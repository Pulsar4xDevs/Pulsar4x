using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Server.Web;

// The browser's Logistics & Refit window (js/modules/logistics-refit.js): mineral depletion forecasts, the faction-wide
// resource balance sheet, the planned freight routes, and the shipyard refit and retool estimate.
// Every endpoint here is a pure calculator over figures the browser posts from its own faction's projection. Nothing is read
// from the game, so these need no session: a visitor learns nothing it did not send. Planned routes live in the browser
// (localStorage); a route is only an engine order when the player dispatches it (FleetHaulContractCommand over the socket).

/// <summary>One mineral a colony mines, as the browser has it from <see cref="ColonyMiningView"/>.</summary>
public sealed record MiningInput(int MineralId, string Name, long? AvailableToMine, long AnnualProduction, long? Stockpile);

/// <summary>What one unit of a production item takes, from <see cref="ConstructibleItemView"/>.</summary>
public sealed record CostInput(string Name, long PerUnit);

/// <summary>A production line's head job: its daily rate and what one unit of it takes.</summary>
public sealed record LineInput(string JobName, double RatePerDay, long IndustryPointsPerUnit, IReadOnlyList<CostInput> Costs);

public sealed record ForecastColonyInput(int ColonyId, string Name, IReadOnlyList<MiningInput> Minerals, IReadOnlyList<LineInput>? Lines = null);
public sealed record ForecastRequest(IReadOnlyList<ForecastColonyInput> Colonies);

/// <summary>How long a deposit lasts at the colony's present rate. <see cref="Status"/>: critical (under a year), low (under five),
/// healthy, idle (nothing mined), or unknown (the survey does not give the amount).</summary>
public sealed record DepletionRow(int MineralId, string Mineral, long? Remaining, long AnnualProduction, double? Years, double? Days, string Status);
public sealed record ColonyForecast(int ColonyId, string Colony, IReadOnlyList<DepletionRow> Minerals);
public sealed record BalanceRow(string Resource, double ProducedPerYear, double ConsumedPerYear, double NetPerYear, long Stockpile);
public sealed record ForecastPayload(IReadOnlyList<ColonyForecast> Colonies, IReadOnlyList<BalanceRow> Balance);

/// <summary>A planned recurring haul run. <see cref="EtaDays"/> is the round trip at <see cref="SpeedMps"/> over
/// <see cref="DistanceM"/>, worked out by the server; null when the speed is not known.</summary>
public sealed record FreightRoute(
    string Id, int SourceId, string SourceName, int DestId, string DestName, int FleetId, string FleetName,
    string CargoId, string CargoName, long Quantity, bool Active = true, double DistanceM = 0, double SpeedMps = 0, double? EtaDays = null);

/// <summary><see cref="Op"/>: add, toggle or remove. <see cref="Route"/> for add, <see cref="RouteId"/> for the others.</summary>
public sealed record RouteRequest(string Op, IReadOnlyList<FreightRoute>? Routes, FreightRoute? Route = null, string? RouteId = null);
public sealed record RouteResult(IReadOnlyList<FreightRoute> Routes, string? Error);

/// <summary>A ship class as a shipyard builds it. <see cref="Parts"/>: component name, count and refit points to mount one.</summary>
public sealed record ClassInput(string Name, double MassKg, long IndustryPoints, IReadOnlyList<CostInput> Costs, IReadOnlyList<RefitTargetPartView>? Parts = null);
public sealed record YardInput(string Name, double RatePerDay, double SlipSizeT, string RepeatItemName, double RepeatBonus);
public sealed record RefitRequest(YardInput Yard, ClassInput Current, ClassInput Target);
public sealed record CostDeltaRow(string Resource, long Current, long Target, long Delta);
public sealed record RefitEstimate(
    string Current, string Target, double CurrentTons, double TargetTons, double TonnageDelta, bool FitsSlip,
    IReadOnlyList<CostDeltaRow> Costs, long MineralDelta, long RefitPoints, double? RefitDays,
    double? CurrentBuildDays, double? TargetBuildDays, double? RetoolDays, bool Retool);

public static class LogisticsAndRefitView
{
    public const double CriticalYears = 1, LowYears = 5;
    public const int MaxRoutes = 64;
    private const double DaysPerYear = 365.25, SecondsPerDay = 86400;

    /// <summary>What of a production line's items keeps its costs for the browser: a shipyard's hulls (the refit estimate) and the
    /// item at the head of the queue (the balance sheet's consumption). The rest go without, as before.</summary>
    public static IReadOnlyList<IndustryCostItem> KeptCosts(ProductionLineView line, ConstructibleItemView item)
        => line.IsShipyard || line.Jobs.Count > 0 && line.Jobs[0].Name == item.Name ? item.Costs : Array.Empty<IndustryCostItem>();

    public static string StatusOf(double? years, long annualProduction)
    {
        if (annualProduction <= 0) return "idle";
        if (years == null) return "unknown";
        return years < CriticalYears ? "critical" : years < LowYears ? "low" : "healthy";
    }

    /// <summary>Years and days left of each mineral the colony mines or could mine, soonest gone first.</summary>
    public static IReadOnlyList<DepletionRow> Depletion(IEnumerable<MiningInput> minerals)
    {
        var rows = new List<DepletionRow>();
        foreach (var m in minerals)
        {
            if (m.AnnualProduction <= 0 && (m.AvailableToMine ?? 0) <= 0) continue;
            double? years = m.AnnualProduction > 0 && m.AvailableToMine is { } left ? (double)left / m.AnnualProduction : null;
            rows.Add(new DepletionRow(m.MineralId, m.Name, m.AvailableToMine, m.AnnualProduction, years, years * DaysPerYear, StatusOf(years, m.AnnualProduction)));
        }
        return rows.OrderBy(r => r.Years ?? double.MaxValue).ThenBy(r => r.Mineral, StringComparer.Ordinal).ToList();
    }

    /// <summary>A year of a line's head job: units a day (rate over points a unit) times what each unit takes.</summary>
    public static IEnumerable<(string Resource, double PerYear)> Consumption(LineInput line)
    {
        if (line.RatePerDay <= 0 || line.IndustryPointsPerUnit <= 0) yield break;
        double unitsPerYear = line.RatePerDay / line.IndustryPointsPerUnit * DaysPerYear;
        foreach (var c in line.Costs)
            if (c.PerUnit > 0) yield return (c.Name, c.PerUnit * unitsPerYear);
    }

    /// <summary>Production against the head jobs' use of every mineral across the faction's colonies, biggest shortfall first.</summary>
    public static IReadOnlyList<BalanceRow> Balance(IEnumerable<ForecastColonyInput> colonies)
    {
        var produced = new Dictionary<string, double>(StringComparer.Ordinal);
        var consumed = new Dictionary<string, double>(StringComparer.Ordinal);
        var stock = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var colony in colonies)
        {
            foreach (var m in colony.Minerals)
            {
                produced[m.Name] = produced.GetValueOrDefault(m.Name) + m.AnnualProduction;
                stock[m.Name] = stock.GetValueOrDefault(m.Name) + (m.Stockpile ?? 0);
            }
            foreach (var line in colony.Lines ?? Array.Empty<LineInput>())
                foreach (var (resource, perYear) in Consumption(line))
                    consumed[resource] = consumed.GetValueOrDefault(resource) + perYear;
        }
        // Minerals only: a job's other inputs (refined goods, components) are not mined, so they have no production to set against.
        return produced.Keys
            .Select(name => new BalanceRow(name, produced[name], consumed.GetValueOrDefault(name), produced[name] - consumed.GetValueOrDefault(name), stock[name]))
            .Where(r => r.ProducedPerYear > 0 || r.ConsumedPerYear > 0 || r.Stockpile > 0)
            .OrderBy(r => r.NetPerYear).ThenBy(r => r.Resource, StringComparer.Ordinal).ToList();
    }

    public static ForecastPayload Forecast(ForecastRequest request)
    {
        var colonies = request.Colonies ?? Array.Empty<ForecastColonyInput>();
        return new ForecastPayload(
            colonies.Select(c => new ColonyForecast(c.ColonyId, c.Name, Depletion(c.Minerals ?? Array.Empty<MiningInput>()))).ToList(),
            Balance(colonies.Select(c => c with { Minerals = c.Minerals ?? Array.Empty<MiningInput>() })));
    }

    /// <summary>Why the route cannot be planned, or null.</summary>
    public static string? Validate(FreightRoute route, IReadOnlyList<FreightRoute> others)
    {
        if (route.SourceId <= 0 || route.DestId <= 0) return "Choose the colony to load at and the one to unload at.";
        if (route.SourceId == route.DestId) return "The two ends of a route must be different colonies.";
        if (route.FleetId <= 0) return "Assign a fleet or ship to the route.";
        if (string.IsNullOrWhiteSpace(route.CargoId)) return "Choose what the route carries.";
        if (route.Quantity <= 0) return "The quantity must be more than nothing.";
        if (route.DistanceM < 0 || route.SpeedMps < 0 || !double.IsFinite(route.DistanceM) || !double.IsFinite(route.SpeedMps)) return "The distance and speed must be positive.";
        if (others.Count >= MaxRoutes) return $"At most {MaxRoutes} routes can be planned.";
        if (others.Any(o => o.FleetId == route.FleetId && o.SourceId == route.SourceId && o.DestId == route.DestId && o.CargoId == route.CargoId))
            return "That fleet already runs this cargo between these colonies.";
        return null;
    }

    /// <summary>Days for a round trip, or null when the speed is not known.</summary>
    public static double? RoundTripDays(double distanceM, double speedMps)
        => speedMps > 0 ? 2 * distanceM / speedMps / SecondsPerDay : null;

    public static RouteResult Routes(RouteRequest request)
    {
        var routes = (request.Routes ?? Array.Empty<FreightRoute>()).Take(MaxRoutes).ToList();
        switch (request.Op)
        {
            case "add":
                if (request.Route is not { } route) return new RouteResult(routes, "No route was given.");
                if (Validate(route, routes) is { } why) return new RouteResult(routes, why);
                int next = 1;
                while (routes.Any(r => r.Id == $"r{next}")) next++;
                routes.Add(route with { Id = $"r{next}", Active = true, EtaDays = RoundTripDays(route.DistanceM, route.SpeedMps) });
                return new RouteResult(routes, null);
            case "toggle":
            case "remove":
                int at = routes.FindIndex(r => r.Id == request.RouteId);
                if (at < 0) return new RouteResult(routes, "There is no such route.");
                if (request.Op == "remove") routes.RemoveAt(at);
                else routes[at] = routes[at] with { Active = !routes[at].Active };
                return new RouteResult(routes, null);
            default:
                return new RouteResult(routes, $"Unknown route operation '{request.Op}'.");
        }
    }

    /// <summary>
    /// The target class against what the slipway is tooled for. The refit points are those of the parts the target has more of
    /// (<see cref="RefitTargetPartView.Cost"/> each). A yard builds its practised class <see cref="YardInput.RepeatBonus"/> faster;
    /// changing class loses that, and <see cref="RefitEstimate.RetoolDays"/> is the time it adds to one hull of the target.
    /// </summary>
    public static RefitEstimate Refit(RefitRequest request)
    {
        var (yard, current, target) = (request.Yard, request.Current, request.Target);
        double currentTons = current.MassKg / 1000, targetTons = target.MassKg / 1000;
        var now = current.Costs.GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.Sum(c => c.PerUnit));
        var then = target.Costs.GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.Sum(c => c.PerUnit));
        var costs = now.Keys.Union(then.Keys)
            .Select(name => new CostDeltaRow(name, now.GetValueOrDefault(name), then.GetValueOrDefault(name), then.GetValueOrDefault(name) - now.GetValueOrDefault(name)))
            .OrderByDescending(r => Math.Abs(r.Delta)).ThenBy(r => r.Resource, StringComparer.Ordinal).ToList();

        var had = (current.Parts ?? Array.Empty<RefitTargetPartView>()).GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.Sum(p => p.Count));
        long refitPoints = (target.Parts ?? Array.Empty<RefitTargetPartView>())
            .Sum(p => Math.Max(0, p.Count - had.GetValueOrDefault(p.Name)) * p.Cost);

        bool retool = !string.Equals(yard.RepeatItemName, target.Name, StringComparison.Ordinal);
        double tooled = 1 + Math.Max(0, yard.RepeatBonus);
        double? Days(long points, bool practised) => yard.RatePerDay > 0 ? points / (yard.RatePerDay * (practised ? tooled : 1)) : null;
        double? currentDays = Days(current.IndustryPoints, yard.RepeatItemName == current.Name);
        double? targetDays = Days(target.IndustryPoints, !retool);
        double? retoolDays = !retool ? 0 : yard.RatePerDay > 0 ? Days(target.IndustryPoints, false) - Days(target.IndustryPoints, true) : null;

        return new RefitEstimate(current.Name, target.Name, currentTons, targetTons, targetTons - currentTons,
            yard.SlipSizeT <= 0 || targetTons <= yard.SlipSizeT, costs, costs.Sum(c => c.Delta), refitPoints, Days(refitPoints, false),
            currentDays, targetDays, retoolDays, retool);
    }
}
