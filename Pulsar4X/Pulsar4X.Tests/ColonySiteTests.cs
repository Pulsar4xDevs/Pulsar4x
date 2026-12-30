using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// Each colony has its own place on its body (<see cref="ColonySites"/>, docs/plans/colony-impact.md §2): from the scenario data,
/// or picked from the game's seed and the colony's id away from the body's other colonies; kept through a save; and the doom
/// asteroid strikes each at its own distance.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ColonySiteTests
{
    static NewGameResult DoomScenario(int seed = 12345)
    {
        var created = DoomImpactStart.Create(seed);
        created.Game.Settings.EnforceSingleThread = true;
        created.Game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        created.Game.Damage.ResetEngines();
        return created;
    }

    static double SurfaceDistanceM(double lat1, double lon1, double lat2, double lon2, double radiusM)
    {
        var a = ColonySites.Up(lat1, lon1);
        var b = ColonySites.Up(lat2, lon2);
        return Math.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1)) * radiusM;
    }

    static List<Entity> ColoniesOn(StarSystem system, Entity body) => system.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
        .Where(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity?.Id == body.Id).OrderBy(c => c.Id).ToList();

    /// <summary>
    /// Designer-fixes item 7: every colony of the Warp Tech, Expanse Flashpoint and Early Tech starts stands on dry ground of its
    /// body's surface (the one the map's globe and the strike scenes draw): the Earth HQs from their data (the Expanse's UN Earth
    /// Command at 19.4 N 99.1 W), the rest picked away from the sea. The strike scenes' patch is at the site.
    /// </summary>
    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.ExpanseFlashpoint")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void EveryStartingColony_StandsOnLand(string scenario)
    {
        var game = GameSetup.NewFromScenario("Data", scenario, 12345).Game;
        int earth = 0;
        foreach (var system in game.Systems)
            foreach (var colony in system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            {
                if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                string name = $"{colony.GetOwnersName()} on {info.PlanetEntity.GetOwnersName()}";
                Assert.That(info.SiteLatitudeDeg, Is.Not.Null, name);
                var up = ColonySites.Up(info.SiteLatitudeDeg!.Value, info.SiteLongitudeDeg!.Value);
                var ground = BodySurfaces.SurfaceFor(info.PlanetEntity).SampleAt(up.X, up.Y, up.Z).Kind;
                Assert.That(ground, Is.Not.EqualTo(Pulsar4X.Api.Surfaces.SurfaceKind.Ocean), name);
                var patch = ColonySurfacePatch.Of(colony);
                Assert.That(patch.LatitudeDeg, Is.EqualTo(info.SiteLatitudeDeg.Value).Within(1e-6), name);
                Assert.That(patch.LongitudeDeg, Is.EqualTo(info.SiteLongitudeDeg.Value).Within(1e-6), name);
                if (info.PlanetEntity.GetOwnersName() == "Earth")
                    earth++;
            }
        Assert.That(earth, Is.GreaterThan(0));
        if (scenario.EndsWith("ExpanseFlashpoint"))
        {
            var hq = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
                .Single(c => (c.TryGetDataBlob<ColonyInfoDB>(out var cColonyInfoDB) ? cColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.GetOwnersName() == "Earth").TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB));
            Assert.That((hq.SiteLatitudeDeg, hq.SiteLongitudeDeg), Is.EqualTo((19.4, -99.1)));
        }
    }

    /// <summary>
    /// The data's latitudes (39.0 to 50.1 N, Ellie's impact at 45 N) are outside the band (±<see cref="ColonySites.MaxLatitudeDeg"/>), so
    /// the colonies and Ellie's impact point stand on its edge at the data's longitudes; the Sino-Pacific Coalition's (13.75 N,
    /// designer-fixes item 7: Bangkok, on land) is inside it.
    /// </summary>
    [Test]
    public void EarthsColonies_StandWhereTheDataPutsThem_InTheLatitudeBand()
    {
        var created = DoomScenario();
        if (!created.Body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double radius = massVolumeDB.RadiusInM;
        var expected = new Dictionary<string, (double Lat, double Lon)>
        {
            ["Earth HQ"] = (43.6, 1.4),
            ["Americas Compact"] = (39.0, -77.0),
            ["Sino-Pacific Coalition"] = (13.75, 100.5),
            ["Euro Consortium"] = (50.1, 8.7),
        };
        var onEarth = ColoniesOn(created.System, created.Body);
        Assert.That(onEarth.Select(c => c.GetOwnersName()), Is.EquivalentTo(expected.Keys));
        foreach (var colony in onEarth)
        {
            var (dataLat, lon) = expected[colony.GetOwnersName()];
            double lat = ColonySites.InBand(dataLat);
            Assert.That(lat, Is.EqualTo(Math.Min(dataLat, ColonySites.MaxLatitudeDeg)));
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            Assert.That(info.SiteLatitudeDeg, Is.EqualTo(lat));
            Assert.That(info.SiteLongitudeDeg, Is.EqualTo(lon));
            if (!colony.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var rel = positionDB.RelativePosition;
            Assert.That(rel.Length(), Is.EqualTo(radius).Within(1e-6 * radius), "on the surface");
            var patch = ColonySurfacePatch.Of(colony);
            Assert.That(patch.LatitudeDeg, Is.EqualTo(lat).Within(1e-9));
            Assert.That(patch.LongitudeDeg, Is.EqualTo(lon).Within(1e-9));
        }
        var doom = created.System.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single();
        Assert.That(doom.ImpactLatitudeDeg, Is.EqualTo(ColonySites.MaxLatitudeDeg));
        Assert.That(doom.ImpactLongitudeDeg, Is.EqualTo(-5.0));
    }

    /// <summary>Three new colonies on Mars: the same places in the same game, each at least the spacing from the others.</summary>
    [Test]
    public void APickedSite_ComesFromTheSeedAndId_AwayFromTheOtherColonies()
    {
        (double, double)[] Found(int seed)
        {
            var created = DoomScenario(seed);
            var mars = created.System.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().Single(b => b.GetDefaultName() == "Mars");
            if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var species = factionInfoDB.Species[0];
            for (int i = 0; i < 3; i++)
                ColonyFactory.CreateColony(created.Faction, species, mars, 1000);
            if (!mars.TryGetDataBlob<MassVolumeDB>(out var marsMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double radius = marsMassVolumeDB.RadiusInM;
            var onMars = ColoniesOn(created.System, mars);
            Assert.That(onMars.Count, Is.GreaterThanOrEqualTo(3));
            foreach (var a in onMars)
            {
                if (!a.TryGetDataBlob<ColonyInfoDB>(out var ia)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                Assert.That(ia.SiteLatitudeDeg, Is.Not.Null);
                Assert.That(Math.Abs(ia.SiteLatitudeDeg!.Value), Is.LessThanOrEqualTo(ColonySites.MaxLatitudeDeg), "in the band");
                if (!a.TryGetDataBlob<PositionDB>(out var aPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                var rel = aPositionDB.RelativePosition;
                // The site as Mars has turned at the game time (map-zoom item 9).
                var up = ColonySites.UpAt(mars, ia.SiteLatitudeDeg!.Value, ia.SiteLongitudeDeg!.Value, a.StarSysDateTime) * radius;
                Assert.That((rel - up).Length(), Is.LessThan(1e-3), $"{a.GetOwnersName()}: the position is the site");
                foreach (var b in onMars.Where(b => b.Id > a.Id))
                {
                    if (!b.TryGetDataBlob<ColonyInfoDB>(out var ib)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                    Assert.That(SurfaceDistanceM(ia.SiteLatitudeDeg.Value, ia.SiteLongitudeDeg.Value, ib.SiteLatitudeDeg!.Value, ib.SiteLongitudeDeg!.Value, radius),
                        Is.GreaterThanOrEqualTo(ColonySites.MinSpacingM));
                }
            }
            return onMars.Select(c => ((c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).SiteLatitudeDeg!.Value, (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB2) ? colonyInfoDB2 : throw new KeyNotFoundException(nameof(ColonyInfoDB))).SiteLongitudeDeg!.Value)).ToArray();
        }

        var first = Found(12345);
        Assert.That(Found(12345), Is.EqualTo(first), "the same seed gives the same places");
        Assert.That(Found(54321), Is.Not.EqualTo(first), "another seed, other places");
    }

    static RoutePoint SiteOf(Entity colony)
        => colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? new(info.SiteLatitudeDeg!.Value, info.SiteLongitudeDeg!.Value) : throw new KeyNotFoundException(nameof(ColonyInfoDB));

    static Entity Found(NewGameResult created, Entity body)
        => ColonyFactory.CreateColony(created.Faction, created.Faction.TryGetDataBlob<FactionInfoDB>(out var faction) ? faction.Species[0] : throw new KeyNotFoundException(nameof(FactionInfoDB)), body, 1000);

    static double NearestM(RoutePoint site, IEnumerable<RoutePoint> others, double radiusM)
        => others.Select(o => SurfaceDistanceM(site.LatitudeDeg, site.LongitudeDeg, o.LatitudeDeg, o.LongitudeDeg, radiusM)).DefaultIfEmpty(double.PositiveInfinity).Min();

    static bool HasSeaWithin(BodySurface surface, RoutePoint site, double metres)
    {
        double degrees = metres / surface.Params.RadiusM * 180 / Math.PI;
        return Enumerable.Range(0, 72).Any(i => Enumerable.Range(1, 5).Any(ring =>
        {
            double way = i * Math.PI / 36, far = degrees * ring / 5;
            return surface.Sample(site.LatitudeDeg + far * Math.Sin(way), site.LongitudeDeg + far * Math.Cos(way) / Math.Cos(site.LatitudeDeg * Math.PI / 180)).Kind == SurfaceKind.Ocean;
        }));
    }

    /// <summary>
    /// Colonies placed on Earth stand on dry ground beside the ocean, and still keep the band and the spacing. That it is the ocean, not a
    /// lake, is asked of the sea routes, which look for the largest sea in their own way.
    /// </summary>
    [Test]
    public void OnABodyWithAnOcean_APickedSite_IsOnItsShore()
    {
        var created = DoomScenario();
        var surface = BodySurfaces.SurfaceFor(created.Body);
        var grid = new RouteGrid(surface, created.Game.GroundCombat.Rules);
        for (int i = 0; i < 6; i++)
        {
            var others = ColoniesOn(created.System, created.Body).Select(SiteOf).ToList();
            var site = SiteOf(Found(created, created.Body));
            TestContext.Out.WriteLine(site);
            Assert.That(surface.Sample(site.LatitudeDeg, site.LongitudeDeg).Kind, Is.Not.EqualTo(SurfaceKind.Ocean).And.Not.EqualTo(SurfaceKind.SeaIce), $"{site} is dry");
            Assert.That(Math.Abs(site.LatitudeDeg), Is.LessThanOrEqualTo(ColonySites.MaxLatitudeDeg));
            Assert.That(NearestM(site, others, surface.Params.RadiusM), Is.GreaterThanOrEqualTo(ColonySites.MinSpacingM));
            Assert.That(HasSeaWithin(surface, site, OceanShores.MaxShoreDistanceM), Is.True, $"{site} is on the shore");
            Assert.That(SeaRoutes.NearestShore(grid, site) is { } shore ? grid.Km(site, shore) : double.NaN, Is.LessThan(300), $"{site} is near the largest sea");
        }
    }

    /// <summary>When every shore is too near to a colony, the next one still gets a place on land, away from the others.</summary>
    [Test]
    public void WhenNoShoreIsFree_APickedSite_IsInland_AndKeepsTheSpacing()
    {
        var created = DoomScenario();
        var surface = BodySurfaces.SurfaceFor(created.Body);
        var shores = OceanShores.Sites(surface);
        var others = ColoniesOn(created.System, created.Body).Select(SiteOf).ToList();
        while (shores.Any(s => NearestM(s, others, surface.Params.RadiusM) >= ColonySites.MinSpacingM))
        {
            others.Add(SiteOf(Found(created, created.Body)));
            Assert.That(shores, Has.Member(others[^1]), "a shore while one is free");
        }

        var site = SiteOf(Found(created, created.Body));
        TestContext.Out.WriteLine($"{others.Count} colonies, then {site}");
        Assert.That(shores, Has.No.Member(site));
        Assert.That(surface.Sample(site.LatitudeDeg, site.LongitudeDeg).Kind, Is.Not.EqualTo(SurfaceKind.Ocean));
        Assert.That(NearestM(site, others, surface.Params.RadiusM), Is.GreaterThanOrEqualTo(ColonySites.MinSpacingM));
    }

    [TestCase("Mars")]
    [TestCase("Luna")]
    public void OnABodyWithoutAnOcean_APickedSite_IsAnywhereOnLandInTheBand(string name)
    {
        var created = DoomScenario();
        var body = created.System.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().Single(b => b.GetDefaultName() == name);
        var surface = BodySurfaces.SurfaceFor(body);
        Assert.That(OceanShores.Sites(surface), Is.Empty);
        var others = ColoniesOn(created.System, body).Select(SiteOf).ToList();
        var site = SiteOf(Found(created, body));
        Assert.That(Math.Abs(site.LatitudeDeg), Is.LessThanOrEqualTo(ColonySites.MaxLatitudeDeg));
        Assert.That(surface.Sample(site.LatitudeDeg, site.LongitudeDeg).Kind, Is.Not.EqualTo(SurfaceKind.Ocean));
        Assert.That(NearestM(site, others, surface.Params.RadiusM), Is.GreaterThanOrEqualTo(ColonySites.MinSpacingM));
    }

    sealed class Mask(Func<double, double, bool> isSea) : ISurfaceMask
    {
        public bool IsSea(double x, double y, double z) => isSea(Math.Asin(Math.Clamp(z, -1, 1)) * 180 / Math.PI, Math.Atan2(y, x) * 180 / Math.PI);
    }

    /// <summary>An Earth whose seas are where a function of the latitude and longitude says.</summary>
    static BodySurface WithSeas(Func<double, double, bool> isSea)
        => new(new BodySurfaceParams(42, SurfaceStyle.Rocky, 6.371e6, 0.306, 15, 1, 71, 0.66, 0, 0.05), new Mask(isSea));

    /// <summary>A lake 10 degrees across covers 0.2 % of the body, the ocean east of 100 E a fifth: only the ocean has shore sites.</summary>
    [Test]
    public void OnlyAnOceanHasShoreSites_NoLake_AndNoneOutsideTheBand()
    {
        static bool Lake(double lat, double lon) => Math.Abs(lat) < 5 && Math.Abs(lon) < 5;
        Assert.That(OceanShores.Sites(WithSeas(Lake)), Is.Empty);

        var sites = OceanShores.Sites(WithSeas((lat, lon) => Lake(lat, lon) || lon > 100));
        Assert.That(sites, Is.Not.Empty);
        // The ocean's two shores: 100 E and the date line.
        Assert.That(sites.Select(s => Math.Min(Math.Abs(s.LongitudeDeg - 100), 180 - Math.Abs(s.LongitudeDeg))), Is.All.LessThan(0.1));

        Assert.That(OceanShores.Sites(WithSeas((lat, _) => lat is > 30 and < 60)), Is.Empty, "an ocean, but too far north");
    }

    [Test]
    public void TheSite_SurvivesASave_AnOldColonyWithoutOneLoadsWhereItWas_AndOneOutsideTheBandComesIntoIt()
    {
        var created = DoomScenario();
        var onEarth = ColoniesOn(created.System, created.Body);
        var euro = onEarth.Single(c => c.GetOwnersName() == "Euro Consortium");
        // An old save: no site, the shared point along +X.
        var old = onEarth.Single(c => c.GetOwnersName() == "Americas Compact");
        if (!created.Body.TryGetDataBlob<MassVolumeDB>(out var bodyMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double radius = bodyMassVolumeDB.RadiusInM;
        if (!old.TryGetDataBlob<ColonyInfoDB>(out var oldColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        oldColonyInfoDB.SiteLatitudeDeg = null;
        if (!old.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        colonyInfoDB.SiteLongitudeDeg = null;
        if (!old.TryGetDataBlob<PositionDB>(out var oldPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        oldPositionDB.RelativePosition = new Vector3(radius, 0, 0);
        if (!euro.TryGetDataBlob<PositionDB>(out var euroPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var euroRel = euroPositionDB.RelativePosition;
        // A save from before the band: Earth HQ at its data's 43.6 N.
        var hq = onEarth.Single(c => c.GetOwnersName() == "Earth HQ");
        if (!hq.TryGetDataBlob<ColonyInfoDB>(out var hqColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        hqColonyInfoDB.SiteLatitudeDeg = 43.6;
        if (!hq.TryGetDataBlob<PositionDB>(out var hqPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        hqPositionDB.RelativePosition = ColonySites.Up(43.6, 1.4) * radius;

        var loaded = Game.Load(Game.Save(created.Game));

        var system = loaded.Systems.First(s => s.ID == created.System.ID);
        Assert.That(system.TryGetEntityById(euro.Id, out var euroAgain), Is.True);
        if (!euroAgain.TryGetDataBlob<ColonyInfoDB>(out var euroAgainColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        Assert.That(euroAgainColonyInfoDB.SiteLatitudeDeg, Is.EqualTo(ColonySites.MaxLatitudeDeg));
        if (!euroAgain.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB2)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        Assert.That(colonyInfoDB2.SiteLongitudeDeg, Is.EqualTo(8.7));
        if (!euroAgain.TryGetDataBlob<PositionDB>(out var euroAgainPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That((euroAgainPositionDB.RelativePosition - euroRel).Length(), Is.LessThan(1e-3));
        Assert.That(system.TryGetEntityById(hq.Id, out var hqAgain), Is.True);
        if (!hqAgain.TryGetDataBlob<ColonyInfoDB>(out var hqAgainColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        Assert.That(hqAgainColonyInfoDB.SiteLatitudeDeg, Is.EqualTo(ColonySites.MaxLatitudeDeg), "brought into the band on load");
        if (!hqAgain.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB3)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        Assert.That(colonyInfoDB3.SiteLongitudeDeg, Is.EqualTo(1.4));
        if (!hqAgain.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB4)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var hqSite = ColonySites.UpAt(colonyInfoDB4.PlanetEntity, ColonySites.MaxLatitudeDeg, 1.4, hqAgain.StarSysDateTime) * radius;
        if (!hqAgain.TryGetDataBlob<PositionDB>(out var hqAgainPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That((hqAgainPositionDB.RelativePosition - hqSite).Length(), Is.LessThan(1e-3), "and its position with it");
        Assert.That(system.TryGetEntityById(old.Id, out var oldAgain), Is.True);
        if (!oldAgain.TryGetDataBlob<ColonyInfoDB>(out var oldAgainColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        Assert.That(oldAgainColonyInfoDB.SiteLatitudeDeg, Is.Null);
        if (!oldAgain.TryGetDataBlob<PositionDB>(out var oldAgainPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That((oldAgainPositionDB.RelativePosition - new Vector3(radius, 0, 0)).Length(), Is.LessThan(1e-3));
        var patch = ColonySurfacePatch.Of(oldAgain);
        Assert.That(patch.LatitudeDeg, Is.EqualTo(0).Within(1e-9));
        Assert.That(patch.LongitudeDeg, Is.EqualTo(0).Within(1e-9));
        var doom = system.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single();
        Assert.That(doom.ImpactLatitudeDeg, Is.EqualTo(ColonySites.MaxLatitudeDeg));
        Assert.That(doom.ImpactLongitudeDeg, Is.EqualTo(-5.0));
    }

    /// <summary>
    /// Ellie lands where the scenario says: each colony's distance is the great circle from there to its own site; the close ones
    /// take direct losses, the far ones none, and the famine takes a share of who is left (no one counted twice).
    /// </summary>
    [Test]
    public void Ellie_StrikesEachColonyAtItsOwnDistance()
    {
        var created = DoomScenario();
        if (!created.Body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double radius = massVolumeDB.RadiusInM;
        var rock = created.System.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single().OwningEntity!;
        var onEarth = ColoniesOn(created.System, created.Body);

        var o = DoomAsteroidStrike.Run(rock)!;

        // The scenario's site as Earth has turned at the impact (map-zoom item 9).
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        var impact = ColonySites.UpAt(created.Body, ColonySites.MaxLatitudeDeg, -5.0, doomsdayAsteroidDB.PredictedImpactDate);
        Assert.That(o.ImpactUp.X, Is.EqualTo(impact.X).Within(1e-12));
        Assert.That(o.ImpactUp.Z, Is.EqualTo(impact.Z).Within(1e-12));
        foreach (var c in o.Colonies)
        {
            var info = onEarth.Single(x => x.Id == c.ColonyId).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB));
            double expected = SurfaceDistanceM(ColonySites.MaxLatitudeDeg, -5.0, info.SiteLatitudeDeg!.Value, info.SiteLongitudeDeg!.Value, radius);
            Assert.That(c.DistanceM, Is.EqualTo(expected).Within(1), c.Name);
            Assert.That(c.KilledFamine, Is.EqualTo((long)Math.Round((c.PeopleBefore - c.KilledDirect) * o.Aftermath.FamineDeathShare)).Within(1), c.Name);
        }
        var hq = o.Colonies.Single(c => c.Name == "Earth HQ");
        var far = o.Colonies.Single(c => c.Name == "Sino-Pacific Coalition");
        Assert.That(hq.DistanceM, Is.EqualTo(669e3).Within(2e3), "532 km before the latitude band");
        Assert.That(hq.KilledDirect, Is.GreaterThan(0), "the HQ, 670 km out, takes direct losses");
        Assert.That(hq.InstallationsDestroyed, Is.GreaterThan(0));
        Assert.That(far.KilledDirect, Is.EqualTo(0), "the far side takes none");
        Assert.That(far.InstallationsDestroyed, Is.EqualTo(0));
        Assert.That(o.SurvivorShare, Is.InRange(0.01, 0.10), "Ellie leaves 1-10 % of Earth's people");

        foreach (var c in o.Colonies)
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"| {c.Name} | {c.DistanceM / 1000:N0} km | {c.InstallationsDestroyed} of {c.Installations} ({c.InstallationsDamaged} damaged) | {c.PeopleBefore:N0} | {c.KilledDirect:N0} | {c.KilledFamine:N0} | {c.PeopleAfter:N0} |"));
        TestContext.Out.WriteLine(FormattableString.Invariant(
            $"| Earth | | {o.Colonies.Sum(c => c.InstallationsDestroyed)} of {o.Colonies.Sum(c => c.Installations)} | {o.PeopleBefore:N0} | {o.KilledDirect:N0} | {o.KilledFamine:N0} | {o.PeopleAfter:N0} ({o.SurvivorShare:P2}) |"));
    }
}
