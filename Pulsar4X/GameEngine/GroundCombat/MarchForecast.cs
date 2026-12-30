using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;

namespace Pulsar4X.GroundCombat;

/// <summary>What a trip takes of an army (<see cref="MarchForecast.Trip"/>).</summary>
/// <param name="FoodKg">The food and water that it needs on it, away from colonies.</param>
/// <param name="FoodShortKg">How much more of it the army would have to carry, with the margin; 0 when it has enough.</param>
/// <param name="FuelShortKg">The same for fuel.</param>
internal sealed record MarchTrip(TimeSpan Time, double FoodKg, double FoodShortKg, double FuelShortKg)
{
    public bool Lasts => FoodShortKg <= 0 && FuelShortKg <= 0;
}

/// <summary>
/// What a march would come to if it were ordered now (<see cref="GroundArmies.Order(Entity, RoutePoint)"/>). A copy of the army goes all the way by the engine's own steps, with its fuel, its food
/// and its refills day by day, and nothing in the game changes. It does not look at hostile armies, so it cannot give one away.
/// </summary>
internal sealed class MarchForecast
{
    /// <summary>After so many the days are no longer looked at one by one. By then the pace changes no more, so the arrival is right all the same.</summary>
    const int MostDays = 1000;

    readonly Game _game;
    readonly GroundBattleRulesBlueprint _rules;
    readonly Entity _body;
    readonly double _radius;
    readonly int _factionId;
    /// <summary>The copy.</summary>
    readonly ArmyDB _army;
    /// <summary>What it would have taken from the colonies.</summary>
    readonly Dictionary<(int Colony, string Good), double> _drawn = new();
    readonly DateTime _leaves;
    DateTime _at, _nextDay;
    int _days;

    double _km, _crawlKm;
    double? _dryAfterKm;
    /// <summary>How long it marches, how long it would with fuel all the way, and how long it goes without any.</summary>
    TimeSpan _marched, _fuelled, _crawl;
    DateTime? _suppliesEnd, _foodEnds;

    /// <summary>The food and water that it needs away from colonies, and what of it its rations and supplies do not cover.</summary>
    double _neededKg, _lackedKg;

    MarchForecast(Entity body, int factionId, ArmyDB army, DateTime at)
    {
        (_game, _body, _factionId, _army) = (body.Manager.Game, body, factionId, (ArmyDB)army.Clone());
        (_rules, _radius, _leaves) = (GroundArmies.RulesOf(_game), GroundArmies.RadiusM(_body), _army.ReadyAt ?? at);
        _at = _leaves;
        // Until it is ready its colony feeds it.
        if (_army.ReadyAt != null)
            (_army.ReadyAt, _army.FedAt) = (null, _leaves);
        // None is planned before there is any army.
        var runs = body.Manager.ManagerSubpulses.HotLoopProcessorsNextRun;
        _nextDay = runs.ContainsKey(typeof(ArmyDB)) && runs[typeof(ArmyDB)] is { } day ? day : at.AddDays(1);
        while (_nextDay <= _leaves)
            _nextDay = _nextDay.AddDays(1);
    }

    public static GroundMarchForecast Of(Entity entity, Entity colony)
    {
        if (!entity.TryGetDataBlob<ArmyDB>(out var army) || GroundArmies.SiteOf(colony) is not { } to || colony.Need<ColonyInfoDB>().PlanetEntity != GroundArmies.BodyOf(entity))
            return new() { Refusal = "An army marches to a colony on the body it stands on." };
        if (army.BattleId >= 0 || army.AssaultId >= 0 || army.Groups.Count == 0)
            return new() { Refusal = "The army is fighting." };
        var at = entity.Manager.ManagerSubpulses.NextSafeInterruptTime;
        var march = new MarchForecast(GroundArmies.BodyOf(entity), entity.FactionOwnerID, army, at);
        var place = army.PlaceAt(at, march._rules, march._radius);
        string goal = colony.GetName(entity.FactionOwnerID);
        if (!army.Aboard && LandRoutes.DistanceKm(place, to, march._radius) < 0.1)
            return new() { There = true, Goal = goal };
        return march.Go(entity, at, place, to) with { Goal = goal, GoalIsYours = colony.FactionOwnerID == entity.FactionOwnerID, AsOf = at };
    }

