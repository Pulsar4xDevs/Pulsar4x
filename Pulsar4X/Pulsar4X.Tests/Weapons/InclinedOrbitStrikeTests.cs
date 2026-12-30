using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons;

/// <summary>
/// Strike follow-ups 2, item 6: colonies are founded within ±20° of the equator (<see cref="ColonySites.MaxLatitudeDeg"/>), but nothing
/// in the strike rules looks at latitude or inclination. A ship in an inclined orbit that passes over a colony at 45° N sees it and may
/// strike it; from an equatorial orbit the same colony is below the horizon. And how far from the equator an equatorial orbit sees.
/// </summary>
[TestFixture]
public class InclinedOrbitStrikeTests
{
    [Test]
    public void AnInclinedOrbit_SeesAndTargetsAColonyAt45North_AnEquatorialOneDoesNot()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.OrbitalStrikeQA", 12345).Game;
        var colony = OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
        var frigate = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.UniqueID == OrbitalStrikeQaStart.ShipDesignId);
        var faction = game.Factions[frigate.FactionOwnerID];
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var body = colonyInfoDB.PlanetEntity;
        if (!body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        if (!body.TryGetDataBlob<MassVolumeDB>(out var bodyMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double radius = massVolumeDB.RadiusInM, bodyMass = bodyMassVolumeDB.MassDry;
        double mu = GeneralMath.StandardGravitationalParameter(bodyMass);

        // How far from the equator an equatorial orbit sees the ground: the horizon's reach, arccos(R / (R + h)). An orbit inclined by i
        // sees up to i more.
        foreach (double km in new[] { 400.0, 1000, 2000 })
        {
            double reach = Math.Acos(radius / (radius + km * 1000)) * 180 / Math.PI;
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"{km:0} km up (radius {radius / 1000:0} km): sees to {reach:0.0} deg of latitude; strikes allowed below {GroundStrike.MaxStrikeAltitudeM(body) / 1000:0} km: {km * 1000 <= GroundStrike.MaxStrikeAltitudeM(body)}"));
        }

        // The colony moved to 45 N (past the band; the game founds none there, but nothing stops one being there). Latitudes are the
        // body's own, about its tilted pole (ColonySites.UpAt), as the strike and the missile's plan see the site: in the system's plane
        // Earth's 23.4 deg tilt would leave the "equatorial" orbit inclined to its equator, and the site within reach at some hours.
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        double longitude = info.SiteLongitudeDeg ?? 0;
        info.SiteLatitudeDeg = 45;
        if (!colony.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var now = body.StarSysDateTime;
        positionDB.RelativePosition = ColonySites.UpAt(body, 45, longitude, now) * radius;
        var pole = BodyOrientation.Pole(body);

        Entity Ship(string name, double inclinationDeg)
        {
            // 637 km up, 12 deg of longitude west of the colony, heading east on an orbit inclined so its highest point is the colony's
            // latitude (inclined) or along the equator (equatorial).
            double lat = inclinationDeg > 0 ? 45 : 0;
            var up = ColonySites.UpAt(body, lat, longitude - 12, now);
            var east = Vector3.Normalise(Vector3.Cross(pole, up));
            var position = up * (radius + 637_000);
            var velocity = east * Math.Sqrt(mu / position.Length());
            if (!frigate.TryGetDataBlob<ShipInfoDB>(out var frigateShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            var orbit = OrbitDB.FromVector(body, frigateShipInfoDB.Design.MassPerUnit, bodyMass, position, velocity, body.StarSysDateTime);
            double toEquator = Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalise(Vector3.Cross(position, velocity)), pole), -1, 1)) * 180 / Math.PI;
            TestContext.Out.WriteLine(FormattableString.Invariant($"{name}: inclination to the body's equator {toEquator:0.0} deg"));
            if (!frigate.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB2)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            return ShipFactory.CreateShip(shipInfoDB2.Design, faction, orbit, body, name);
        }
        var inclined = Ship("Inclined", 45);
        var equatorial = Ship("Equatorial", 0);

        Assert.That(GroundStrike.TryGetGeometry(inclined, colony, out var g, out var block), Is.True, $"the inclined ship over it may strike ({block})");
        Assert.That(GroundStrike.InSightOf(inclined, colony), Is.True);
        Assert.That(GroundStrike.TryGetGeometry(equatorial, colony, out _, out var low), Is.False);
        Assert.That(low, Is.EqualTo(GroundStrike.StrikeBlock.BelowHorizon), "45 N is past the equatorial orbit's horizon (24.6 deg at 637 km)");

        // A ground attack missile from the inclined ship has a plan onto it.
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var ga = factionInfoDB.MissileDesigns[OrbitalStrikeQaStart.GroundAttackMissileId];
        var plan = GroundAttackGuidance.PlanFor(inclined, colony, ga, 15);
        TestContext.Out.WriteLine(plan is { } p ? FormattableString.Invariant($"ground attack plan from the inclined ship: coast {p.CoastS / 60:0} min, burn {p.DeltaV.Length():0} m/s, strike in {p.StrikeInS / 60:0} min, miss {p.Fall.MissM:0} m") : "no plan");
        Assert.That(plan, Is.Not.Null);
        Assert.That(GroundAttackGuidance.PlanFor(equatorial, colony, ga, 15), Is.Null, "from the equator the site is beyond its reach across its path");
    }
}
