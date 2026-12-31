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

/// <summary>Ships and stations built from hull sections (docs/plans/hull-sections.md): how sections and parts go together, the designs made from them, and the model of each.</summary>
[TestFixture]
public partial class HullSectionTests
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
    ComponentDesign Body => Part("default-design-hull-body-9-60");
    ComponentDesign Short => Part("default-design-hull-body-9-12");
    ComponentDesign Nose => Part("default-design-hull-nose-9");
    ComponentDesign Tank => Part("default-design-fuel-tank-1500");
    ComponentDesign Hold => Part("default-design-cargo-hold-1t");
    ComponentDesign Engine => Part("default-design-raptor");
    ComponentDesign Sensor => _info.ComponentDesigns.Values.First(d => d.HasAttribute<Pulsar4X.Sensors.SensorReceiverAtb>() && HullParts.SizeOf(d, _data).Length < 4);
    ComponentDesign[] All => new[] { Body, Short, Nose, Tank, Hold, Engine, Sensor, Array(1), Array(2), Array(3), Array(4) };

    /// <summary>A section of a template the start has not researched, at its default size.</summary>
    ComponentDesign Section(string template)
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

    static ShipHullNode End(int id, ComponentDesign d, string point, int parent, string parentPoint, double roll = 0)
        => new(id, d.UniqueID) { ParentId = parent, Place = ShipHullPlace.End, ParentPoint = parentPoint, Point = point, RollDeg = roll };

    static ShipHullNode In(int id, ComponentDesign d, int parent) => new(id, d.UniqueID) { ParentId = parent, Place = ShipHullPlace.Inside };

    static ShipHullNode Skin(int id, ComponentDesign d, int parent, string face = "side", double along = 0, double angle = 0, string? grip = null)
        => new(id, d.UniqueID) { ParentId = parent, Place = ShipHullPlace.Skin, ParentPoint = face, Along = along, AngleDeg = angle, Point = grip };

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

    /// <summary>A 9 m rocket: a nose, a body with a hold and a tank in it, an engine at its stern.</summary>
    ShipHullSpec Rocket(params ShipHullNode[] more)
        => new(new[] { Root(0, Body), End(1, Nose, "aft", 0, "fore"), In(2, Tank, 0), In(3, Hold, 0), Skin(4, Engine, 0, "aft") }.Concat(more).ToList());

    [Test]
    public void ARocket_StandsWithEachPartInItsPlace()
    {
        var ship = Built(Rocket(), All);
        Assert.That(ship.Problems(), Is.Empty);
        Assert.That(ship.Warnings(), Is.Empty);
        Assert.That(ship.Parts.Select(p => p.Inside), Is.EqualTo(new[] { false, false, true, true, false }));
        foreach (var p in ship.Parts)
            Near(p.Pose.Fore, Vec3d.Fore, p.Design.Name);
        Near(ship.Find(1)!.Pose.Position, new Vec3d(30 + 4.5, 0, 0), "the nose on the fore end");
        Near(ship.Find(4)!.Pose.Position, new Vec3d(-30 - ship.Find(4)!.SizeM.X / 2, 0, 0), "the engine on the stern");
        Assert.That(ship.Find(3)!.Pose.Position.X, Is.GreaterThan(ship.Find(2)!.Pose.Position.X), "the tank is by the engine");
        Assert.That(ship.UsedOf(0), Is.InRange(0.5, 1));
        Assert.That(ship.UsedOf(1), Is.EqualTo(0));
    }

    [Test]
    public void PartsGoInsideOrOutside_ByWhatTheyAre()
    {
        Assert.That(new[] { Tank, Hold }.All(d => HullParts.GoesInside(d, _data)));
        Assert.That(new[] { Engine, Sensor, Array(1), Array(4), Body }.Any(d => HullParts.GoesInside(d, _data)), Is.False);
        foreach (var design in _info.ComponentDesigns.Values.Where(d => d.ComponentMountType.HasFlag(Pulsar4X.DataStructures.ComponentMountType.ShipComponent)))
        {
            bool outside = HullParts.IsSection(design) || HullParts.IsThruster(design) || ShipDesignLayout.CategoryOf(design) is Pulsar4X.Ships.Layout.CoreCategory.Solar or Pulsar4X.Ships.Layout.CoreCategory.Weapons;
            bool inside = ShipDesignLayout.CategoryOf(design) is Pulsar4X.Ships.Layout.CoreCategory.Bridge or Pulsar4X.Ships.Layout.CoreCategory.Crew or Pulsar4X.Ships.Layout.CoreCategory.Fuel or Pulsar4X.Ships.Layout.CoreCategory.Cargo;
            // Item 47 R2: the standard Command Room sits through the hull; the Hardened Command Room stays inside.
            if (design.TemplateID == "ship-command")
            {
                inside = false;
                outside = true;
            }
            else if (design.TemplateID == "ship-command-hardened")
                inside = true;
            if (outside || inside)
                Assert.That(HullParts.GoesInside(design, _data), Is.EqualTo(inside), design.Name);
        }
        Assert.That(HullParts.GoesInside(Section("ship-command"), _data), Is.False, "the standard Command Room sits through the hull");
        Assert.That(HullParts.GoesInside(Section("ship-command-hardened"), _data), Is.True, "the Hardened Command Room is inside");
    }

    [Test]
    public void WhatIsInside_FitsInTheHull_HoldsItsVolume_AndKeepsClear([Values(0, 1, 2, 3)] int seed)
    {
        // Any mix of inside parts that fills the section no more than full stands in it, each clear of the others.
        var random = new Random(seed);
        var kinds = _info.ComponentDesigns.Values.Where(d => d.ComponentMountType.HasFlag(Pulsar4X.DataStructures.ComponentMountType.ShipComponent) && HullParts.GoesInside(d, _data)).OrderBy(d => d.UniqueID, StringComparer.Ordinal).ToList();
        foreach (var hull in new[] { Body, Short, Nose, Section("hull-taper"), Section("hull-node"), Part("default-design-hull-body-18-24") })
        {
            var shape = SectionShape.Of(hull)!;
            var parts = new List<ComponentDesign>();
            double used = 0;
            for (int i = 0; i < 300 && parts.Count < 40; i++)
            {
                var next = kinds[random.Next(kinds.Count)];
                double share = HullInterior.ShareOf(shape, next, _data);
                if (used + share > 1)
                    continue;
                used += share;
                parts.Add(next);
            }
            Assert.That(parts, Is.Not.Empty, hull.Name);
            var ship = Built(new ShipHullSpec(parts.Select((d, i) => In(i + 1, d, 0)).Prepend(Root(0, hull)).ToList()), parts.Append(hull).Distinct().ToArray());
            Assert.That(ship.UsedOf(0), Is.EqualTo(used).Within(1e-9), "each takes the same room whatever else is in");
            Assert.That(ship.Problems(), Is.Empty);
            var inside = ship.Parts.Where(p => p.Inside).ToList();
            foreach (var p in inside)
            {
                var own = HullParts.SizeOf(p.Design, _data);
                double held = p.SizeM.X * p.SizeM.Y * p.SizeM.Z * (p.Fit!.Value.Round && !HullParts.IsRound(p.Design, _data) ? Math.PI / 4 : 1);
                Assert.That(held, Is.EqualTo(own.X * own.Y * own.Z).Within(1e-6 * held), $"{p.Design.Name} in {hull.Name} holds as much");
                // Its corners, or for a round one its rims, under the skin.
                var h = p.HalfBox;
                double off = p.Fit.Value.Round ? Math.Max(h.Y, h.Z) : Math.Sqrt(Math.Pow(Math.Abs(p.Pose.Position.Y) + h.Y, 2) + Math.Pow(Math.Abs(p.Pose.Position.Z) + h.Z, 2));
                foreach (int end in new[] { -1, 1 })
                {
                    double x = p.Pose.Position.X + end * h.X;
                    Assert.That(Math.Abs(x), Is.LessThanOrEqualTo(shape.HalfLengthM + 1e-6), p.Design.Name);
                    Assert.That(off, Is.LessThanOrEqualTo(shape.RadiusAt(x) + 1e-6), $"{p.Design.Name} in {hull.Name}");
                }
            }
            for (int i = 0; i < inside.Count; i++)
                for (int j = i + 1; j < inside.Count; j++)
                {
                    var (a, b) = (inside[i], inside[j]);
                    var gap = a.Pose.Position - b.Pose.Position;
                    var reach = a.HalfBox + b.HalfBox;
                    Assert.That(Math.Abs(gap.X) >= reach.X - 1e-6 || Math.Abs(gap.Y) >= reach.Y - 1e-6 || Math.Abs(gap.Z) >= reach.Z - 1e-6, $"{a.Design.Name} and {b.Design.Name} in {hull.Name}");
                }
        }
    }

    [Test]
    public void ASectionTooFull_IsAProblem()
    {
        var ship = Built(new ShipHullSpec(new[] { Root(0, Short), In(1, Tank, 0) }), All);
        Assert.That(ship.UsedOf(0), Is.GreaterThan(1));
        Assert.That(ship.Problems().Single(), Does.Contain("overfull"));
        Assert.That(ship.Find(1)!.SizeM.X, Is.LessThanOrEqualTo(12));
        Assert.That(Built(new ShipHullSpec(new[] { Root(0, Tank) }), All).Problems().Single(), Does.Contain("no hull section"));
    }

    [Test]
    public void SkinParts_StandOnTheSkin_FacingAsTheyShould([Values(0, 45, 90, 200)] double angle)
    {
        var ship = Built(Rocket(Skin(5, Sensor, 0, along: 0.5, angle: angle), Skin(6, Array(1), 0, along: -0.5, angle: angle), Skin(7, Engine, 0, along: -0.9, angle: angle), Skin(8, Sensor, 1, angle: angle)), All);
        var outward = SectionShape.Out(angle);
        Near(ship.Find(5)!.Pose.Fore, outward, "a sensor looks straight out");
        Near(ship.Find(5)!.Pose.Position, new Vec3d(15, 0, 0) + outward * (4.5 + ship.Find(5)!.SizeM.X / 2));
        Near(ship.Find(6)!.Pose.Port, outward, "a panel stands on its edge");
        Near(ship.Find(6)!.Pose.Fore, Vec3d.Fore);
        Near(ship.Find(7)!.Pose.Fore, Vec3d.Fore, "an engine on the side fires aft");
        var onNose = ship.Find(8)!;
        Assert.That(onNose.Pose.Fore.X, Is.GreaterThan(0.05), "on the nose it leans with the slope");
        Assert.That(onNose.Pose.Fore.Dot(outward), Is.GreaterThan(0.5));
    }

    [Test]
    public void ARayMeetsTheSkin_WhereTheSkinPointIs()
    {
        var random = new Random(5);
        foreach (var hull in new[] { Body, Nose, Section("hull-taper") })
        {
            var shape = SectionShape.Of(hull)!;
            for (int i = 0; i < 200; i++)
            {
                string face = i % 4 == 0 ? "aft" : "side";
                double along = face == "aft" ? random.NextDouble() * 0.95 : random.NextDouble() * 1.9 - 0.95, angle = random.NextDouble() * 360;
                var point = shape.SkinPoint(face, along, angle);
                // From outside, straight at it and a little askew.
                var way = (-point.Normal + new Vec3d(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5) * 0.4).Normalized();
                var hit = shape.Hit(point.Position - way * 80, way);
                Assert.That(hit, Is.Not.Null);
                Assert.That(hit!.Value.Face, Is.EqualTo(face), $"{hull.Name} {along} {angle}");
                Assert.That((shape.SkinPoint(hit.Value.Face, hit.Value.Along, hit.Value.AngleDeg).Position - point.Position).Length, Is.LessThan(0.02), $"{hull.Name} {face} {along} {angle}");
            }
            Assert.That(shape.Hit(new Vec3d(0, 50, 0), Vec3d.Fore), Is.Null, "past it");
        }
    }

    [Test]
    public void ANode_JoinsSectionsOnAllSixSides()
    {
        var node = Section("hull-node");
        var ends = SectionShape.Of(node)!.Ends();
        Assert.That(ends, Has.Count.EqualTo(6));
        var ship = Built(new ShipHullSpec(ends.Select((e, i) => End(i + 1, Short, "aft", 0, e.Id)).Prepend(Root(0, node)).ToList()), node, Short);
        foreach (var e in ends)
        {
            var arm = ship.Parts.Single(p => p.Node.ParentPoint == e.Id);
            Near(arm.Pose.Fore, e.Normal, e.Id);
            Near(arm.Pose.Position, e.Position + e.Normal * 6, e.Id);
        }
        Assert.That(ship.FreeEnds().Count(), Is.EqualTo(6), "the far end of each");
    }

    /// <summary>A solid turned with its part fills the same space as the part turned: checked by its corners, for every quarter turn.</summary>
    [Test]
    public void ATurnedSolid_IsTheSolidTurned([Values(0, 90, 180, 270, 30)] double roll, [Values("fore", "port", "dorsal", "ventral")] string point)
    {
        var node = Section("hull-node");
        var ship = Built(new ShipHullSpec(new[] { Root(0, node), End(1, Short, "aft", 0, point, roll) }), node, Short);
        var pose = ship.Parts[1].Pose;
        var box = new ZoneSolid3D(SolidForm.Cuboid, new Vec3d(1, 2, 3), Vec3d.Fore, 8, 4, 2, 64);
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
    public void BadHulls_AreRefused()
    {
        string? Error(params ShipHullNode[] nodes)
            => HullAssembly.Build(new ShipHullSpec(nodes), id => All.FirstOrDefault(p => p.UniqueID == id), _data, out var error) == null ? error : null;
        Assert.That(Error(Root(0, Body), In(1, Tank, 0)), Is.Null, "a good one");
        Assert.That(Error(Root(0, Tank), Skin(1, Engine, 0)), Does.Contain("not a hull section"));
        Assert.That(Error(Root(0, Body), In(1, Engine, 0)), Does.Contain("does not go inside"));
        Assert.That(Error(Root(0, Body), Skin(1, Tank, 0)), Does.Contain("goes inside"));
        Assert.That(Error(Root(0, Body), End(1, Tank, "aft", 0, "fore")), Does.Contain("not on its end"));
        Assert.That(Error(Root(0, Nose), End(1, Short, "aft", 0, "fore")), Does.Contain("no end"));
        Assert.That(Error(Root(0, Body), End(1, Nose, "fore", 0, "fore")), Does.Contain("no end"));
        Assert.That(Error(Root(0, Body), End(1, Nose, "aft", 0, "fore"), End(2, Short, "aft", 0, "fore")), Does.Contain("used twice"));
        Assert.That(Error(Root(0, Body), End(1, Short, "aft", 0, "fore"), Skin(2, Engine, 0, "fore")), Does.Contain("another section is joined to"));
        Assert.That(Error(Root(0, Body), Skin(1, Engine, 0, "port")), Does.Contain("cannot stand"));
        Assert.That(Error(Root(0, Body), Skin(1, Engine, 0, grip: "root")), Does.Contain("cannot stand by"));
        Assert.That(Error(Root(0, Body), Root(0, Tank)), Does.Contain("have the number"));
        Assert.That(Error(End(1, Body, "aft", 2, "fore"), End(2, Short, "aft", 1, "fore")), Does.Contain("circle"));
        Assert.That(Error(In(1, Tank, 9)), Does.Contain("not there"));
        Assert.That(Error(Root(0, Body) with { Loose = new ShipHullPose(double.NaN, 0, 0) }), Does.Contain("finite"));
        Assert.That(Error(new ShipHullNode(0, "nothing")), Does.Contain("not in the design"));
    }

    // ---- the design made from it ----

    [TestCase(0f, false)]
    [TestCase(5f, false)]
    [TestCase(5f, true)]
    public void ADesign_TakesItsLayoutSceneAndModel_FromItsHull(float armour, bool station)
    {
        var node = Section("hull-node");
        var spec = station
            ? new ShipHullSpec(new[] { Root(0, node), End(1, Body, "aft", 0, "dorsal"), In(2, Tank, 1), End(3, Body, "aft", 0, "port"), In(4, Hold, 3), Skin(5, Array(1), 1), Skin(6, Array(4), 3) })
            : Rocket(Skin(5, Sensor, 0, along: 0.5, angle: 90), Skin(6, Array(2), 0));
        var parts = All.Append(node).ToArray();
        var design = Design(spec, armour, station, parts);
        var assembly = Built(spec, parts);
        var (min, max) = assembly.Bounds();
        var middle = (min + max) * 0.5;

        Assert.That(design.Layout!.StyleId, Is.EqualTo(HullAssembly.LayoutStyleId));
        Assert.That(design.Layout.Slots, Has.Count.EqualTo(spec.Nodes.Count));
        foreach (var p in assembly.Parts)
            Near(HullPose.Of(design.Layout.Find(p.SlotId)!.Pose).Position, p.Pose.Position - middle, p.SlotId);
        Assert.That(design.SupportMassKg, Is.EqualTo(0), "the sections hold it together");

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
                    Assert.That(Math.Abs(o) + h, Is.LessThanOrEqualTo(b * 1.02 + 0.06), $"{p.Design.Name} {v.ZoneId}");
            }
        }
        // The armour is round the sections, not the panels that stand out from them.
        if (armour > 0 && !station)
            Assert.That(design.Layout.ArmorOutlineM.Vertices.Max(v => Math.Abs(v.Y)), Is.LessThan(7));

        var model = ShipMapModels.Of(design, _data)!;
        foreach (var mesh in new[] { model.Coarse, model.Fine })
        {
            Assert.That(mesh.Points.All(float.IsFinite), Is.True);
            var xs = Enumerable.Range(0, mesh.Points.Length / 3).Select(i => mesh.Points[3 * i]).ToList();
            Assert.That(xs.Max() - xs.Min(), Is.EqualTo(max.X - min.X).Within(0.05 * (max.X - min.X)), "as long as it was built");
        }
        Assert.That(model.Nozzles.Count, Is.EqualTo(station ? 0 : 1));
    }

    [Test]
    public void EveryStockShip_CanBeEnclosed_InOnePiece()
    {
        var sections = _info.ComponentDesigns.Values.Where(HullParts.IsSection).ToList();
        Assert.Multiple(() =>
        {
            foreach (var stock in _info.ShipDesigns.Values.Where(d => d.Hull == null).ToList())
            {
                var line = stock.Components.SelectMany(c => Enumerable.Repeat(c.design, c.count)).ToList();
                var ship = Built(HullEdits.Enclose(stock.Components, sections, _data), line.Concat(sections).Distinct().ToArray());
                TestContext.WriteLine($"{stock.Name}: {string.Join(" | ", ship.Parts.GroupBy(p => p.Design).Select(g => $"{g.Count()} {g.Key.Name}"))}; {string.Join(" ", ship.Sections.Select(s => $"{ship.UsedOf(s.Id):0%}"))}; hull {ship.Sections.Sum(s => s.Design.MassPerUnit)} kg of {stock.MassPerUnit}; {string.Join(" ", ship.Problems().Concat(ship.Warnings()))}");
                foreach (var g in line.GroupBy(d => d))
                    Assert.That(ship.Parts.Count(p => p.Design == g.Key), Is.EqualTo(g.Count()), stock.Name);
                Assert.That(ship.Problems(), Is.Empty, stock.Name);
                Assert.That(ship.Warnings(), Is.Empty, stock.Name);
            }
        });
    }

    [Test]
    public void AShipOfSections_FliesWithEveryPart_AndSurvivesASave()
    {
        var spec = HullEdits.Put(Rocket(), HullEdits.NewPiece(Rocket(), Sensor), new HullSpot(0, ShipHullPlace.Skin, "side"), 3);
        var design = Design(spec, 5, false, All);
        var planet = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>()).Select(c => c.Blob<Pulsar4X.Colonies.ColonyInfoDB>().PlanetEntity).First();
        var ship = ShipFactory.CreateShip(design, _faction, planet, "Rocket");
        Assert.That(ShipSceneBuilder.Build(ship).Modules!.Count(m => !ShipSupports.IsSupportSlot(m.SlotId)), Is.EqualTo(8));

        var loaded = Game.Load(Game.Save(_game));
        var again = loaded.Factions[_faction.Id].Blob<FactionInfoDB>().ShipDesigns[design.UniqueID];
        Assert.That(ShipDesignEdit.SameHull(again.Hull, design.Hull), Is.True);
        Assert.That(ShipDesignLayout.SamePlan(again.Layout!, design.Layout!), Is.True);
        Assert.That(again.Layout!.Slots.Select(s => s.Fit), Is.EqualTo(design.Layout!.Slots.Select(s => s.Fit)));
        Assert.That(HullAssembly.Of(again, loaded.StartingGameData)!.Problems(), Is.Empty);
    }

    /// <summary>DamageSim3D takes the ship as it was built: refusing it, it would pack the parts into a hull of its own.</summary>
    [Test]
    public void TheDamageEngine_TakesEverySectionAsBuilt([Values("hull-body", "hull-nose", "hull-taper", "hull-node", "hull-sphere", "hull-disk", "hull-bend")] string template)
    {
        var section = template == "hull-body" ? Short : Section(template);
        var design = Design(new ShipHullSpec(new[] { Root(0, Body), End(1, section, "aft", 0, "fore"), In(2, Tank, 0), In(3, Hold, 0), Skin(4, Engine, 0, "aft") }), 5, false, All.Append(section).Distinct().ToArray());
        var log = new List<string>();
        var engine = _game.Damage.Registry.Create("damagesim3d", new DamageEngineContext(new Dictionary<string, string>(), 1, log.Add));
        using var prepared = engine.PrepareScene(ShipSceneBuilder.BuildForDesign(design, _data)!, null);
        Assert.That(log.Where(l => l.Contains("not placed")), Is.Empty);
    }

    // ---- the start ----

    [Test]
    public void EarlyTechStartsAtNineMetres_AndResearchWidensIt()
    {
        var early = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345);
        var info = early.Faction.Blob<FactionInfoDB>();
        double Widest(Entity faction)
        {
            var of = faction.Blob<FactionInfoDB>();
            var designer = new ComponentDesigner(of.Data.ComponentTemplates["hull-body"], of.Data, faction.Blob<Pulsar4X.Factions.FactionTechDB>());
            designer.ComponentDesignProperties["Diameter"].SetMax();
            return designer.ComponentDesignProperties["Diameter"].MaxValue;
        }
        Assert.That(Widest(early.Faction), Is.EqualTo(9));
        Assert.That(info.ComponentDesigns.Values.Select(SectionShape.Of).Where(s => s != null).Select(s => s!.WidestM), Is.Not.Empty.And.All.EqualTo(9));
        Assert.That(info.Data.Techs.ContainsKey("tech-hull-diameter"), Is.False, "Industrial Base comes first");
        info.Data.IncrementTechLevel("tech-industry-basics");
        Assert.That(info.Data.Techs.ContainsKey("tech-hull-diameter"), Is.True, "opened by Industrial Base");
        Assert.That(Widest(early.Faction), Is.EqualTo(9), "open, not yet researched");
        info.Data.IncrementTechLevel("tech-hull-diameter");
        Assert.That(Widest(early.Faction), Is.EqualTo(12));
        Assert.That(Widest(_faction), Is.EqualTo(18), "the later start is ahead");
        foreach (string later in new[] { "hull-taper", "hull-node" })
            Assert.That(info.Data.ComponentTemplates.ContainsKey(later), Is.False, later);

        // Its own ships fit in what it starts with.
        var sections = info.ComponentDesigns.Values.Where(HullParts.IsSection).ToList();
        var data = early.Game.StartingGameData;
        foreach (var stock in info.ShipDesigns.Values)
        {
            var all = stock.Components.Select(c => c.design).Concat(sections).Distinct().ToList();
            var ship = HullAssembly.Build(HullEdits.Enclose(stock.Components, sections, data), id => all.FirstOrDefault(d => d.UniqueID == id), data, out var error);
            Assert.That(ship, Is.Not.Null, error);
            Assert.That(ship!.Problems().Concat(ship.Warnings()), Is.Empty, stock.Name);
        }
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
        var (result, design) = Save(null, "Saved with sections", Counted(Rocket(), All), Rocket());
        Assert.That(result.Accepted, result.RejectionReason);
        Assert.That(ShipDesignEdit.SameHull(design!.Hull, Rocket()));
        Assert.That(design.Layout!.Slots, Has.Count.EqualTo(5));
        // A client that knows nothing of hulls leaves it alone.
        Assert.That(Save(design.UniqueID, design.Name, design.Components, null).Design!.Hull, Is.Not.Null);
        Assert.That(Save(design.UniqueID, design.Name, design.Components, HullEdits.Empty).Design!.Hull, Is.Null);
    }

    [Test]
    public void SavingABadHull_IsRefused_AndALooseOrOverfullOneCannotBeBuilt()
    {
        var bad = new ShipHullSpec(new[] { Root(0, Body), Skin(1, Tank, 0) });
        Assert.That(Save(null, "Bad hull", Counted(bad, All), bad).Result.Accepted, Is.False, "a tank on the skin");

        var sections = _info.ComponentDesigns.Values.Where(HullParts.IsSection).ToList();
        var stock = _info.ShipDesigns.Values.First(d => d.IsValid && !d.Station && d.Hull == null && d.Components.Any(c => HullParts.IsThruster(c.design)));
        var spec = HullEdits.Enclose(stock.Components, sections, _data);
        var all = stock.Components.Select(c => c.design).Concat(sections).Distinct().ToArray();
        var whole = Save(null, "Whole", Counted(spec, all), spec);
        Assert.That(whole.Result.Accepted, whole.Result.RejectionReason);
        Assert.That(whole.Design!.IsValid);
        var (rest, piece) = HullEdits.Lift(Built(spec, all), Built(spec, all).Parts.First(p => HullParts.IsThruster(p.Design)).Id);
        var apart = HullEdits.PutLoose(rest, piece, HullPose.Identity with { Position = new Vec3d(0, 60, 0) });
        var loose = Save(null, "Apart", Counted(apart, all), apart);
        Assert.That(loose.Result.Accepted, loose.Result.RejectionReason);
        Assert.That(loose.Design!.IsValid, Is.False);
        Assert.That(ShipDesignEdit.SameHull(loose.Design.Hull, apart), "saved as it was left");
        var full = Rocket(In(5, Tank, 0), In(6, Tank, 0));
        Assert.That(Save(null, "Overfull", Counted(full, All), full).Design!.IsValid, Is.False);
    }

    [Test]
    public void ABuiltDesign_WithItsHullChanged_IsSavedAsACopy()
    {
        var design = Save(null, "Built once", Counted(Rocket(), All), Rocket()).Design!;
        design.DesignVersion = 1;
        var rolled = HullEdits.Roll(Rocket(), 4, 45);
        var copy = Save(design.UniqueID, design.Name, design.Components, rolled).Design!;
        Assert.That(copy.UniqueID, Is.Not.EqualTo(design.UniqueID));
        Assert.That(ShipDesignEdit.SameHull(copy.Hull, rolled));
        Assert.That(ShipDesignEdit.SameHull(design.Hull, Rocket()), "the built one is as it was");
    }

    // ---- edits the designer makes ----

    ShipHullSpec Put(ShipHullSpec spec, ComponentDesign part, HullSpot spot, int symmetry = 1) => HullEdits.Put(spec, HullEdits.NewPiece(spec, part), spot, symmetry);

    [Test]
    public void Symmetry_PutsPartsEvenlyRound_AndOnEveryTwinOfTheirHolder()
    {
        // Two boosters, each with a nose, a tank and three sensors, all put on one of them.
        var spec = Put(Rocket(), Body, new HullSpot(0, ShipHullPlace.Skin, "side"), 2);
        int booster = 5;
        spec = Put(spec, Nose, new HullSpot(booster, ShipHullPlace.End, "fore", "aft"));
        spec = Put(spec, Tank, new HullSpot(booster, ShipHullPlace.Inside));
        spec = Put(spec, Engine, new HullSpot(booster, ShipHullPlace.Skin, "aft"));
        spec = Put(spec, Sensor, new HullSpot(booster, ShipHullPlace.Skin, "side", null, 0.8, 90), 3);
        var ship = Built(spec, All);
        Assert.That(ship.Problems().Concat(ship.Warnings()), Is.Empty);
        Assert.That(ship.Parts.Where(p => p.Design == Body && p.Id != 0).Select(p => Math.Round(p.Pose.Position.Y, 6)), Is.EqualTo(new[] { 9.0, -9.0 }));
        foreach (var (part, count) in new[] { (Body, 3), (Nose, 3), (Tank, 3), (Engine, 3), (Sensor, 6) })
            Assert.That(ship.Parts.Count(p => p.Design == part), Is.EqualTo(count), part.Name);
        // The one is the other turned half round.
        foreach (var p in ship.Parts.Where(p => p.Design == Sensor))
            Assert.That(ship.Parts.Count(q => q.Design == Sensor && (q.Pose.Position - new Vec3d(p.Pose.Position.X, -p.Pose.Position.Y, -p.Pose.Position.Z)).Length < 1e-6), Is.EqualTo(1));

        // One picked up brings the rest, and put down they are all back.
        var (rest, piece) = HullEdits.Lift(ship, booster);
        Assert.That(ShipDesignEdit.SameHull(rest, Rocket()));
        Assert.That(piece.Symmetry, Is.EqualTo(2));
        Assert.That(piece.Parts.Nodes, Has.Count.EqualTo(7));
        var four = Built(HullEdits.Put(rest, piece, new HullSpot(0, ShipHullPlace.Skin, "side", null, 0, 45), 4), All);
        Assert.That(four.Parts, Has.Count.EqualTo(5 + 4 * 7));
        Assert.That(four.Problems().Concat(four.Warnings()), Is.Empty);
        int sensor = four.Parts.First(p => p.Design == Sensor).Id;
        Assert.That(HullEdits.Twins(four.Spec, sensor), Has.Count.EqualTo(12));
        Assert.That(HullEdits.Lift(four, sensor).Piece.Symmetry, Is.EqualTo(3));
        Assert.That(Built(HullEdits.Remove(four, sensor), All).Parts, Has.Count.EqualTo(5 + 4 * 4));
        Assert.That(HullEdits.Twins(HullEdits.Ungroup(four.Spec, booster), booster), Has.Count.EqualTo(1));
    }

    /// <summary>A body with four small ones round it, each with a nose, put on by symmetry.</summary>
    ShipHullSpec FourArms()
    {
        var spec = Put(new ShipHullSpec(new[] { Root(0, Body) }), Short, new HullSpot(0, ShipHullPlace.Skin, "side"), 4);
        return Put(spec, Nose, new HullSpot(1, ShipHullPlace.End, "fore", "aft"));
    }

    static int Held(ShipHullSpec spec, int id) => HullEdits.Subtree(spec, id).Count - 1;

    [Test]
    public void WithSymmetryOff_APartGoesOnOneHolderOnly()
    {
        var spec = Put(FourArms(), Tank, new HullSpot(2, ShipHullPlace.Inside), HullEdits.Single);
        spec = Put(spec, Sensor, new HullSpot(3, ShipHullPlace.Skin, "side", null, 0, 90), HullEdits.Single);
        spec = Put(spec, Engine, new HullSpot(3, ShipHullPlace.Skin, "aft"), HullEdits.Single);
        Assert.That(new[] { 1, 2, 3, 4 }.Select(id => Held(spec, id)), Is.EqualTo(new[] { 1, 2, 3, 1 }));
        Assert.That(spec.Nodes.Where(n => n.ComponentDesignId == Tank.UniqueID || n.ComponentDesignId == Sensor.UniqueID).Select(n => n.Group), Is.All.Null);
    }

    [Test]
    public void WithSymmetryOff_OneOfSeveralCopies_IsMovedTurnedAndRemovedByItself()
    {
        var spec = FourArms();
        var ship = Built(spec, All);
        foreach (int arm in new[] { 1, 3 })
        {
            var (rest, piece) = HullEdits.Lift(ship, arm, true);
            Assert.That(piece.Symmetry, Is.EqualTo(HullEdits.Single));
            Assert.That(piece.Parts.Nodes, Has.Count.EqualTo(2), "it and its nose");
            Assert.That(rest.Nodes, Has.Count.EqualTo(9 - 2));
            var moved = HullEdits.Put(rest, piece, new HullSpot(0, ShipHullPlace.Skin, "side", null, 0.3, 20), piece.Symmetry);
            Assert.That(moved.Nodes, Has.Count.EqualTo(9));
            foreach (int id in HullEdits.Subtree(moved, arm))
                Assert.That(HullEdits.Twins(moved, id), Has.Count.EqualTo(1), "what it holds goes its own way too");
            Assert.That(HullEdits.Twins(moved, 2), Has.Count.EqualTo(3), "the others are still copies of each other");

            var removed = HullEdits.Remove(ship, arm, true);
            Assert.That(removed.Nodes.Count(n => n.ComponentDesignId == Short.UniqueID), Is.EqualTo(3));
            Assert.That(removed.Nodes.Count(n => n.ComponentDesignId == Nose.UniqueID && n.ParentId != null), Is.EqualTo(3));
            var rolled = HullEdits.Roll(HullEdits.Apart(spec, arm), arm, 45);
            Assert.That(rolled.Nodes.Where(n => n.RollDeg != 0).Select(n => n.Id), Is.EqualTo(new[] { arm }));
        }
        Assert.That(HullEdits.Apart(Rocket(), 1), Is.EqualTo(Rocket()).Or.Matches<ShipHullSpec>(s => ShipDesignEdit.SameHull(s, Rocket())), "one with no twins is as it was");
    }

    [Test]
    public void Apart_KeepsTheCopiesWithinAPart()
    {
        var spec = Put(FourArms(), Sensor, new HullSpot(1, ShipHullPlace.Skin, "side", null, 0, 90), 2);
        int sensor = spec.Nodes.First(n => n.ComponentDesignId == Sensor.UniqueID && n.ParentId == 1).Id;
        Assert.That(HullEdits.Twins(spec, sensor), Has.Count.EqualTo(8));
        spec = HullEdits.Apart(spec, 1);
        Assert.That(HullEdits.Twins(spec, sensor).Select(n => n.ParentId), Is.EqualTo(new int?[] { 1, 1 }));
        Assert.That(HullEdits.Twins(spec, spec.Nodes.First(n => n.ComponentDesignId == Sensor.UniqueID && n.ParentId == 2).Id), Has.Count.EqualTo(6));
    }

    [Test]
    public void BySymmetry_CopiesThatWereChanged_AreNotLost()
    {
        // One has a tank of its own: moving another moves only that, and the tank stays.
        var spec = Put(FourArms(), Tank, new HullSpot(2, ShipHullPlace.Inside), HullEdits.Single);
        var (rest, piece) = HullEdits.Lift(Built(spec, All), 1);
        Assert.That(piece.Symmetry, Is.EqualTo(HullEdits.Single));
        Assert.That(rest.Nodes.Any(n => n.ComponentDesignId == Tank.UniqueID));
        Assert.That(rest.Nodes, Has.Count.EqualTo(10 - 2));

        // Three left of four are no longer evenly round, and do not jump to be.
        var three = Built(HullEdits.Remove(Built(FourArms(), All), 1, true), All);
        Assert.That(HullEdits.Lift(three, 2).Piece.Symmetry, Is.EqualTo(HullEdits.Single));

        // The noses are the same on each, so they still go together.
        int nose = spec.Nodes.First(n => n.ComponentDesignId == Nose.UniqueID && n.ParentId == 1).Id;
        (rest, piece) = HullEdits.Lift(Built(spec, All), nose);
        Assert.That(piece.Symmetry, Is.EqualTo(1));
        Assert.That(rest.Nodes.Any(n => n.ComponentDesignId == Nose.UniqueID), Is.False);
        Assert.That(ShipDesignEdit.SameHull(HullEdits.Put(FourArms(), HullEdits.NewPiece(FourArms(), Tank), new HullSpot(1, ShipHullPlace.Inside)), FourArms()), Is.False);
    }

    [Test]
    public void ThePartsList_AddsExactlyAsManyAsItSays_OnAHullWithCopies()
    {
        var parts = new List<(ComponentDesign design, int count)> { (Body, 1), (Short, 5), (Nose, 5), (Tank, 1), (Sensor, 1) };
        var fitted = Built(HullEdits.Fitted(FourArms(), parts, _data), All);
        foreach (var (design, count) in parts)
            Assert.That(fitted.Parts.Count(p => p.Design == design), Is.EqualTo(count), design.Name);
    }

    [Test]
    public void LiftingAndPuttingBack_ChangesNothing()
    {
        var spec = Put(Put(Rocket(), Array(1), new HullSpot(0, ShipHullPlace.Skin, "side", "root"), 2), Sensor, new HullSpot(1, ShipHullPlace.Skin, "side", "aft", 0, 90));
        var ship = Built(spec, All);
        foreach (var part in ship.Parts.Where(p => p.Node.ParentId != null))
        {
            var (rest, piece) = HullEdits.Lift(ship, part.Id);
            var n = part.Node;
            var back = Built(HullEdits.Put(rest, piece, new HullSpot(n.ParentId!.Value, n.Place, n.ParentPoint, n.Point, n.Along, n.AngleDeg, n.RollDeg), piece.Symmetry), All);
            Assert.That(back.Parts, Has.Count.EqualTo(ship.Parts.Count));
            foreach (var p in ship.Parts)
                Assert.That(back.Parts.Any(q => q.Design == p.Design && (q.Pose.Position - p.Pose.Position).Length < 1e-6), Is.True, p.Design.Name);
        }
    }

    [Test]
    public void Remove_TakesASectionWithItsContents_AndLeavesTheSectionsItHeld()
    {
        var ship = Built(Rocket(), All);
        var after = Built(HullEdits.Remove(ship, 0), All);
        Assert.That(after.Parts.Select(p => p.Design), Is.EqualTo(new[] { Nose }));
        Near(after.Parts[0].Pose.Position, ship.Find(1)!.Pose.Position, "where it was");
        var (rest, piece) = HullEdits.Lift(ship, 0);
        Assert.That(rest.Nodes.Select(n => n.Id), Is.EqualTo(new[] { 1 }));
        Assert.That(piece.Parts.Nodes.Select(n => n.Id), Is.EqualTo(new[] { 0, 2, 3, 4 }));
    }

    [Test]
    public void AutoAdd_PutsEachPartWhereItBelongs()
    {
        var ship = Built(HullEdits.Empty, All);
        ShipHullNode Add(ComponentDesign d, bool expect = true)
        {
            ship = Built(HullEdits.AutoAdd(ship, d, _data, out bool attached), All);
            Assert.That(attached, Is.EqualTo(expect), d.Name);
            return ship.Spec.Nodes[^1];
        }
        Add(Tank, false);
        Add(Body);
        ship = Built(HullEdits.Seat(ship, id => All.First(d => d.UniqueID == id), _data), All);
        Assert.That(ship.Parts.Single(p => p.Design == Tank).Inside, Is.True, "the first section takes in what lay loose");
        Assert.That(Add(Nose) is { Place: ShipHullPlace.End, ParentPoint: "fore" });
        Assert.That(Add(Engine) is { Place: ShipHullPlace.Skin, ParentPoint: "aft", Along: 0 });
        Assert.That(Add(Engine) is { ParentPoint: "aft", Along: > 0 });
        Assert.That(Add(Array(1)).AngleDeg, Is.EqualTo(0));
        Assert.That(Add(Array(1)).AngleDeg, Is.EqualTo(180));
        Assert.That(Add(Sensor) is { Place: ShipHullPlace.Skin, ParentPoint: "side" });
        Add(Short);
        Assert.That(ship.Problems().Concat(ship.Warnings()), Is.Empty);
        Assert.That(ship.Parts.Single(p => p.Design == Nose).Node.ParentId, Is.EqualTo(ship.Parts.Single(p => p.Design == Short).Id), "both ends taken, it goes under the nose");
        Assert.That(Add(Hold).ParentId, Is.EqualTo(ship.Parts.Single(p => p.Design == Body).Id), "in the section with room");
    }

    [Test]
    public void AChangedPartsList_TakesItsHullWithIt()
    {
        var design = Design(Rocket(), 5, false, All);
        design.Components = new() { (Engine, 3), (Tank, 1), (Body, 1), (Nose, 1), (Hold, 1), (Sensor, 1) };
        design.Recalculate(_info);
        var ship = HullAssembly.Of(design, _data)!;
        Assert.That(ship, Is.Not.Null);
        Assert.That(ship.Parts, Has.Count.EqualTo(8));
        Assert.That(ship.Problems().Concat(ship.Warnings()), Is.Empty);

        // The first section given to parts alone takes them in.
        var bare = Design(new ShipHullSpec(new[] { Root(0, Tank), Root(1, Engine) }), 5, false, All);
        bare.Components = new() { (Tank, 1), (Engine, 1), (Body, 1) };
        bare.Recalculate(_info);
        Assert.That(HullAssembly.Of(bare, _data)!.Problems(), Is.Empty);

        // Its body swapped for another: what was in and on it goes in and on that.
        design.Components = new() { (Engine, 1), (Tank, 1), (Part("default-design-hull-body-12-24"), 1), (Nose, 1) };
        design.Recalculate(_info);
        ship = HullAssembly.Of(design, _data)!;
        Assert.That(ship.Parts, Has.Count.EqualTo(4));
        Assert.That(ship.Parts.Single(p => p.Design == Tank).Inside, Is.True);
    }

    [Test]
    public void ListParts_FollowsTheHull_AndKeepsTheRowsOrder()
    {
        var rows = new List<(ComponentDesign design, int count)> { (Hold, 3), (Short, 1), (Body, 1), (Engine, 1), (Body, 4) };
        HullEdits.ListParts(Built(Rocket(End(5, Body, "fore", 1, "aft") with { ParentId = null, ParentPoint = null, Point = null, Loose = new ShipHullPose(0, 90, 0) }), All), rows);
        Assert.That(rows, Is.EqualTo(new[] { (Hold, 1), (Body, 1), (Engine, 1), (Body, 1), (Tank, 1), (Nose, 1) }).Or.EqualTo(new[] { (Hold, 1), (Body, 1), (Engine, 1), (Body, 1), (Nose, 1), (Tank, 1) }));
    }
}
