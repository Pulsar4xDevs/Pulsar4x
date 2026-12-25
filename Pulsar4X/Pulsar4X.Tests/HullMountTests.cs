using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Hulls;

namespace Pulsar4X.Tests;

/// <summary>Ships and stations built on hull mounts (docs/plans/hull-mounts.md): the joints, the designs made from them, and the model of each.</summary>
[TestFixture]
public partial class HullMountTests
{
    Game _game = null!;
    Entity _faction = null!;
    FactionInfoDB _info = null!;
    ModDataStore _data = null!;

    [OneTimeSetUp]
    public void NewGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        _game = created.Game;
        _faction = created.Faction;
        _info = created.Faction.Blob<FactionInfoDB>();
        _data = created.Game.StartingGameData;
    }

    ComponentDesign Part(string id) => _info.ComponentDesigns[id];
    ComponentDesign Ring => Part("default-design-hull-ring-4");
    ComponentDesign Tank => Part("default-design-fuel-tank-1500");
    ComponentDesign Hold => Part("default-design-cargo-hold-1t");
    ComponentDesign Engine => Part("default-design-raptor");

    /// <summary>A mount of a template the start has not researched, at its default size.</summary>
    ComponentDesign Mount(string template)
    {
        if (_info.ComponentDesigns.Values.FirstOrDefault(d => d.TemplateID == template) is { } made)
            return made;
        _info.Data.Unlock(template);
        return Pulsar4X.Engine.Factories.ComponentDesignFromJson.Create(_faction, _info.Data, new Pulsar4X.Blueprints.ComponentDesignBlueprint { UniqueID = "test-" + template, Name = template, TemplateId = template });
    }

    HullAssembly Built(ShipHullSpec spec, params ComponentDesign[] parts)
    {
        var assembly = HullAssembly.Build(spec, id => parts.FirstOrDefault(p => p.UniqueID == id), _data, out var error);
        Assert.That(assembly, Is.Not.Null, error);
        return assembly!;
    }

    static ShipHullNode Root(int id, ComponentDesign d) => new(id, d.UniqueID) { Loose = HullPose.Identity.ToSpec() };

    static ShipHullNode On(int id, ComponentDesign d, string point, int parent, string parentPoint, double roll = 0)
        => new(id, d.UniqueID) { ParentId = parent, ParentPoint = parentPoint, Point = point, RollDeg = roll };

    static void Near(Vec3d actual, Vec3d wanted, string what = "") => Assert.That((actual - wanted).Length, Is.LessThan(1e-6), $"{what}: {actual} is not {wanted}");

    static List<(ComponentDesign design, int count)> Counted(ShipHullSpec spec, params ComponentDesign[] parts)
        => spec.Nodes.GroupBy(n => n.ComponentDesignId).Select(g => (parts.First(p => p.UniqueID == g.Key), g.Count())).ToList();

    ShipDesign Design(ShipHullSpec spec, float armour, bool station, params ComponentDesign[] parts)
    {
        var armor = _info.Data.Armor["aluminium-armor"];
        var design = new ShipDesign(_info, "Hull " + Guid.NewGuid().ToString("N"), Counted(spec, parts), (armor, armour), station: station) { Hull = spec, Layout = null };
        design.Initialise(_info);
        return design;
    }

    ShipHullSpec Line() => HullEdits.Stack(new[] { Engine, Tank, Hold }, (_, _) => Ring, _data);

    [Test]
    public void ARing_StacksPartsInALine_EachTouchingTheNext()
    {
        var ship = Built(Line(), Ring, Tank, Hold, Engine);
        Assert.That(ship.Parts.Select(p => p.Design.Name), Is.EqualTo(new[] { Engine.Name, Ring.Name, Tank.Name, Ring.Name, Hold.Name }));
        Assert.That(ship.Problems(), Is.Empty);
        Assert.That(ship.Warnings(), Is.Empty);
        for (int i = 0; i < ship.Parts.Count; i++)
        {
            Near(ship.Parts[i].Pose.Fore, Vec3d.Fore, "faces fore");
            Near(ship.Parts[i].Pose.Up, new Vec3d(0, 0, 1), "stands level");
            if (i > 0)
                Near(ship.Parts[i].Pose.Position, ship.Parts[i - 1].Pose.Position + Vec3d.Fore * ((ship.Parts[i].SizeM.X + ship.Parts[i - 1].SizeM.X) / 2), "end to end");
        }
    }

    [Test]
    public void EveryMount_HasItsPoints_OnItsFaces_AndTheyFaceOut()
    {
        foreach (var (template, count) in new[] { ("hull-ring", 2), ("hull-truss", 6), ("hull-cluster", 6), ("hull-hub", 6), ("hull-wheel", 8) })
        {
            var mount = Mount(template);
            var points = MountPoints.Of(mount, _data);
            var size = MountPoints.SizeOf(mount, _data);
            Assert.That(points, Has.Count.EqualTo(count), template);
            Assert.That(points.Select(p => p.Id).Distinct().Count(), Is.EqualTo(count), template);
            foreach (var p in points)
            {
                double reach = Math.Abs(p.Normal.X) * size.X / 2 + Math.Sqrt(1 - p.Normal.X * p.Normal.X) * size.Y / 2;
                Assert.That(p.Position.Dot(p.Normal), Is.EqualTo(reach).Within(1e-3), $"{template} {p.Id} is on the face it points out of");
                Assert.That(p.Up.Dot(p.Normal), Is.EqualTo(0).Within(1e-9));
            }
            Assert.That(HullMountModels.Of(mount, points), Is.Not.Empty);
        }
    }

    [Test]
    public void AHub_HoldsPartsOnAllSides_FacingOut()
    {
        var hub = Mount("hull-hub");
        var spec = new ShipHullSpec(new[] { Root(0, hub) }.Concat(MountPoints.Of(hub, _data).Select((p, i) => On(i + 1, Tank, "aft", 0, p.Id))).ToList());
        var ship = Built(spec, hub, Tank);
        foreach (var p in MountPoints.Of(hub, _data))
        {
            var tank = ship.Parts.Single(x => x.Node.ParentPoint == p.Id);
            Near(tank.Pose.Fore, p.Normal, p.Id);
            Near(tank.Pose.Position, p.Position + p.Normal * (tank.SizeM.X / 2), p.Id);
        }
    }

    /// <summary>A solid turned with its part fills the same space as the part turned: checked by its corners, for every quarter turn.</summary>
    [Test]
    public void ATurnedSolid_IsTheSolidTurned([Values(0, 90, 180, 270, 30)] double roll, [Values("fore", "port", "dorsal", "ventral")] string point)
    {
        var hub = Mount("hull-hub");
        var ship = Built(new ShipHullSpec(new[] { Root(0, hub), On(1, Hold, "aft", 0, point, roll) }), hub, Hold);
        var pose = ship.Parts[1].Pose;
        var box = new ZoneSolid3D(SolidForm.Column, new Vec3d(1, 2, 3), Vec3d.Fore, 8, 4, 2, 64);
        var moved = pose.Apply(box);
        var tris = new List<SolidMeshes.SolidTri>();
        SolidMeshes.Tessellate(new ReplaySolid3D(moved, 0, 1, null, false), 0, tris, new());
        var corners = new List<Vec3d>();
        foreach (int x in new[] { -4, 4 })
            foreach (int y in new[] { -2, 2 })
                foreach (int z in new[] { -1, 1 })
                    corners.Add(pose.Place(box.CenterM + new Vec3d(x, y, z)));
        var drawn = tris.SelectMany(t => new[] { t.A, t.B, t.C }).Select(v => new Vec3d(v.X, v.Y, v.Z)).ToList();
        Assert.That(drawn, Is.Not.Empty);
        foreach (var c in corners)
            Assert.That(drawn.Min(d => (d - c).Length), Is.LessThan(1e-3), $"corner {c}");
        foreach (var d in drawn)
        {
            var own = pose.Unturn(d - pose.Position) - box.CenterM;
            Assert.That(Math.Abs(own.X) < 4.001 && Math.Abs(own.Y) < 2.001 && Math.Abs(own.Z) < 1.001, Is.True, $"drawn {d}");
        }
    }

    [Test]
    public void Reroot_TurnsTheJointsRound_AndMovesNothing()
    {
        var hub = Mount("hull-hub");
        var spec = new ShipHullSpec(new[] { Root(0, Tank), On(1, hub, "aft", 0, "fore", 45), On(2, Hold, "aft", 1, "dorsal", 90), On(3, Ring, "aft", 2, "fore", 30), On(4, Tank, "aft", 1, "port") });
        var before = Built(spec, hub, Tank, Hold, Ring);
        foreach (int root in new[] { 3, 4, 2 })
        {
            var after = Built(HullEdits.Reroot(before, root), hub, Tank, Hold, Ring);
            Assert.That(after.Roots.Single().Id, Is.EqualTo(root));
            foreach (var p in before.Parts)
            {
                Near(after.Find(p.Id)!.Pose.Position, p.Pose.Position, $"root {root} part {p.Id}");
                Assert.That((after.Find(p.Id)!.Pose.Fore - p.Pose.Fore).Length, Is.LessThan(1e-5));
                Assert.That((after.Find(p.Id)!.Pose.Up - p.Pose.Up).Length, Is.LessThan(1e-5));
            }
        }
    }

    [Test]
    public void Remove_LeavesWhatItHeldWhereItWas_Loose()
    {
        var ship = Built(Line(), Ring, Tank, Hold, Engine);
        var after = Built(HullEdits.Remove(ship, 2), Ring, Tank, Hold, Engine);
        Assert.That(after.Roots.Count(), Is.EqualTo(2));
        Near(after.Find(4)!.Pose.Position, ship.Find(4)!.Pose.Position);
        Assert.That(after.Problems(), Has.Count.EqualTo(1));
    }

    [Test]
    public void BadHulls_AreRefused()
    {
        string? Error(params ShipHullNode[] nodes)
        {
            var parts = new[] { Ring, Tank, Hold, Engine };
            return HullAssembly.Build(new ShipHullSpec(nodes), id => parts.FirstOrDefault(p => p.UniqueID == id), _data, out var error) == null ? error : null;
        }
        Assert.That(Error(Root(0, Ring), On(1, Tank, "aft", 0, "fore")), Is.Null, "a good one");
        Assert.That(Error(Root(0, Tank), On(1, Hold, "aft", 0, "fore")), Does.Contain("without a hull mount"));
        Assert.That(Error(Root(0, Ring), On(1, Tank, "aft", 0, "port")), Does.Contain("no mount point"));
        Assert.That(Error(Root(0, Ring), On(1, Tank, "side", 0, "fore")), Does.Contain("no mount point"));
        Assert.That(Error(Root(0, Ring), On(1, Tank, "aft", 0, "fore"), On(2, Hold, "aft", 0, "fore")), Does.Contain("used twice"));
        Assert.That(Error(Root(0, Tank), On(1, Ring, "aft", 0, "fore"), On(2, Ring, "aft", 0, "fore")), Does.Contain("used twice"));
        Assert.That(Error(Root(0, Ring), Root(0, Tank)), Does.Contain("have the number"));
        Assert.That(Error(On(1, Ring, "aft", 2, "fore"), On(2, Tank, "aft", 1, "fore")), Does.Contain("circle"));
        Assert.That(Error(On(1, Ring, "aft", 9, "fore")), Does.Contain("not there"));
        Assert.That(Error(Root(0, Ring) with { Loose = new ShipHullPose(double.NaN, 0, 0) }), Does.Contain("finite"));
        Assert.That(Error(new ShipHullNode(0, "nothing")), Does.Contain("not in the design"));
        Assert.That(Error(Root(0, Ring), On(1, Engine, "aft", 0, "fore")), Does.Contain("no mount point"), "an engine's nozzle holds nothing");
    }

    [TestCase(0f, false)]
    [TestCase(5f, false)]
    [TestCase(5f, true)]
    public void ADesign_TakesItsLayoutSceneAndModel_FromItsHull(float armour, bool station)
    {
        var hub = Mount("hull-hub");
        var spec = station
            ? new ShipHullSpec(new[] { Root(0, hub), On(1, Tank, "aft", 0, "dorsal"), On(2, Hold, "aft", 0, "port"), On(3, Ring, "aft", 2, "fore"), On(4, Hold, "aft", 3, "fore") })
            : Line();
        var parts = new[] { hub, Tank, Hold, Ring, Engine };
        var design = Design(spec, armour, station, parts);
        var assembly = Built(spec, parts);
        var (min, max) = assembly.Bounds();
        var middle = (min + max) * 0.5;

        Assert.That(design.Layout!.StyleId, Is.EqualTo(HullAssembly.LayoutStyleId));
        Assert.That(design.Layout.Slots, Has.Count.EqualTo(spec.Nodes.Count));
        foreach (var p in assembly.Parts)
        {
            var slot = design.Layout.Find(p.SlotId)!;
            Near(HullPose.Of(slot.Pose).Position, p.Pose.Position - middle, p.SlotId);
        }
        Assert.That(design.SupportMassKg, Is.EqualTo(0), "the mounts hold it together");
        Assert.That(design.MassPerUnit, Is.GreaterThan(0));

        // The damage scene: each part's solids inside the box where it stands.
        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        Assert.That(scene.Geometry3D!.Plates.Count > 0, Is.EqualTo(armour > 0));
        foreach (var p in assembly.Parts)
        {
            var volumes = scene.Geometry3D.Modules.Where(v => v.SlotId == p.SlotId).ToList();
            Assert.That(volumes, Is.Not.Empty, p.SlotId);
            foreach (var v in volumes)
            {
                Assert.That(v.Solid?.Form, Is.Not.EqualTo(SolidForm.Torus), "no damage engine takes a torus");
                var off = v.CenterM - (p.Pose.Position - middle);
                foreach (var (o, h, b) in new[] { (off.X, v.HalfExtentsM.X, p.HalfBox.X), (off.Y, v.HalfExtentsM.Y, p.HalfBox.Y), (off.Z, v.HalfExtentsM.Z, p.HalfBox.Z) })
                    Assert.That(Math.Abs(o) + h, Is.LessThanOrEqualTo(b * 1.02 + 0.02), $"{p.Design.Name} {v.ZoneId}");
            }
        }

        var model = ShipMapModels.Of(design, _data)!;
        foreach (var mesh in new[] { model.Coarse, model.Fine })
        {
            Assert.That(mesh.TriangleCount, Is.GreaterThan(0));
            Assert.That(mesh.Points.All(float.IsFinite), Is.True);
            var xs = Enumerable.Range(0, mesh.Points.Length / 3).Select(i => mesh.Points[3 * i]).ToList();
            Assert.That(xs.Max() - xs.Min(), Is.EqualTo(max.X - min.X).Within(0.05 * (max.X - min.X)), "as long as it was built");
        }
        Assert.That(model.Nozzles.Count, Is.EqualTo(station ? 0 : 1));
    }

    [Test]
    public void EveryStockShip_CanBeStacked_AndStaysOnePiece()
    {
        var rings = _info.ComponentDesigns.Values.Where(d => d.TemplateID == "hull-ring").ToList();
        foreach (var stock in _info.ShipDesigns.Values.Where(d => d.Hull == null).ToList())
        {
            var line = stock.Components.SelectMany(c => Enumerable.Repeat(c.design, c.count)).ToList();
            var spec = HullEdits.Stack(line, (a, b) => HullEdits.RingFor(a, b, rings, _data), _data);
            int thrusters = line.Count(MountPoints.IsThruster);
            Assert.That(spec.Nodes.Count(n => rings.All(r => r.UniqueID != n.ComponentDesignId)), Is.EqualTo(line.Count - Math.Max(0, thrusters - 1)), stock.Name);
            var ship = Built(spec, line.Concat(rings).ToArray());
            Assert.That(ship.Problems(), Is.Empty, stock.Name);
            Assert.That(ship.Warnings(), Is.Empty, stock.Name);
            TestContext.WriteLine($"{stock.Name}: {string.Join(" | ", ship.Parts.Select(p => $"{p.Design.Name} {p.SizeM.X:0.0}x{p.SizeM.Y:0.0}x{p.SizeM.Z:0.0}"))}");
        }
    }

    [Test]
    public void AChangedPartsList_TakesItsHullWithIt()
    {
        var design = Design(Line(), 5, false, Ring, Tank, Hold, Engine);
        design.Components = new() { (Engine, 1), (Tank, 1), (Ring, 3), (Hold, 2) };
        design.Recalculate(_info);
        var ship = HullAssembly.Of(design, _data)!;
        Assert.That(ship, Is.Not.Null);
        Assert.That(ship.Parts, Has.Count.EqualTo(7));
        Assert.That(ship.Problems(), Is.Empty, "the new hold goes on the new ring");

        design.Components = new() { (Engine, 1), (Tank, 1), (Ring, 1) };
        design.Recalculate(_info);
        Assert.That(HullAssembly.Of(design, _data)!.Parts, Has.Count.EqualTo(3));
        Assert.That(HullAssembly.Of(design, _data)!.Problems(), Is.Empty);
    }

    [Test]
    public void AutoAdd_PutsAnEngineAft_AndOneTooManyLoose()
    {
        var ship = Built(HullEdits.Empty, Ring, Tank, Engine);
        void Add(ComponentDesign d, bool expect)
        {
            ship = Built(HullEdits.AutoAdd(ship, d, _data, out bool attached), Ring, Tank, Engine);
            Assert.That(attached, Is.EqualTo(expect), d.Name);
        }
        Add(Tank, true);
        Add(Ring, true);
        Assert.That(ship.Parts[1].Pose.Position.X, Is.GreaterThan(0));
        Add(Engine, false);
        ship = Built(HullEdits.Remove(ship, 2), Ring, Tank, Engine);
        Add(Ring, true);
        // The second ring went on the tank's other end, or on the first ring: an engine can go on only if a mount faces aft.
        bool aft = ship.FreePoints().Any(f => MountPoints.IsMount(f.Part.Design) && f.Part.Pose.Turn(f.Point.Normal).X < -0.5);
        Add(Engine, aft);
        if (aft)
            Near(ship.Parts[^1].Pose.Fore, Vec3d.Fore);
    }

    [Test]
    public void AShipBuiltOnMounts_FliesWithEveryPart_AndSurvivesASave()
    {
        var design = Design(Line(), 5, false, Ring, Tank, Hold, Engine);
        var planet = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>()).Select(c => c.Blob<Pulsar4X.Colonies.ColonyInfoDB>().PlanetEntity).First();
        var ship = ShipFactory.CreateShip(design, _faction, planet, "Line Ship");
        var scene = ShipSceneBuilder.Build(ship);
        Assert.That(scene.Modules!.Count(m => !ShipSupports.IsSupportSlot(m.SlotId)), Is.EqualTo(5));

        var loaded = Game.Load(Game.Save(_game));
        var again = loaded.Factions[_faction.Id].Blob<FactionInfoDB>().ShipDesigns[design.UniqueID];
        Assert.That(ShipDesignEdit.SameHull(again.Hull, design.Hull), Is.True);
        Assert.That(ShipDesignLayout.SamePlan(again.Layout!, design.Layout!), Is.True);
        Assert.That(HullAssembly.Of(again, loaded.StartingGameData)!.Problems(), Is.Empty);
    }

    [Test]
    public void TheStartHasTheRing_AndTheOthersAreResearched()
    {
        foreach (string scenario in new[] { "warp-tech-start", "early-tech" })
        {
            var store = new ModDataStore();
            var loader = new ModLoader();
            loader.LoadModManifest("Data/basemod/modInfo.json", store);
            loader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
            if (scenario == "early-tech")
                loader.LoadScenario("Data/scenarios/early-tech/scenarioInfo.json", store);
            var start = store.Colonies[scenario == "early-tech" ? "colony-early-earth" : "colony-earth"];
            Assert.That(start.StartingItems, Does.Contain("hull-ring"));
            Assert.That(start.ComponentDesigns, Does.Contain("default-design-hull-ring-4"));
            foreach (string later in new[] { "hull-truss", "hull-cluster", "hull-hub", "hull-wheel" })
            {
                Assert.That(start.StartingItems, Does.Not.Contain(later));
                Assert.That(store.Techs.Values.Count(t => t.Unlocks.Values.Any(u => u.Contains(later))), Is.EqualTo(1), later);
            }
        }
        Assert.That(_info.Data.Techs.ContainsKey("tech-hull-trusses"), Is.True, "open to research from the first day");
    }

    // ---- saving from the designer ----

    (CommandResult Result, ShipDesign? Design) Save(string? id, string name, IEnumerable<(ComponentDesign design, int count)> parts, ShipHullSpec? hull)
    {
        using var scope = _game.EnterScope();
        var before = _info.ShipDesigns.Keys.ToHashSet();
        var result = new CommandTranslator(_game).Translate(_faction, _faction, new SaveShipDesignCommand(_faction.Id, id, name,
            parts.Select(c => new ShipComponentCount(c.design.UniqueID, c.count)).ToList(), "aluminium-armor", 1, false, Hull: hull));
        var made = _info.ShipDesigns.Values.FirstOrDefault(d => !before.Contains(d.UniqueID)) ?? (id == null ? null : _info.ShipDesigns[id]);
        return (result, made);
    }

    [Test]
    public void SavingAHull_KeepsIt_AndAnEmptyOneTakesItOff()
    {
        var parts = new[] { Ring, Tank, Hold, Engine };
        var (result, design) = Save(null, "Saved on mounts", Counted(Line(), parts), Line());
        Assert.That(result.Accepted, result.RejectionReason);
        Assert.That(ShipDesignEdit.SameHull(design!.Hull, Line()));
        Assert.That(design.Layout!.Slots, Has.Count.EqualTo(5));
        // A client that knows nothing of hulls leaves it alone.
        Assert.That(Save(design.UniqueID, design.Name, design.Components, null).Design!.Hull, Is.Not.Null);
        Assert.That(Save(design.UniqueID, design.Name, design.Components, HullEdits.Empty).Design!.Hull, Is.Null);
    }

    [Test]
    public void SavingABadHull_IsRefused_AndALooseOneCannotBeBuilt()
    {
        var parts = new[] { Ring, Tank, Hold, Engine };
        var bad = new ShipHullSpec(new[] { Root(0, Tank), On(1, Hold, "aft", 0, "fore") });
        Assert.That(Save(null, "Bad hull", Counted(bad, parts), bad).Result.Accepted, Is.False, "two components joined with no mount");

        // A stock ship that flies, on mounts: valid in one piece, not with a part let go.
        var stock = _info.ShipDesigns.Values.First(d => d.IsValid && !d.Station && d.Components.Where(c => MountPoints.IsThruster(c.design)).Sum(c => c.count) == 1);
        var line = stock.Components.SelectMany(c => Enumerable.Repeat(c.design, c.count)).Reverse().ToList();
        var spec = HullEdits.Stack(line, (_, _) => Ring, _data);
        var all = line.Append(Ring).Distinct().ToArray();
        var whole = Save(null, "Whole", Counted(spec, all), spec);
        Assert.That(whole.Result.Accepted, whole.Result.RejectionReason);
        Assert.That(whole.Design!.IsValid);
        var apart = HullEdits.Loosen(spec, spec.Nodes[2].Id, HullPose.Identity with { Position = new Vec3d(0, 60, 0) });
        var loose = Save(null, "Apart", Counted(apart, all), apart);
        Assert.That(loose.Result.Accepted, loose.Result.RejectionReason);
        Assert.That(loose.Design!.IsValid, Is.False);
        Assert.That(ShipDesignEdit.SameHull(loose.Design.Hull, apart), "saved as it was left");
    }

    [Test]
    public void ABuiltDesign_WithItsHullChanged_IsSavedAsACopy()
    {
        var parts = new[] { Ring, Tank, Hold, Engine };
        var design = Save(null, "Built once", Counted(Line(), parts), Line()).Design!;
        design.DesignVersion = 1;
        var rolled = HullEdits.Roll(Line(), 2, 45);
        var copy = Save(design.UniqueID, design.Name, design.Components, rolled).Design!;
        Assert.That(copy.UniqueID, Is.Not.EqualTo(design.UniqueID));
        Assert.That(ShipDesignEdit.SameHull(copy.Hull, rolled));
        Assert.That(ShipDesignEdit.SameHull(design.Hull, Line()), "the built one is as it was");
    }

    // ---- edits the designer makes ----

    [Test]
    public void FillMatching_CopiesAPartAndWhatItHolds_RoundTheMount()
    {
        var hub = Mount("hull-hub");
        var side = MountPoints.Of(hub, _data).First(p => p.Group == "side");
        var spec = new ShipHullSpec(new[] { Root(0, hub), On(1, Tank, "aft", 0, side.Id), On(2, Ring, "aft", 1, "fore"), On(3, Hold, "aft", 2, "fore") });
        var ship = Built(spec, hub, Tank, Ring, Hold);
        int more = HullEdits.FreeMatching(ship, 1).Count;
        Assert.That(more, Is.EqualTo(3));
        var full = Built(HullEdits.FillMatching(ship, 1), hub, Tank, Ring, Hold);
        Assert.That(full.Parts, Has.Count.EqualTo(1 + 4 * 3));
        Assert.That(full.Problems(), Is.Empty);
        Assert.That(HullEdits.FreeMatching(full, 1), Is.Empty);
        Assert.That(HullEdits.FreeMatching(full, 2), Is.Empty, "a tank's end is like no other");
    }

    [Test]
    public void ListParts_FollowsTheHull_AndKeepsTheRowsOrder()
    {
        var ship = Built(Line(), Ring, Tank, Hold, Engine);
        var rows = new List<(ComponentDesign design, int count)> { (Hold, 3), (Part("default-design-hull-ring-2"), 1), (Ring, 1), (Engine, 1), (Ring, 4) };
        HullEdits.ListParts(ship, rows);
        Assert.That(rows, Is.EqualTo(new[] { (Hold, 1), (Ring, 1), (Engine, 1), (Ring, 1), (Tank, 1) }));
    }

    [Test]
    public void Stack_PutsSeveralEnginesOnACluster()
    {
        var plate = Mount("hull-cluster");
        foreach (int engines in new[] { 2, 3, 4, 5 })
        {
            var spec = HullEdits.Stack(Enumerable.Repeat(Engine, engines).Append(Tank).Append(Hold), (_, _) => Ring, _data, plate);
            var ship = Built(spec, plate, Engine, Ring, Tank, Hold);
            Assert.That(ship.Parts, Has.Count.EqualTo(engines + 4), "a plate, the engines, tank, ring, hold");
            Assert.That(ship.Problems(), Is.Empty);
            Assert.That(ship.Parts.Where(p => p.Design == Engine).Select(p => p.Pose.Fore.X), Is.All.EqualTo(1).Within(1e-9), "engines fire aft");
        }
    }
}