    /// <summary>
    /// What an army would lack for a trip over land, by the same steps: there, some days on the spot, and back the same way or not. Its rations count for it, and what everybody has in the pockets. It need not be in the game, so
    /// that one can be put together for a trip, and the way is given, so that several can be tried without looking for it again.
    /// </summary>
    /// <param name="margin">This share of all the food and fuel that it takes is to be left over at the end.</param>
    public static MarchTrip Trip(Entity body, int factionId, ArmyDB army, List<RoutePoint> route, DateTime at, double daysThere, bool back, double margin)
    {
        var march = new MarchForecast(body, factionId, army, at);
        var its = march._army;
        GroundFuel.Settle(its, march._at, body);
        its.StandAt(route[0], march._at);
        march.Refill();
        var runner = march._game.GroundCombat.Runner;
        double km = LandRoutes.LengthKm(route, march._radius) * (back ? 2 : 1) * (1 + margin), burns = its.Groups.Sum(g => GroundFuel.KgPerKm(g, runner)) * march._rules.MarchFuelShare;
        // Days on the spot are days of a battle, in which engines run too, and nobody brings fuel.
        double fights = daysThere * march._rules.FuelShareADay * its.Groups.Sum(g => GroundFuel.Holds(g, runner, p => p.FuelKg)) * (1 + margin);
        double fuelShort = burns <= 0 || march.RangeKm() is not { } range ? 0 : Math.Max(0, (km - range) * burns + fights);
        double rations = (march._rules.RationDays - its.Groups.Max(g => g.HungryDays)) * GroundRations.KgPerDay(new ArmyDB { Groups = its.Groups, Route = route }, march._game.StartingGameData);

        march.March(route);
        march.Wait(march._at.AddDays(daysThere));
        if (back)
            march.March(Enumerable.Reverse(route).ToList());
        march.Eat(GroundFuel.ColonyAt(its, factionId, march._at, body));
        double left = march.Has(ClashRunner.Rations) + march.Has(ClashRunner.Supplies) + rations - march._lackedKg;
        return new MarchTrip(march._at - march._leaves, march._neededKg, Math.Max(0, margin * march._neededKg - left), fuelShort);
    }

