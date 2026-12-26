using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Names;
using Pulsar4X.Salvage;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.Salvage;

/// <summary>
/// ADA-354: rare precursor ruins found by a finished crust survey of a planet or moon, dug out by a ship with a salvage module in
/// orbit, their parts studied to build that one design (ADA-350).
/// </summary>
[TestFixture]
[NonParallelizable]
public class ArtefactTests : SalvageTestBase
{
    /// <summary>A Random whose NextDouble is fixed, so a test picks whether the roll finds ruins.</summary>
    sealed class FixedRoll : Random
    {
        readonly double _roll;
        public FixedRoll(double roll) : base(7) => _roll = roll;
        public override double NextDouble() => _roll;
    }

    Entity Salvor(Entity owner, string name)
    {
        var ship = NewShip(owner, name, 100);
        ship.AddComponent(new ComponentInstance(DesignFrom(owner, "salvage-module", "Salvage " + name)));
        AddHold(ship, 20_000);
        return ship;
    }

    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    [Test]
    public void TheRoll_IsRare_AndTheRuinsHoldPrecursorParts_ForeignToEveryFaction()
    {
        var mars = NameLookup.GetFirstEntityWithName(_sol, "Mars");
        Assert.That(Artefacts.Roll(mars, new FixedRoll(Artefacts.Chance + 0.01)).Site, Is.Null, "above the chance: nothing");
        Assert.That(mars.HasDataBlob<ArtefactDB>(), Is.True, "the roll is kept: a body is rolled once");

        var site = Artefacts.MakeSite(mars, new Random(3));
        Assert.That(site, Is.Not.Null);
        Assert.That(site!.Parts.Count, Is.InRange(Artefacts.MinParts, Artefacts.MaxParts));
        foreach (var part in site.Parts)
        {
            Assert.That(part.Name, Does.StartWith("Precursor "));
            Assert.That(Pulsar4X.Industry.ShipRefitJob.IsShipPart(part), Is.True, part.Name);
            Assert.That(ReverseEngineering.IsForeign(_info, part), Is.True, part.Name);
        }
    }

    [Test]
    public void AFinishedCrustSurvey_FindsTheRuins_ForTheSurveyingFactionOnly()
    {
        var rival = Rival();
        var luna = NameLookup.GetFirstEntityWithName(_sol, "Luna");
        Artefacts.OnCrustSurveyed(luna, _faction.Id, GeoSurveyLevels.CrustLevel - 1, Now);
        Assert.That(luna.HasDataBlob<ArtefactDB>(), Is.False, "a recon survey rolls nothing");

        var db = Artefacts.Roll(luna, new FixedRoll(0));
        Assert.That(db.Site, Is.Not.Null, "under the chance: ruins");
        Assert.That(Artefacts.FoundSite(luna, _faction.Id), Is.Null, "nobody has found them yet");

        Artefacts.OnCrustSurveyed(luna, _faction.Id, GeoSurveyLevels.CrustLevel, Now);
        Assert.That(Artefacts.FoundSite(luna, _faction.Id), Is.SameAs(db.Site));
        Assert.That(Artefacts.FoundSite(luna, rival.Id), Is.Null, "the rival has not surveyed Luna's crust");
        if (!luna.TryGetDataBlob<ArtefactDB>(out var artefactDB)) throw new KeyNotFoundException(nameof(ArtefactDB));
        Assert.That(artefactDB, Is.SameAs(db), "not rolled again");

        var gasGiant = NameLookup.GetFirstEntityWithName(_sol, "Jupiter");
        Artefacts.OnCrustSurveyed(gasGiant, _faction.Id, GeoSurveyLevels.CrustLevel, Now);
        Assert.That(gasGiant.HasDataBlob<ArtefactDB>(), Is.False, "a giant has no crust to hold ruins");
    }

