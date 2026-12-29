using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Ground designs as selected components: where they are placed, the scenes made of them, and what part damage means.</summary>
[TestFixture]
public class GroundSceneTests
{
    ModDataStore _data = null!;

    [SetUp]
    public void Basemod()
    {
        _data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
        RetiredRoster.AddTo(_data);
    }

    GroundTarget Build(string design) => GroundSceneBuilder.Build(_data.GroundDesigns[design], _data);

    static readonly string[] Pieces = { "rifle-soldier", "rifle-soldier-armoured", "tank", "anti-tank-gun", "supply-truck" };

    [TestCaseSource(nameof(Pieces))]
    public void EveryPiece_IsBuiltWhole_WithNoPartOutsideItsShellOrInsideAnother(string id)
    {
        var target = Build(id);
        var scene = target.Scene;
        Assert.That(scene.Kind, Is.EqualTo(SceneKind.GroundUnit));
        Assert.That(target.SimpleScene.Kind, Is.EqualTo(SceneKind.Ship));
        Assert.That(scene.Hull!.BulkheadsXM, Is.Empty);
        Assert.That(scene.Environment, Is.Null);
        Assert.That(scene.Modules!.Select(m => m.SlotId), Is.EquivalentTo(target.Roles.Keys));
        Assert.That(scene.Modules!.All(m => m.HitPoints > 0), Is.True);
        foreach (var zone in Enum.GetValues<HullZone>())
            Assert.That(scene.Geometry3D!.Plates.Any(p => p.Zone == zone), Is.True, $"{zone} has a skin");

        // What is fixed to the outside of a vehicle, such as its smoke dischargers, takes no room in the hull and is not a part that shots meet.
        int placed = target.IsPerson ? _data.BodyPlans["human-body"].Parts.Count
            : _data.GroundDesigns[id].GearIn(_data).Count(c => !c.Outside);
        Assert.That(scene.Geometry3D!.Modules.Count, Is.EqualTo(placed), "every selected component is there");

        var volumes = scene.Geometry3D.Modules;
        var blocks = target.IsPerson ? null : _data.GroundDesigns[id].CustomHull!.Hull.Hull!.Blocks;
        foreach (var v in volumes)
        {
            foreach (double end in new[] { -1.0, 1.0 })
            {
                if (blocks != null)
                {
                    foreach (var (left, up) in new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) })
                    {
                        var corner = v.CenterM + new Vec3d(end * v.HalfExtentsM.X, left * v.HalfExtentsM.Y, up * v.HalfExtentsM.Z);
                        Assert.That(blocks.Any(b => Holds(b, corner)), Is.True, $"{v.SlotId} sticks out at {corner}");
                    }
                    continue;
                }
                var (halfWidth, halfHeight) = Section(scene.Hull, v.CenterM.X + end * v.HalfExtentsM.X);
                double y = Math.Abs(v.CenterM.Y) + v.HalfExtentsM.Y, z = Math.Abs(v.CenterM.Z) + v.HalfExtentsM.Z;
                Assert.That(y / halfWidth, Is.LessThanOrEqualTo(1.001), $"{v.SlotId} sticks out sideways");
                Assert.That(z / halfHeight, Is.LessThanOrEqualTo(1.001), $"{v.SlotId} sticks out up or down");
            }
            if (!target.IsPerson)
                foreach (var other in volumes.Where(o => string.CompareOrdinal(o.SlotId, v.SlotId) > 0))
                    Assert.That(Apart(v, other), Is.True, $"{v.SlotId} and {other.SlotId} overlap");
        }
    }

    static bool Holds(GroundBlockBlueprint block, Vec3d p) => Enumerable.Range(1, block.Levels.Count - 1).Any(i =>
    {
        var (a, b) = (block.Levels[i - 1], block.Levels[i]);
        double t = (p.Z - a.ZM) / (b.ZM - a.ZM);
        double At(Func<GroundLevelBlueprint, double> of) => of(a) + t * (of(b) - of(a));
        return t is > -1e-6 and < 1 + 1e-6 && p.X > At(l => l.RearM) - 1e-6 && p.X < At(l => l.FrontM) + 1e-6 && Math.Abs(p.Y - block.CentreYM) < At(l => l.HalfWidthM) + 1e-6;
    });

    static Vec3d DoubleArea(HullFace face)
    {
        var sum = Vec3d.Zero;
        for (int i = 2; i < face.CornersM.Count; i++)
        {
            Vec3d u = face.CornersM[i - 1] - face.CornersM[0], v = face.CornersM[i] - face.CornersM[0];
            sum += new Vec3d(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
        }
        return sum;
    }

    /// <summary>
    /// On the tube that a heavy tank was before, its slanted corners had the thin plate of roof and belly, by a hair of tilt. Now a side is
    /// what it faces: what leans outward and up on a hull's flank is its side.
    /// </summary>
    [TestCase("light-scout-tank")]
    [TestCase("tank")]
    [TestCase("heavy-tank")]
    [TestCase("anti-tank-gun")]
    [TestCase("supply-truck")]
    public void AVehiclesShell_IsClosed_AndEachFaceIsOfTheSideItFaces(string vehicle)
    {
        var faces = GroundHullShape.Faces(_data.GroundDesigns[vehicle].CustomHull!.Hull.Hull!.Blocks);
        var areas = faces.Select(f => (Face: f, Area: DoubleArea(f))).ToList();
        var sum = areas.Aggregate(Vec3d.Zero, (s, f) => s + f.Area);
        Assert.That(sum.Dot(sum), Is.LessThan(1e-9), "closed");
        Assert.That(areas.Sum(f => f.Face.CornersM[0].Dot(f.Area)), Is.GreaterThan(0), "inside in");
        foreach (var (face, area) in areas)
        {
            var facing = face.Zone switch { HullZone.Bow => area.X, HullZone.Stern => -area.X, HullZone.Dorsal => area.Z, HullZone.Ventral => -area.Z, _ => Math.Abs(area.Y) };
            Assert.That(facing, Is.GreaterThan(0), face.Name);
            if (face.Zone is HullZone.Dorsal or HullZone.Ventral)
                Assert.That((area.X, area.Y), Is.EqualTo((0.0, 0.0)), face.Name + " is level");
        }
    }

    /// <summary>What shows more is spotted from further, what is quiet from nearer, and optics see further.</summary>
    [Test]
    public void Size_MakesAUnitEasyToSpot_AndOpticsMakeItSpotFurther()
    {
        var runner = new ClashRunner(_data, new DuelTables(), null!);
        ClashRunner.Piece Of(string design) => runner.PieceOf(design);
        TestContext.Out.WriteLine(string.Join("\n", _data.GroundDesigns.Keys.Select(d => $"{d}: seen {Of(d).Visibility:0.00}, sees {Of(d).Sight:0.00}, {Of(d).FrontM2:0.0} and {Of(d).SideM2:0.0} m2")));
        Assert.That(Of("rifle-soldier").Visibility, Is.EqualTo(1).Within(0.05));
        Assert.That(Of("tank").Visibility, Is.EqualTo(2.6).Within(0.2));
        Assert.That(new[] { "rifle-soldier", "anti-tank-gun", "light-scout-tank", "heavy-tank" }.Select(d => Of(d).Visibility), Is.Ordered.Ascending);
        Assert.That((Of("tank").Sight, Of("light-scout-tank").Sight), Is.EqualTo((1.25, 1.7)));
        // With a part whose data say that it is spotted from nearer.
        double low = Of("light-scout-tank").Visibility;
        _data.GroundComponents["scout-optics"].SpottedShare = 0.75;
        Assert.That(new ClashRunner(_data, new DuelTables(), null!).PieceOf("light-scout-tank").Visibility, Is.EqualTo(low * 0.75).Within(1e-9));
    }

    /// <summary>Nothing of a turret's floor or of the deck under it is left between turret and hull.</summary>
    [Test]
    public void WhereOneBlockStandsOnAnother_ThereIsNoPlateBetweenThem()
    {
        GroundBlockBlueprint Block(string name, double z0, double z1, double x0, double x1, double y) => new()
        {
            Name = name, Levels = { new GroundLevelBlueprint { ZM = z0, RearM = x0, FrontM = x1, HalfWidthM = y }, new GroundLevelBlueprint { ZM = z1, RearM = x0, FrontM = x1, HalfWidthM = y } },
        };
        double Area(List<HullFace> faces, string name) => faces.Where(f => f.Name == name).Sum(f => Math.Sqrt(DoubleArea(f).Dot(DoubleArea(f))) / 2);
        var faces = GroundHullShape.Faces(new[] { Block("hull", 0, 1, -3, 3, 1), Block("turret", 1, 2, -1, 1, 0.5), Block("box", 0, 1, 3, 4, 2) });
        Assert.That(Area(faces, "hull roof"), Is.EqualTo(12 - 2).Within(1e-9));
        Assert.That(Area(faces, "turret belly"), Is.Zero);
        Assert.That(Area(faces, "turret roof"), Is.EqualTo(2).Within(1e-9));
        Assert.That(Area(faces, "hull front"), Is.Zero, "the box stands against all of it");
        Assert.That(Area(faces, "box rear"), Is.EqualTo(4 - 2).Within(1e-9));
        Assert.Throws<ArgumentException>(() => GroundHullShape.Faces(new[] { Block("flat", 1, 1, 0, 1, 1) }));
    }

    static bool Apart(ModuleVolume3D a, ModuleVolume3D b)
    {
        var d = a.CenterM - b.CenterM;
        var h = a.HalfExtentsM + b.HalfExtentsM;
        return Math.Abs(d.X) > h.X - 1e-9 || Math.Abs(d.Y) > h.Y - 1e-9 || Math.Abs(d.Z) > h.Z - 1e-9;
    }

    static (double, double) Section(HullBody3D hull, double x)
    {
        for (int i = 1; i < hull.Stations.Count; i++)
        {
            var (a, b) = (hull.Stations[i - 1], hull.Stations[i]);
            if (x < a.XM - 1e-9 || x > b.XM + 1e-9)
                continue;
            double t = (x - a.XM) / (b.XM - a.XM);
            return (a.HalfWidthM + t * (b.HalfWidthM - a.HalfWidthM), a.HalfHeightM + t * (b.HalfHeightM - a.HalfHeightM));
        }
        Assert.Fail($"{x} m is outside the shell");
        return default;
    }

    [Test]
    public void ComponentsFillTheFirstBayWithRoom_InTheOrderSelected_AndOnesThatDoNotFitAreNamed()
    {
        GroundComponentBlueprint Box(string id, GroundComponentKind kind, double l, double w, double h)
            => new() { UniqueID = id, Name = id, Kind = kind, SizeM = new[] { l, w, h } };
        var hull = new GroundHullBlueprint
        {
            Bays =
            {
                new GroundBayBlueprint { Id = "small", Accepts = { GroundComponentKind.Cargo }, CentreM = new[] { 5.0, 0, 0 }, SizeM = new[] { 1.0, 1, 1 } },
                new GroundBayBlueprint { Id = "big", Accepts = { GroundComponentKind.Cargo, GroundComponentKind.Engine }, SizeM = new[] { 2.0, 2, 2 } },
            },
        };
        var crate = Box("crate", GroundComponentKind.Cargo, 1, 1, 1);
        var placed = GroundPlacer.Place(hull, Enumerable.Repeat(crate, 8).ToList());
        Assert.That(placed.Select(p => p.BayId), Is.EqualTo(new[] { "small", "big", "big", "big", "big", "big", "big", "big" }));
        Assert.That(placed.Select(p => p.SlotId), Is.EqualTo(Enumerable.Range(1, 8).Select(n => "crate." + n)));
        // Front row from the left, then the row behind, then the next layer; the last stands alone, so in the middle.
        Assert.That(placed.Skip(1).Select(p => p.CentreM), Is.EqualTo(new[]
        {
            new Vec3d(0.5, 0.5, -0.5), new Vec3d(0.5, -0.5, -0.5), new Vec3d(-0.5, 0.5, -0.5), new Vec3d(-0.5, -0.5, -0.5),
            new Vec3d(0.5, 0.5, 0.5), new Vec3d(0.5, -0.5, 0.5), new Vec3d(-0.5, 0, 0.5),
        }));

        var full = Assert.Throws<ArgumentException>(() => GroundPlacer.Place(hull, Enumerable.Repeat(crate, 10).ToList()));
        Assert.That(full!.Message, Does.Contain("crate.10"));
        var large = Box("large", GroundComponentKind.Engine, 3, 1, 1);
        Assert.That(Assert.Throws<ArgumentException>(() => GroundPlacer.Place(hull, new[] { large }))!.Message, Does.Contain("large.1"));
    }

    [Test]
    public void WhatCannotBeBuilt_SaysWhy()
    {
        string Error(Action<GroundDesignBlueprint> change, string from)
        {
            var design = _data.GroundDesigns[from];
            var changed = new GroundDesignBlueprint { UniqueID = "changed", Species = design.Species, Components = design.Components.ToList(), CustomHull = design.CustomHull, Fittings = design.Fittings };
            change(changed);
            return Assert.Throws<ArgumentException>(() => GroundSceneBuilder.Build(changed, _data))!.Message;
        }
        Assert.That(Error(d => d.Species = "species-xenos", "rifle-soldier"), Does.Contain("species-xenos").And.Contain("cannot raise infantry"));
        Assert.That(GroundSceneBuilder.BodyPlanOf("species-xenos", _data), Is.Null, "no hidden human default");
        Assert.That(GroundSceneBuilder.BodyPlanOf("species-human", _data), Is.Not.Null);
        Assert.That(Error(d => d.Components.Add("tank-engine"), "rifle-soldier"), Does.Contain("Tank engine"));
        Assert.That(Error(d => d.Components.Add("helmet"), "tank"), Does.Contain("Helmet"));
        Assert.That(Error(d => d.CustomHull = null, "tank"), Does.Contain("one hull"));
        Assert.That(Error(d => d.Components.Add("nonsense"), "tank"), Does.Contain("nonsense"));
        Assert.That(Error(d => d.Components.Add("tank-engine"), "tank"), Does.Contain("Tank engine has no place in the hull"));
    }

    [Test]
    public void WornArmour_GoesOverTheSkin_OnlyWhereItIsWorn()
    {
        string Layers(string design, HullZone zone) => string.Join(" ", Build(design).Scene.Geometry3D!.Plates.Where(p => p.Zone == zone)
            .OrderBy(p => p.Layer).Select(p => p.MaterialKey));
        Assert.That(Layers("rifle-soldier", HullZone.Dorsal), Is.EqualTo("cloth human-skin"));
        Assert.That(Layers("rifle-soldier", HullZone.Stern), Is.EqualTo("cloth human-skin"), "the uniform is all over");
        // From the feet up: the plates are on the chest, the vest goes on down to the belly, and the helmet is on the skull, not on the face, neck and shoulders.
        var armoured = Build("rifle-soldier-armoured").Scene.Geometry3D!.Plates.ToArray();
        Assert.That(new[] { 0.5, 0.9, 1.0, 1.25 }.Select(h => At(armoured, h, HullZone.Dorsal)), Is.EqualTo(new[] { "cloth human-skin", "cloth human-skin", "aramid cloth human-skin", "hard-steel aramid cloth human-skin" }));
        Assert.That(new[] { 1.45, 1.55, 1.61, 1.7 }.Select(h => At(armoured, h, HullZone.Bow)), Is.EqualTo(new[] { "cloth human-skin", "cloth human-skin", "cloth human-skin", "aramid cloth human-skin" }));
        Assert.That(new[] { 0.5, 1.25 }.Select(h => At(armoured, h, HullZone.Broadside)), Is.EqualTo(new[] { "cloth human-skin", "aramid cloth human-skin" }));
        Assert.That(At(armoured, 0, HullZone.Stern), Is.EqualTo("cloth human-skin"), "nothing on the feet");
    }

    /// <summary>What is over the skin at a height, outermost first.</summary>
    static string At(ArmorPlate3D[] plates, double height, HullZone zone)
    {
        var on = plates.Where(p => p.Zone == zone && p.FromXM <= height && p.ToXM >= height).ToList();
        return string.Join(" ", (on.Count > 0 ? on : plates.Where(p => p.Zone == zone && p.FromXM == null)).OrderBy(p => p.Layer).Select(p => p.MaterialKey));
    }

    /// <summary>The brain is wider and deeper than it is high, and under the helmet. Areas begin and end at stations, for the damage engine armours whole facets, and share no place.</summary>
    [Test]
    public void TheBody_HasItsAreasAtItsStations_AndTheBrainUnderTheHelmet()
    {
        var body = _data.BodyPlans["human-body"];
        var stretches = body.Areas.SelectMany(a => a.Stretches).ToList();
        Assert.That(stretches.SelectMany(s => new[] { s.FromM, s.ToM }).Distinct(), Is.SubsetOf(body.Stations.Select(s => s.XM)));
        foreach (var (a, i) in stretches.Select((s, i) => (s, i)))
            Assert.That(stretches.Skip(i + 1).Any(b => a.FromM < b.ToM && b.FromM < a.ToM && a.Zones.Intersect(b.Zones).Any()), Is.False, a.Name);
        var brain = body.Parts.Single(p => p.Id == "brain");
        Assert.That(brain.SizeM[0], Is.LessThan(0.9 * Math.Min(brain.SizeM[1], brain.SizeM[2])));
        var head = body.Areas.Single(a => a.Id == "head").Stretches.Single();
        Assert.That((brain.CentreM[0] - brain.SizeM[0] / 2, brain.CentreM[0] + brain.SizeM[0] / 2), Is.EqualTo((head.FromM, 1.76)).Within(1e-9));
        var chest = body.Areas.Single(a => a.Id == "chest").Stretches.Single();
        var heart = body.Parts.Single(p => p.Id == "heart-lungs");
        Assert.That(chest.FromM <= heart.CentreM[0] - heart.SizeM[0] / 2 && chest.ToM >= heart.CentreM[0] + heart.SizeM[0] / 2, Is.True, "the plates cover heart and lungs");
    }

    /// <summary>Head, chest, belly, arms and legs apart (contract 1.10.0). What names no area is in one piece.</summary>
    [Test]
    public void ArmourOnAnArea_IsOnThatStretchOfTheBody_AndNowhereElse()
    {
        ArmorPlate3D[] Plates(params string[] worn) => GroundSceneBuilder.Build(new GroundDesignBlueprint
        {
            UniqueID = "worn", Species = "species-human", Components = worn.Append("uniform").Append("rifle").Append("rifle-magazines").ToList(),
        }, _data).Scene.Geometry3D!.Plates.ToArray();
        Assert.That(Plates().All(p => p.FromXM == null && p.ToXM == null), Is.True);

        var chest = Plates("chest-plates");
        Assert.That(At(chest, 1.25, HullZone.Dorsal), Is.EqualTo("hard-steel cloth human-skin"));
        Assert.That(At(chest, 1.25, HullZone.Broadside), Is.EqualTo("cloth human-skin"));
        Assert.That(At(chest, 0.5, HullZone.Dorsal), Is.EqualTo("cloth human-skin"));
        Assert.That(At(chest, 1.7, HullZone.Bow), Is.EqualTo("cloth human-skin"));

        var all = Plates("heavy-helmet", "chest-vest", "limb-plates");
        Assert.That(At(all, 1.7, HullZone.Bow), Is.EqualTo("hard-steel aramid cloth human-skin"));
        Assert.That(At(all, 1.25, HullZone.Dorsal), Is.EqualTo("aramid cloth human-skin"));
        Assert.That(At(all, 1.25, HullZone.Broadside), Is.EqualTo("hard-steel cloth human-skin"), "the arms");
        Assert.That(At(all, 0.5, HullZone.Ventral), Is.EqualTo("hard-steel cloth human-skin"), "the legs");

        // The Simple engine's cut is through the torso, so it has the chest's plates and the arms'.
        SceneBlock Simple(string side, params string[] worn) => GroundSceneBuilder.Build(new GroundDesignBlueprint { UniqueID = "worn", Species = "species-human", Components = worn.Append("uniform").ToList() }, _data)
            .SimpleScene.Slices[0].Blocks.Single(b => b.SlotId.EndsWith(side));
        Assert.That(Simple("front", "chest-plates").ThicknessM, Is.EqualTo(Simple("front", "rifle-plates").ThicknessM).Within(1e-9));
        Assert.That(Simple("front", "limb-plates").ThicknessM, Is.EqualTo(Simple("front").ThicknessM).Within(1e-9));
        Assert.That(Simple("left", "limb-plates").MaterialKey, Is.EqualTo("hard-steel"));

        _data.GroundComponents["chest-plates"].Layers[0].Area = "tail";
        Assert.That(Assert.Throws<ArgumentException>(() => Plates("chest-plates"))!.Message, Does.Contain("no area 'tail'"));
    }

    [Test]
    public void TheSceneHash_FollowsWhatIsInTheDesign()
    {
        string tank = Build("tank").Scene.SceneHash;
        Assert.That(Build("tank").Scene.SceneHash, Is.EqualTo(tank));
        _data.ParticleMaterials["aramid"].Density += 1;
        Assert.That(Build("tank").Scene.SceneHash, Is.EqualTo(tank), "a material the tank does not have");
        _data.ParticleMaterials["armour-steel"].TensileStrength += 1;
        string stronger = Build("tank").Scene.SceneHash;
        Assert.That(stronger, Is.Not.EqualTo(tank));
        _data.GroundDesigns["tank"].Components.Remove("shell-rack-75mm-he");
        Assert.That(Build("tank").Scene.SceneHash, Is.Not.EqualTo(stronger));
    }

    [Test]
    public void PartDamage_BecomesConditions_ByTheRules()
    {
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        GroundCondition Of(string design, params (string Slot, float Health)[] hits) => GroundConditions.Classify(Build(design),
            hits.Select(h => new ComponentDamage(h.Slot, 1, h.Health, h.Health <= 0)).ToList(), rules);

        Assert.That(Of("rifle-soldier"), Is.EqualTo(GroundCondition.NoEffect));
        Assert.That(Of("rifle-soldier", ("abdomen", 0.95f)), Is.EqualTo(GroundCondition.NoEffect), "a scratch");
        Assert.That(Of("rifle-soldier", ("abdomen", 0f)), Is.EqualTo(GroundCondition.CrewHurt));
        Assert.That(Of("rifle-soldier", ("left-arm", 0.1f)), Is.EqualTo(GroundCondition.CrewHurt | GroundCondition.WeaponOut));
        Assert.That(Of("rifle-soldier", ("right-leg", 0.1f)), Is.EqualTo(GroundCondition.CrewHurt | GroundCondition.MobilityOut));
        Assert.That(Of("rifle-soldier", ("heart-lungs", 0.1f)), Is.EqualTo(GroundCondition.CrewHurt | GroundCondition.Out));

        Assert.That(Of("tank", ("tank-track.1", 0.5f)), Is.EqualTo(GroundCondition.MobilityOut));
        Assert.That(Of("tank", ("tank-gun-75mm.1", 0.5f)), Is.EqualTo(GroundCondition.WeaponOut));
        Assert.That(Of("tank", ("coaxial-machine-gun.1", 0f), ("machine-gun-belts.1", 0f)), Is.EqualTo(GroundCondition.NoEffect), "it still has its main gun");
        Assert.That(Of("tank", ("crewman.1", 0f)), Is.EqualTo(GroundCondition.CrewHurt));
        Assert.That(Of("tank", ("crewman.1", 0f), ("crewman.2", 0f), ("crewman.3", 0f), ("crewman.4", 0f)), Is.EqualTo(GroundCondition.CrewHurt | GroundCondition.Out));
        Assert.That(Of("tank", ("shell-rack-75mm-he.1", 0f)), Is.EqualTo(GroundCondition.NoEffect), "the rack is gone, nothing else is");
        Assert.That(Of("tank", ("shell-rack-75mm-he.1", 0f), ("crewman.1", 0f), ("crewman.2", 0f), ("tank-gun-75mm.1", 0f), ("tank-engine.1", 0f)),
            Is.EqualTo(GroundCondition.CrewHurt | GroundCondition.WeaponOut | GroundCondition.MobilityOut | GroundCondition.Out | GroundCondition.Catastrophic));

        Assert.That(GroundConditions.Add(GroundCondition.CrewHurt, GroundCondition.WeaponOut), Is.EqualTo(GroundCondition.CrewHurt | GroundCondition.WeaponOut));
        Assert.That(GroundConditions.Add(GroundCondition.CrewHurt, GroundCondition.CrewHurt), Is.EqualTo(GroundCondition.CrewHurt | GroundCondition.Out));
    }

    /// <summary>Contract 1.9.0 is optional: a scene built as before 1.9.0 says nothing new.</summary>
    [Test]
    public void AnOldScene_IsAShip_WithNothingNewSaid()
    {
        var scene = new ShipScene("s", 1, "h", Array.Empty<MaterialProfile>(), Array.Empty<SceneSlice>(), 0.1);
        Assert.That(scene.Kind, Is.EqualTo(SceneKind.Ship));
        Assert.That(new HullBody3D(1, 1, 1, Array.Empty<HullStation>()).BulkheadsXM, Is.Null);
        Assert.That(new SceneModule("s", "d", "n", ModuleRole.Other, 1, 1, 0, ModuleMount.Internal, Array.Empty<ModuleRole>()).HitPoints, Is.Null);
        Assert.That(new KineticHit(new ImpactGeometry(null, Vec3d.Zero, Vec3d.Fore), 1, Vec3d.Fore).IsFragment, Is.False);
    }
}