    GroundMarchForecast Go(Entity entity, DateTime at, RoutePoint place, RoutePoint to)
    {
        var over = GroundTransports.GoesOver(_army.Groups, _game.StartingGameData, _rules);
        var route = _army.Aboard ? null : LandRoutes.Find(BodySurfaces.SurfaceFor(_body), place, to, _game.GroundCombat.Rules, over);
        string? refusal = null;
        Entity? flotilla = null, depot = null;
        SeaWay? way = null;
        bool here = false;
        if (_army.Aboard)
        {
            (refusal, way, here) = SeaTransports.FromAboard(entity, to, at);
            flotilla = SeaTransports.PartnerOf(entity);
        }
        else if (route == null)
        {
            refusal = GroundArmies.NoWay(over);
            if (refusal == null)
                (refusal, flotilla, way) = SeaTransports.Across(entity, to, at);
        }
        if (refusal != null)
            return !refusal.StartsWith(SeaTransports.NoLand) ? new() { Refusal = refusal }
                : new() { Refusal = char.ToUpperInvariant(refusal[SeaTransports.NoLand.Length]) + refusal[(SeaTransports.NoLand.Length + 1)..], Blocked = SeaBetween(place, to) ? "the sea is in the way" : "no way over land leads there" };

        GroundFuel.Settle(_army, _at, _body);
        // One that needs a flotilla sets out as it is.
        if (route != null)
            depot = Refill();
        double tanks = Has(ClashRunner.Fuel), holds = _army.Groups.Sum(g => GroundFuel.Holds(g, _game.GroundCombat.Runner, p => p.FuelKg)), tankers = Has(ClashRunner.CargoFuel), rations = Has(ClashRunner.Rations);
        double? range = RangeKm();
        if (route != null)
            March(route);
        else
            Cross(flotilla!.Need<ArmyDB>(), way!, here);
        if (_days < MostDays)
            Eat(GroundFuel.ColonyAt(_army, _factionId, _at, _body));
        return new()
        {
            Leaves = _leaves, Arrives = _at, Km = _km, SeaKm = way == null ? 0 : LandRoutes.LengthKm(way.Sea, _radius), Flotilla = flotilla?.GetName(_factionId) ?? "",
            RefilledAt = depot?.GetName(_factionId) ?? "", TankShare = holds > 0 ? Math.Min(1, tanks / holds) : 1, TankerKg = tankers, RationsKg = rations, RangeKm = range, RangeLeftKm = RangeKm(),
            DryAfterKm = _dryAfterKm, CrawlKm = _crawlKm, Crawl = _crawl, Delay = _marched > _fuelled ? _marched - _fuelled : TimeSpan.Zero, SuppliesEnd = _suppliesEnd, FoodEnds = _foodEnds,
        };
    }

    bool SeaBetween(RoutePoint a, RoutePoint b)
    {
        var grid = new RouteGrid(BodySurfaces.SurfaceFor(_body), _game.GroundCombat.Rules);
        return Enumerable.Range(1, 99).Any(i => grid.IsSea(LandRoutes.Between(a, b, i / 100.0)));
    }

    /// <summary>With a flotilla, as <see cref="SeaTransports.GoesOn"/> has it.</summary>
    /// <param name="here">It is aboard, and goes ashore where the flotilla is.</param>
    void Cross(ArmyDB flotilla, SeaWay way, bool here)
    {
        var its = (ArmyDB)flotilla.Clone();
        var before = _army.Crossing;
        if (way.Approach.Count > 0)
        {
            _army.Crossing = null;
            GroundArmies.SetOut(its, way.Fetch, _at, _body);
            March(way.Approach);
            Refill();
            Wait(its.ArrivesAt(_rules, _radius));
            Wait(_at + SeaTransports.BoardingTime(_army, its, _game));
        }
        else if (!_army.Aboard)
            Wait(before!.Done!.Value);
        _army.Crossing = new SeaCrossing(-1, way.Sea[0], way.Sea, way.Ashore, Aboard: true);
        if (!here)
        {
            GroundArmies.SetOut(its, way.Sea, _at, _body);
            Wait(its.ArrivesAt(_rules, _radius));
        }
        // It may be going ashore there already.
        Wait(here && before is { Done: { } done } && before.Sea[^1] == way.Sea[0] ? done : _at + SeaTransports.BoardingTime(_army, its, _game));
        _army.Crossing = null;
        _army.StandAt(way.Sea[^1], _at);
        March(way.Ashore);
    }

    Entity? Refill()
    {
        var depot = GroundFuel.ColonyAt(_army, _factionId, _at, _body);
        if (depot != null)
            GroundFuel.Restock(_army, depot, _drawn);
        return depot;
    }

    int Has(string what) => _army.Groups.Sum(g => g.Ammo.GetValueOrDefault(what));

    bool Dry => _army.Groups.Any(g => GroundTransports.MarchOf(g, _game.StartingGameData).Dry);

    double? RangeKm()
    {
        var runner = _game.GroundCombat.Runner;
        return Dry ? 0 : _rules.MarchFuelShare <= 0 || _army.Groups.All(g => GroundFuel.KgPerKm(g, runner) <= 0) ? null : GroundFuel.KmLeft(_army.Groups, runner) / _rules.MarchFuelShare;
    }

