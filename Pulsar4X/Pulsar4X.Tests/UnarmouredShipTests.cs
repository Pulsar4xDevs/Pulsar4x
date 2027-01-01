using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// ADA-410: a design with its armour at 0 is an ordinary, lighter design, drawn with no hull: its parts bare on a spine truss, its
/// livery on the fuel tanks and cargo bays.
/// </summary>
[TestFixture]
public class UnarmouredShipTests
{
    FactionInfoDB _info = null!;
    Entity _faction = null!;
    ModDataStore _data = null!;
    Game _game = null!;

    [OneTimeSetUp]
    public void NewGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        _game = created.Game;
        _faction = created.Faction;
        _info = created.Faction.Blob<FactionInfoDB>();
        _data = created.Game.StartingGameData;
    }

    static readonly string[] Names = { "Tanker", "Freighter", "Cargo Courier", "Sanctum Adroit Gunship" };

    ShipDesign Design(string name, float thickness)
    {
        var stock = _info.ShipDesigns.Values.Single(d => d.Name == name);
        var design = new ShipDesign(_info, name, stock.Components, (stock.Armor.type, thickness));
        design.GetOrCreateLayout(_data);
        return design;
    }

    static IEnumerable<int> Of(Mesh3D mesh, params ExternalPartKind[] kinds)
        => Enumerable.Range(0, mesh.TriangleCount).Where(t => kinds.Contains((ExternalPartKind)mesh.Parts[t]));

    [TestCaseSource(nameof(Names))]
    public void NoArmour_IsAValidDesign_LighterByItsArmour(string name)
    {
        ShipDesign bare = Design(name, 0), armoured = Design(name, 3);
        Assert.That(bare.IsUnarmoured, Is.True);
        Assert.That(armoured.IsUnarmoured, Is.False);
        Assert.That(ShipDesign.GetArmorMass(bare.DamageProfileDB, _info.Data.CargoGoods, _data), Is.EqualTo(0));
        double parts = bare.Components.Sum(c => (double)c.design.MassPerUnit * c.count);
        Assert.That(bare.MassPerUnit, Is.EqualTo(parts + bare.SupportMassKg).Within(1), "nothing added for having no hull");
        Assert.That(armoured.MassPerUnit, Is.GreaterThan(bare.MassPerUnit));
        Assert.That(bare.ValidateLayout(_data).Errors.Select(e => e.ToString()), Is.EquivalentTo(armoured.ValidateLayout(_data).Errors.Select(e => e.ToString())));
        Assert.That(ShipSceneBuilder.BuildForDesign(bare, _data)!.Geometry3D!.Plates, Is.Empty);
    }

    [Test]
    public void NoArmour_ShipIsBuilt_WithAFiniteMass()
    {
        var planet = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>())
            .Select(c => c.Blob<Pulsar4X.Colonies.ColonyInfoDB>().PlanetEntity).First();
        var ship = ShipFactory.CreateShip(Design("Tanker", 0), _faction, planet, "Bare Tanker");
        double mass = ship.Blob<Pulsar4X.Galaxy.MassVolumeDB>().MassDry;
        Assert.That(double.IsFinite(mass) && mass > 0, Is.True, $"{mass}");
    }

    /// <summary>The designers' 3D view: no hull plates and none of the hatches cut in them, every part still there, and a truss.</summary>
    [TestCaseSource(nameof(Names))]
    public void NoArmour_DesignModel_HasNoHull_AndATruss(string name)
    {
        var design = Design(name, 0);
        var model = DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, _data)!);
        Assert.That(model.Plates, Is.Empty);
        Assert.That(model.Modules.Select(m => m.SlotId), Is.SupersetOf(design.Layout!.Slots.Select(s => s.SlotId)));
        var truss = model.Modules.Single(m => m.SlotId == SpineTruss.SlotId);
        Assert.That(truss.Solids!, Has.Count.GreaterThan(20));
        Assert.That(truss.Max.X - truss.Min.X, Is.GreaterThan(0.5 * model.LengthM), "it runs down most of the ship");
        foreach (var s in truss.Solids!)
            Assert.That(double.IsFinite(s.Solid.CenterM.X + s.Solid.AxisM.X + s.Solid.LengthM) && s.Solid.LengthM > 0, Is.True);
        Assert.That(DesignModel3D.From(ShipSceneBuilder.BuildForDesign(Design(name, 3), _data)!).Modules.Any(m => m.SlotId == SpineTruss.SlotId), Is.False, "armoured: none");
    }

    /// <summary>
    /// Item 47 R3: the truss is routed round the parts: no bar of it runs through a part's solids, on the stock ships with no armour.
    /// Each bar is probed at 40 points down its middle, its ends (where it meets a part's skin) left out by its own thickness.
    /// </summary>
    [TestCaseSource(nameof(Names))]
    public void NoArmour_TheTruss_PassesThroughNoPart(string name)
    {
        var model = DesignModel3D.From(ShipSceneBuilder.BuildForDesign(Design(name, 0), _data)!);
        var parts = model.Modules.Where(m => m.SlotId != SpineTruss.SlotId && !ShipSupports.IsSupportSlot(m.SlotId) && m.Solids != null)
            .SelectMany(m => m.Solids!.Where(s => !s.IsContents && s.Solid.Form is SolidForm.Cuboid or SolidForm.Cylinder && s.Solid.BendM == null)
                .Select(s => (m.SlotId, Body: new ShipMapModels.Hider(s.Solid)))).ToList();
        var truss = model.Modules.Single(m => m.SlotId == SpineTruss.SlotId);
        var through = new List<string>();
        foreach (var bar in truss.Solids!.Select(s => s.Solid))
        {
            var axis = new Vector3((float)bar.AxisM.X, (float)bar.AxisM.Y, (float)bar.AxisM.Z);
            var middle = new Vector3((float)bar.CenterM.X, (float)bar.CenterM.Y, (float)bar.CenterM.Z);
            double end = Math.Min(0.45, bar.WidthM / bar.LengthM);
            for (int i = 0; i <= 40; i++)
            {
                double t = end + (1 - 2 * end) * i / 40 - 0.5;
                var p = middle + axis * (float)(t * bar.LengthM);
                if (parts.FirstOrDefault(b => b.Body.Inside(p)) is { SlotId: { } slot })
                {
                    through.Add($"bar at {bar.CenterM} through {slot}");
                    break;
                }
            }
        }
        Assert.That(through, Is.Empty);
        Assert.That(truss.Solids!, Has.Count.GreaterThan(20), "the truss is still there");
    }

    /// <summary>The map's and the livery preview's model, near and far: no hull, the parts it would hide, and the truss.</summary>
    [TestCaseSource(nameof(Names))]
    public void NoArmour_MapModel_ShowsThePartsBare(string name)
    {
        var model = ShipMapModels.Of(Design(name, 0), _data)!;
        Assert.That(model.Coarse.TriangleCount, Is.LessThan(model.Fine.TriangleCount));
        foreach (var mesh in new[] { model.Coarse, model.Fine })
        {
            Assert.That(mesh.Parts.Any(ShipMapModel.IsArmour), Is.False, "no hull and no doors in it");
            foreach (var kind in new[] { ExternalPartKind.Truss, ExternalPartKind.Tank, ExternalPartKind.Cargo, ExternalPartKind.Habitat, ExternalPartKind.Engine, ExternalPartKind.Reactor })
                Assert.That(Of(mesh, kind), Is.Not.Empty, kind.ToString());
            Assert.That(mesh.Points.Concat(mesh.Normals).All(float.IsFinite), Is.True);
            Assert.That(mesh.Triangles.Max(), Is.LessThan(mesh.Points.Length / 3));
        }
    }

    /// <summary>Armour put back on a design, its layout kept, puts the hull back, and taking it off again shows the parts.</summary>
    [Test]
    public void ArmourOnAndOff_ChangesTheModel_EvenWithTheSameLayout()
    {
        var design = Design("Tanker", 0);
        var layout = design.Layout;
        var bare = ShipMapModels.Of(design, _data)!;
        design.Armor = (design.Armor.type, 3);
        Assert.That(design.Layout, Is.SameAs(layout));
        var armoured = ShipMapModels.Of(design, _data)!;
        Assert.That(armoured.Fine.Parts, Has.Some.EqualTo(ShipMapModel.Hull));
        Assert.That(armoured.Fine.Parts.Any(p => (ExternalPartKind)p is ExternalPartKind.Tank or ExternalPartKind.Truss), Is.False);
        design.Armor = (design.Armor.type, 0);
        Assert.That(ShipMapModels.Of(design, _data), Is.SameAs(bare));
    }

    /// <summary>With no skin to be on, a tank's refuelling node is on the tank.</summary>
    [Test]
    public void RefuellingNodes_AreOnTheTanks()
    {
        var model = ShipMapModels.Of(Design("Tanker", 0), _data)!;
        var fuel = model.DockingPoints.Where(p => p.Fuel).ToList();
        Assert.That(fuel, Is.Not.Empty);
        var corners = Of(model.Fine, ExternalPartKind.Tank).SelectMany(t => new[] { 3 * t, 3 * t + 1, 3 * t + 2 }).Select(i => 3 * model.Fine.Triangles[i])
            .Select(v => new Vector2(model.Fine.Points[v], model.Fine.Points[v + 1])).ToList();
        foreach (var p in fuel)
            Assert.That(corners.Where(c => Math.Abs(c.X - p.X) < 2).Max(c => p.Side * c.Y), Is.EqualTo(p.Side * p.HullY!.Value).Within(0.1), $"{p}");
    }

    [Test]
    public void BareParts_HaveTheirOwnTiles()
    {
        Assert.That(ShipSkin.TileOf((byte)ExternalPartKind.Tank), Is.EqualTo(ShipTile.Shell));
        Assert.That(ShipSkin.TileOf((byte)ExternalPartKind.Cargo), Is.EqualTo(ShipTile.Cargo));
        Assert.That(ShipSkin.TileOf((byte)ExternalPartKind.Habitat), Is.EqualTo(ShipTile.Habitat));
        Assert.That(ShipSkin.TileOf((byte)ExternalPartKind.Truss), Is.EqualTo(ShipTile.Frame));
        Assert.That(ShipSkin.TileOf((byte)ExternalPartKind.Reactor), Is.EqualTo(ShipTile.Machined));
    }

    /// <summary>Whatever the pattern, the livery is on tanks and cargo bays and on nothing else, and lies on the bare pieces.</summary>
    [Test]
    public void Livery_IsOnTheTanksAndCargoBays_AndNothingElse([ValueSource(nameof(Names))] string name, [Values] LiveryPattern pattern)
    {
        var mesh = ShipMapModels.Of(Design(name, 0), _data)!.Fine;
        var skin = ShipSkin.For(mesh);
        var livery = ShipLivery.Of(3) with { Pattern = pattern };
        var paint = skin.Livery(livery);
        var painted = Enumerable.Range(0, mesh.TriangleCount).Where(t => paint.On(t).Length > 0).ToList();
        Assert.That(painted.Select(t => (ExternalPartKind)mesh.Parts[t]).Distinct(), Is.EquivalentTo(new[] { ExternalPartKind.Tank, ExternalPartKind.Cargo }));
        foreach (int t in painted)
        {
            var n = new Vector3(mesh.Normals[3 * t], mesh.Normals[3 * t + 1], mesh.Normals[3 * t + 2]);
            var at = skin.Bare.On(t)[0].A.At;
            foreach (var piece in paint.On(t))
            {
                Assert.That(piece.Tile, Is.EqualTo(skin.Bare.On(t)[0].Tile), "the tank's own surface shows through");
                Assert.That(Vector3.Dot(piece.B.At - at, n), Is.EqualTo(0).Within(0.01), "in the triangle's plane");
            }
        }
        // The code is on a tank and on a cargo bay: its plate and strokes are the last paint.
        float Area(ShipLivery l) => skin.Livery(l).Pieces.Sum(p => Vector3.Cross(p.B.At - p.A.At, p.C.At - p.A.At).Length() / 2);
        Assert.That(Area(livery with { Code = "WWWW" }), Is.Not.EqualTo(Area(livery with { Code = "1" })).Within(0.01), "the code is drawn");
    }

    /// <summary>The chosen hull colour is the tanks' and bays', the truss keeps its own.</summary>
    [Test]
    public void OwnersColour_IsOnTheTanks_NotTheTruss()
    {
        var mesh = ShipMapModels.Of(Design("Tanker", 0), _data)!.Fine;
        SDL3.SDL.Vertex[] Drawn((byte, byte, byte) primary, params ExternalPartKind[] kinds)
        {
            var keep = Of(mesh, kinds).ToArray();
            var only = new Mesh3D(mesh.Points, keep.SelectMany(k => mesh.Triangles.Skip(3 * k).Take(3)).ToArray(), keep.SelectMany(k => mesh.Normals.Skip(3 * k).Take(3)).ToArray(), keep.Select(k => mesh.Parts[k]).ToArray());
            var renderer = new ShipModelRenderer();
            renderer.Build(only, 0.3, 10, 500, 400, 0.6, 0, 0, (206, 208, 204), (90, 175, 255), 1, livery: ShipLivery.Of(3) with { Primary = primary });
            return renderer.Vertices.ToArray();
        }
        Assert.That(Drawn((200, 0, 0), ExternalPartKind.Tank, ExternalPartKind.Cargo).All(v => v.Color.R > 0 && v.Color.G == 0 && v.Color.B == 0), Is.True);
        Assert.That(Drawn((200, 0, 0), ExternalPartKind.Truss), Is.EqualTo(Drawn((0, 200, 0), ExternalPartKind.Truss)));
    }

    /// <summary>
    /// On the map the painted faces of habitats, tanks and holds are in the hull's colour, the faction's or the one its owner chose; an
    /// engine's faces, and metal, glass and lights anywhere, keep the designer's colours whatever the hull's.
    /// </summary>
    [Test]
    public void PaintedFaces_TakeTheHullColour_EnginesMetalAndGlassKeepTheirs()
    {
        var hulledKinds = new HashSet<ExternalPartKind>();
        int engines = 0, plain = 0;
        foreach (var name in Names)
        {
            var mesh = ShipMapModels.Of(Design(name, 0), _data)!.Fine;
            var colours = mesh.Colours!;
            bool Painted(int t) => MeshColour.Face(colours[t]) == MeshColour.Body;
            var hulled = Enumerable.Range(0, mesh.TriangleCount).Where(t => Painted(t) && MeshColour.Shade(colours[t]) == 0
                && (ExternalPartKind)mesh.Parts[t] is ExternalPartKind.Habitat or ExternalPartKind.Tank or ExternalPartKind.Cargo).ToList();
            var kept = Enumerable.Range(0, mesh.TriangleCount).Where(t => colours[t] != 0
                && (!Painted(t) || (ExternalPartKind)mesh.Parts[t] is ExternalPartKind.Engine)).ToList();
            hulledKinds.UnionWith(hulled.Select(t => (ExternalPartKind)mesh.Parts[t]));
            engines += kept.Count(t => (ExternalPartKind)mesh.Parts[t] == ExternalPartKind.Engine);
            plain += kept.Count(t => !Painted(t));
            foreach (var livery in new[] { null, ShipLivery.Of(3) with { Primary = (200, 40, 30) } })
                // As the same triangles of a bare tank with no colour of their own, which is drawn in the hull's colour.
                Assert.That(Drawn(Only(mesh, hulled, true), (206, 208, 204), livery), Is.EqualTo(Drawn(Only(mesh, hulled, false), (206, 208, 204), livery)), name);
            Assert.That(Drawn(Only(mesh, kept, true), (30, 40, 200), ShipLivery.Of(3) with { Primary = (200, 40, 30) }),
                Is.EqualTo(Drawn(Only(mesh, kept, true), (206, 208, 204), null)), name);
        }
        Assert.That(hulledKinds, Is.SupersetOf(new[] { ExternalPartKind.Habitat, ExternalPartKind.Tank, ExternalPartKind.Cargo }));
        Assert.That(engines, Is.GreaterThan(0));
        Assert.That(plain, Is.GreaterThan(0));

        // Without the Backed mark, which changes only the order the faces are drawn in, so both copies sort alike.
        static Mesh3D Only(Mesh3D mesh, List<int> keep, bool ownColours)
            => new(mesh.Points, keep.SelectMany(k => mesh.Triangles.Skip(3 * k).Take(3)).ToArray(), keep.SelectMany(k => mesh.Normals.Skip(3 * k).Take(3)).ToArray(),
                keep.Select(k => ownColours ? mesh.Parts[k] : (byte)ExternalPartKind.Tank).ToArray())
            { Colours = ownColours ? keep.Select(k => mesh.Colours![k] & ~MeshColour.Backed).ToArray() : null };
        static SDL3.SDL.Vertex[] Drawn(Mesh3D mesh, (byte, byte, byte) hull, ShipLivery? livery)
        {
            var renderer = new ShipModelRenderer();
            renderer.Build(mesh, 0.3, 10, 500, 400, 0.6, 0, 0, hull, (90, 175, 255), 1, livery: livery);
            return renderer.Vertices.ToArray();
        }
    }

    /// <summary>A hurt bare ship has no skin for the marks, but is sooted over; nothing throws.</summary>
    [Test]
    public void Damage_SootsABareShip()
    {
        var mesh = ShipMapModels.Of(Design("Tanker", 0), _data)!.Fine;
        double Light(ShipDamage? damage)
        {
            var renderer = new ShipModelRenderer();
            renderer.Build(mesh, 0.3, 10, 500, 400, 0.6, 0, 0, (206, 208, 204), (90, 175, 255), 1, skin: ShipSkin.For(mesh), damage: damage);
            return renderer.Vertices.ToArray().Average(v => v.Color.G);
        }
        Assert.That(Light(new ShipDamage(5, null, 0.3)), Is.LessThan(Light(null)));
    }

    /// <summary>A box's flat sides are measured along them: S halfway up a side is halfway between its corners' (it was by angle).</summary>
    [Test]
    public void BoxFrame_MeasuresAlongItsSides()
    {
        // A bay 10 m long, 8 m across and 2 m high.
        var corners = new[] { new Vector3(0, 4, 1), new Vector3(0, -4, 1), new Vector3(0, -4, -1), new Vector3(0, 4, -1) };
        var points = corners.Concat(corners.Select(c => c + 10 * Vector3.UnitX)).SelectMany(c => new[] { c.X, c.Y, c.Z }).ToArray();
        var triangles = Enumerable.Range(0, 4).SelectMany(i => new[] { i, (i + 1) % 4, i + 4, (i + 1) % 4, (i + 1) % 4 + 4, i + 4 }).ToArray();
        var mesh = new Mesh3D(points, triangles, new float[24], Enumerable.Repeat((byte)ExternalPartKind.Cargo, 8).ToArray());
        var frame = ShipHullFrame.OfBay(mesh, Enumerable.Range(0, 8))!;
        Assert.That(frame.Length, Is.EqualTo(10).Within(0.01));
        Assert.That(frame.Girth, Is.EqualTo(20).Within(0.01));
        var (a, b, c) = frame.Place(new Vector3(5, 1, 1), new Vector3(5, 3, 1), new Vector3(5, 4, 0));
        Assert.That(a.Y, Is.EqualTo(1).Within(0.01));
        Assert.That(b.Y, Is.EqualTo(3).Within(0.01));
        Assert.That(c.Y, Is.EqualTo(5).Within(0.01));
    }
}