    [Test]
    public void ASalvageShipInOrbit_DigsTheRuinsOut_AndStudyingAPart_UnlocksThatDesignOnly()
    {
        var db = Artefacts.Roll(_earth, new FixedRoll(0));
        var site = db.Site!;
        var designs = site.Parts.ToList();
        Artefacts.OnCrustSurveyed(_earth, _faction.Id, GeoSurveyLevels.CrustLevel, Now);

        var rival = Rival();
        Assert.That(Artefacts.RecoverRefusal(Salvor(rival, "Rival"), _earth), Is.EqualTo(Artefacts.NoneFound), "the rival found nothing");
        Assert.That(Artefacts.RecoverRefusal(NewShip(_faction, "Plain"), _earth), Is.EqualTo(SalvageOps.NoSalvageModule));

        var ship = Salvor(_faction, "Digger");
        Assert.That(SalvageOrder.Give(_game, _faction.Id, ship, SalvageOrder.Kinds.RecoverArtefact, _earth.Id), Is.Null);
        if (!ship.TryGetDataBlob<SalvageJobDB>(out var salvageJobDB)) throw new KeyNotFoundException(nameof(SalvageJobDB));
        Assert.That(salvageJobDB.Artefact, Is.True);

        for (int day = 0; day < 1000 && ship.HasDataBlob<SalvageJobDB>(); day++)
            SalvageOps.Work(ship, 1);
        Assert.That(ship.HasDataBlob<SalvageJobDB>(), Is.False, "the job ends when the ruins are dug out");
        Assert.That(site.Parts, Is.Empty);
        Assert.That(Artefacts.RecoverRefusal(ship, _earth), Is.EqualTo(Artefacts.NothingLeft));

        if (!ship.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var dug = hold.TypeStores.Values.SelectMany(t => t.Cargoables.Values).OfType<ComponentInstance>()
            .Where(c => designs.Contains(c.Design)).ToList();
        Assert.That(dug.Select(c => c.Design).Distinct(), Is.EquivalentTo(designs.Distinct()), "every precursor part is in the hold");

        var part = dug[0];
        Assert.That(ReverseEngineering.Study(ship, part), Is.True);
        Assert.That(_info.ComponentDesigns.ContainsKey(part.Design.UniqueID), Is.True, "studied: the faction can build that design");
        foreach (var other in designs.Where(d => d.UniqueID != part.Design.UniqueID))
            Assert.That(_info.ComponentDesigns.ContainsKey(other.UniqueID), Is.False, "only the studied one");
    }

    [Test]
    public void InTheSolStart_NoBodyIsMarkedBeforeASurvey_AndCrustSurveysFindRuinsOnlyRarely()
    {
        var bodies = _sol.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
            .Where(b => (b.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB) ? systemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).BodyType is BodyType.Terrestrial or BodyType.DwarfPlanet or BodyType.Moon)
            .OrderBy(b => b.Id).ToList();
        Assert.That(bodies.Count, Is.GreaterThan(20));
        Assert.That(bodies.Any(b => b.HasDataBlob<ArtefactDB>()), Is.False, "nothing is rolled or marked before a crust survey");

        foreach (var body in bodies)
            Artefacts.OnCrustSurveyed(body, _faction.Id, GeoSurveyLevels.CrustLevel, Now);
        var found = bodies.Where(b => Artefacts.FoundSite(b, _faction.Id) != null).ToList();
        TestContext.Out.WriteLine($"{found.Count} of {bodies.Count} crust-surveyed bodies hold ruins: {string.Join(", ", found.Select(b => (b.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(Pulsar4X.Names.NameDB))).DefaultName))}");
        Assert.That(found.Count, Is.LessThanOrEqualTo(bodies.Count / 5), "rare, not clutter");
        Assert.That(bodies.All(b => b.HasDataBlob<ArtefactDB>()), Is.True, "each surveyed body is rolled once");
    }

    [Test]
    public void FindingRuins_TheSurveyingCaptainReportsIt_OnOfficerComms_Once()
    {
        var luna = NameLookup.GetFirstEntityWithName(_sol, "Luna");
        Artefacts.Roll(luna, new FixedRoll(0));
        var surveyor = NewShip(_faction, "Surveyor");
        Artefacts.OnCrustSurveyed(luna, _faction.Id, GeoSurveyLevels.CrustLevel, Now, surveyor);
        Artefacts.OnCrustSurveyed(luna, _faction.Id, GeoSurveyLevels.CrustLevel, Now, surveyor);
        var report = FactionComms.Of(_faction).Messages.Where(m => m.DedupeKey == $"ruins:{luna.Id}").ToList();
        Assert.That(report.Count, Is.EqualTo(1), "once");
        Assert.That(report[0].Category, Is.EqualTo(CommsCategory.Discovery));
        Assert.That(report[0].Body, Does.Contain("salvage module").And.Contain(Artefacts.FoundSite(luna, _faction.Id)!.Name));
        Assert.That(report[0].FocusEntityId, Is.EqualTo(luna.Id));
    }

    [Test]
    public void RuinsFoundByAColonySurveyStation_TheAdministratorReportsThem()
    {
        var mars = NameLookup.GetFirstEntityWithName(_sol, "Mars");
        Artefacts.Roll(mars, new FixedRoll(0));
        var colony = _info.Colonies.First(c => c.IsValid);
        Artefacts.OnCrustSurveyed(mars, _faction.Id, GeoSurveyLevels.CrustLevel, Now, colony);
        var report = FactionComms.Of(_faction).Messages.Single(m => m.DedupeKey == $"ruins:{mars.Id}");
        Assert.That(report.SpeakerRole, Is.EqualTo(CommsSpeakerRole.Administrator));
        Assert.That(report.Category, Is.EqualTo(CommsCategory.Discovery));
    }

    [Test]
    public void AShipOrbitingAnotherBody_CannotDig()
    {
        var luna = NameLookup.GetFirstEntityWithName(_sol, "Luna");
        Artefacts.Roll(luna, new FixedRoll(0));
        Artefacts.OnCrustSurveyed(luna, _faction.Id, GeoSurveyLevels.CrustLevel, Now);
        Assert.That(Artefacts.RecoverRefusal(Salvor(_faction, "Earthbound"), luna), Is.EqualTo(Artefacts.NotInOrbit));
    }

    [Test]
    public void TheRuins_SurviveSaveAndLoad()
    {
        var mars = NameLookup.GetFirstEntityWithName(_sol, "Mars");
        var site = Artefacts.Roll(mars, new FixedRoll(0)).Site!;
        Artefacts.OnCrustSurveyed(mars, _faction.Id, GeoSurveyLevels.CrustLevel, Now);
        string path = Path.Combine(Path.GetTempPath(), "ruins-" + Guid.NewGuid().ToString("N") + ".sav");
        try
        {
            Game.SaveToFile(_game, path);
            var loaded = Game.LoadFromFile(path);
            var back = (NameLookup.GetFirstEntityWithName(loaded.Systems.Single(s => s.ID == "system-sol"), "Mars").TryGetDataBlob<ArtefactDB>(out var artefactDB) ? artefactDB : throw new KeyNotFoundException(nameof(ArtefactDB))).Site!;
            Assert.That(back.Name, Is.EqualTo(site.Name));
            Assert.That(back.Parts.Select(p => p.UniqueID), Is.EqualTo(site.Parts.Select(p => p.UniqueID)));
            Assert.That(back.FoundBy, Is.EquivalentTo(new[] { _faction.Id }));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}
