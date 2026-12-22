using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Comms;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Salvage;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.Salvage;

/// <summary>
/// The doom asteroid's buried alien guidance core: nothing marks it until a survey of the rock finds it; then it is a dig site
/// whose alien warp drive and jump drive a ship with a salvage module alongside the rock cuts out, and studying one teaches the
/// faction to build that drive, ahead of its research. A core destroyed by weapons leaves nothing to cut out.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DoomCoreSalvageTests : SalvageTestBase
{
    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    Entity Sun => _sol.GetAllEntitiesWithDataBlob<StarInfoDB>().OrderBy(s => s.Id).First();

    Entity Salvor(Entity owner, string name, Entity? alongside = null)
    {
        Entity ship;
        if (alongside == null)
            ship = NewShip(owner, name, 100);
        else
        {
            // On the rock's own orbit, 2 km ahead of it: alongside, as a ship that matched it would be.
            var rockOrbit = alongside.GetDataBlob<OrbitDB>();
            var at = OrbitMath.GetPosition(rockOrbit, Now);
            var velocity = OrbitMath.InstantaneousOrbitalVelocityVector_m(rockOrbit, Now);
            var orbit = OrbitDB.FromVector(Sun, _design.MassPerUnit, Sun.GetDataBlob<MassVolumeDB>().MassDry,
                at + Vector3.Normalise(velocity) * 2000, velocity, Now);
            ship = ShipFactory.CreateShip(_design, owner, orbit, Sun, name);
        }
        ship.AddComponent(new ComponentInstance(DesignFrom(owner, "salvage-module", "Salvage " + name)));
        AddHold(ship, 200_000);
        return ship;
    }

    [Test]
    public void SurveyingTheRock_RevealsTheCore_AndASalvorAlongside_CutsOutItsDrives_ThatStudyingTeachesUsToBuild()
    {
        var rock = DoomAsteroidBeltSightingTests.SolStartRock(_sol, _earth, 10);
        Assert.That(Artefacts.FoundSite(rock, _faction.Id), Is.Null, "nothing marks the core before a survey");
        Assert.That(rock.HasDataBlob<ArtefactDB>(), Is.False);

        // The geo survey's hook (GeoSurveyProcessor) finds it.
        var surveyor = NewShip(_faction, "Surveyor");
        Assert.That(DoomAsteroidScan.Scan(rock, _faction.Id, Now, surveyor), Is.True);
        var site = Artefacts.FoundSite(rock, _faction.Id);
        Assert.That(site, Is.Not.Null);
        Assert.That(site!.Parts.Select(p => p.TemplateID), Is.EquivalentTo(DoomAsteroidScan.CoreTemplates));
        Assert.That(site.Parts.All(p => p.Name.StartsWith(DoomAsteroidScan.CorePartPrefix)), Is.True);
        Assert.That(site.Parts.All(p => ReverseEngineering.IsForeign(_info, p)), Is.True, "alien designs, foreign to us");
        var report = FactionComms.Of(_faction).Messages.Single(m => m.DedupeKey == $"doom-alien-tech:{rock.Id}");
        Assert.That(report.Body, Does.Contain("salvage module"), "the captain says it can be cut out");
        Assert.That(DoomAsteroidScan.Scan(rock, _faction.Id, Now, surveyor), Is.False, "found once");

        // A ship far off cannot dig; one alongside the rock can.
        Assert.That(Artefacts.RecoverRefusal(Salvor(_faction, "Homebound"), rock), Is.EqualTo(Artefacts.NotInOrbit));
        var salvor = Salvor(_faction, "Cutter", rock);
        Assert.That(Artefacts.RecoverRefusal(salvor, rock), Is.Null);
        var view = new Pulsar4X.Engine.Api.GameProjector(_game).ProjectEntity(salvor, _faction.Id).GetView<Pulsar4X.Api.ArtefactSiteView>();
        Assert.That(view, Is.Not.Null, "the ship's panel offers the dig from alongside the rock");
        Assert.That(view!.BodyId, Is.EqualTo(rock.Id));
        Assert.That(view.PartsLeft, Is.EqualTo(DoomAsteroidScan.CoreTemplates.Length));
        Assert.That(view.Refusal, Is.Null);
        Assert.That(SalvageOrder.Give(_game, _faction.Id, salvor, SalvageOrder.Kinds.RecoverArtefact, rock.Id), Is.Null);

        var designs = site.Parts.ToList();
        for (int day = 0; day < 2000 && salvor.HasDataBlob<SalvageJobDB>(); day++)
            SalvageOps.Work(salvor, 1);
        Assert.That(site.Parts, Is.Empty, "both drives cut out");
        var hold = salvor.GetDataBlob<CargoStorageDB>();
        var dug = hold.TypeStores.Values.SelectMany(t => t.Cargoables.Values).OfType<ComponentInstance>()
            .Where(c => designs.Contains(c.Design)).ToList();
        Assert.That(dug.Select(c => c.Design).Distinct(), Is.EquivalentTo(designs));

        var warp = dug.First(c => c.Design.TemplateID == "alcubierre-warp-drive");
        Assert.That(ReverseEngineering.Study(salvor, warp), Is.True);
        Assert.That(_info.ComponentDesigns.ContainsKey(warp.Design.UniqueID), Is.True, "we can build the alien warp drive now");
        Assert.That(_info.IndustryDesigns.ContainsKey(warp.Design.UniqueID), Is.True);
    }

    [Test]
    public void ACoreDestroyedByWeapons_LeavesNothingToCutOut()
    {
        var rock = DoomAsteroidBeltSightingTests.SolStartRock(_sol, _earth, 10);
        rock.GetDataBlob<DoomsdayAsteroidDB>().AlienCoreDestroyed = true;
        Assert.That(DoomAsteroidScan.Scan(rock, _faction.Id, Now), Is.True, "the survey still finds its remains");
        Assert.That(Artefacts.FoundSite(rock, _faction.Id), Is.Null, "nothing to dig");
        Assert.That(FactionComms.Of(_faction).Messages.Single(m => m.DedupeKey == $"doom-alien-tech:{rock.Id}").Body,
            Does.Not.Contain("salvage module"));
    }

    [Test]
    public void ACoreRevealedThenDestroyed_StopsTheDig()
    {
        var rock = DoomAsteroidBeltSightingTests.SolStartRock(_sol, _earth, 10);
        DoomAsteroidScan.Scan(rock, _faction.Id, Now);
        var salvor = Salvor(_faction, "Late Cutter", rock);
        Assert.That(Artefacts.StartRecovery(salvor, rock), Is.Null);
        rock.GetDataBlob<DoomsdayAsteroidDB>().AlienCoreDestroyed = true;
        SalvageOps.Work(salvor, 1);
        Assert.That(salvor.HasDataBlob<SalvageJobDB>(), Is.False, "the job ends");
        Assert.That(Artefacts.RecoverRefusal(salvor, rock), Is.EqualTo(Artefacts.CoreDestroyed));
    }
}