    /// <summary>To the end of a route, from one event to the next (<see cref="GroundArmies.Plan"/>).</summary>
    void March(List<RoutePoint> route)
    {
        double length = LandRoutes.LengthKm(route, _radius), left = length;
        var from = _at;
        bool dry = Dry;
        GroundArmies.SetOut(_army, route, _at, _body);
        var fuelled = _army;
        if (dry)
        {
            fuelled = (ArmyDB)_army.Clone();
            fuelled.Groups = _army.Groups.Select(g => GroundFuel.IsDry(g) ? GroundFuel.With(g, ClashRunner.Fuel, 1) : g).ToList();
            GroundArmies.SetOut(fuelled, route, _at, _body);
        }
        _fuelled += fuelled.ArrivesAt(_rules, _radius) - _at;
        while (length > 0)
        {
            if (dry)
                _dryAfterKm ??= _km + length - left;
            var arrives = _army.ArrivesAt(_rules, _radius);
            // Not in the second that is under way.
            var next = GroundFuel.RunsDry(_army, _body) is { } runsDry && runsDry < arrives ? runsDry > _at ? runsDry : _at.AddSeconds(1) : arrives;
            bool day = _nextDay < next && _days < MostDays;
            if (day)
                next = _nextDay;
            double then = next >= arrives ? 0 : LandRoutes.LengthKm(_army.RouteLeft(next, _rules, _radius), _radius);
            if (dry)
                (_crawl, _crawlKm) = (_crawl + (next - _at), _crawlKm + left - then);
            (left, _at) = (then, next);
            if (day)
                Day();
            else if (next >= arrives)
                break;
            else
            {
                GroundFuel.Settle(_army, _at, _body);
                GroundFuel.ChangePace(_army, _at, _body);
            }
            dry = Dry;
        }
        GroundFuel.Settle(_army, _at, _body);
        _army.StandAt(route[^1], _at);
        (_km, _marched) = (_km + length, _marched + (_at - from));
    }

    /// <summary>It stands, or is aboard, until a time. One that is past is now.</summary>
    void Wait(DateTime until)
    {
        while (_nextDay <= until && _days < MostDays)
        {
            _at = _nextDay;
            Day();
        }
        if (until > _at)
            _at = until;
    }

    /// <summary>As <see cref="GroundFuel.Day"/>.</summary>
    void Day()
    {
        Eat(GroundFuel.Tend(_army, _factionId, _at, _body, _drawn));
        GroundRefit.Day(_army, _at, _body);
        _nextDay = _nextDay.AddDays(1);
        _days++;
    }

    void Eat(Entity? colony)
    {
        var since = _army.FedAt ?? _at;
        _army.FedAt = _at;
        double days = (_at - since).TotalDays;
        if (days <= 0)
            return;
        double needs = GroundRations.KgPerDay(_army, _game.StartingGameData) * days;
        if (colony != null && GroundRations.Feeds(colony, needs))
            needs = 0;
        double has = Has(ClashRunner.Rations) + Has(ClashRunner.Supplies), hungry = _army.Groups.Max(g => g.HungryDays);
        _army.Groups = GroundRations.Feed(_army, colony, days, _game);
        (_neededKg, _lackedKg) = (_neededKg + needs, _lackedKg + Math.Max(0, needs - has));
        if (needs <= has)
            return;
        var empty = since.AddDays(days * has / needs);
        DateTime NotBefore(DateTime then) => then > _leaves ? then : _leaves;
        _suppliesEnd ??= NotBefore(empty);
        if (_army.Groups.Any(g => g.HungryDays > _rules.RationDays))
            _foodEnds ??= NotBefore(empty.AddDays(Math.Max(0, _rules.RationDays - hungry)));
    }
}
