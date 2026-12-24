using System;
using System.Collections.Generic;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The textures of a <see cref="ColonyGroundPatch"/>, from the ships' atlas (<see cref="ShipTextureAtlas"/>): while the patch is built
    /// each solid is given the tile of its walls and of its top (<see cref="Cover"/>), then every triangle is laid out in metres (walls
    /// from the ground up, a round one wrapped round its axis, tops from above) and cut where its tile repeats (<see cref="Build"/>).
    /// </summary>
    public sealed class ColonyPatchSkin
    {
        /// <summary>One solid's tiles: what its walls and its top are made of; its plan (middle, half sides) and whether it is round.</summary>
        readonly record struct Solid(ShipTile Wall, ShipTile Top, double X, double Y, double HalfX, double HalfY, bool Round);

        readonly List<Solid> _of = new();

        /// <summary>Gives every triangle added to <paramref name="b"/> since the last call these tiles; <paramref name="x"/>,
        /// <paramref name="y"/>, <paramref name="halfX"/> and <paramref name="halfY"/> are the solid's plan (needed for a round one's
        /// walls and for the pad's top).</summary>
        public void Cover(ModelMeshBuilder b, ShipTile wall, ShipTile top, double x = 0, double y = 0, double halfX = 0, double halfY = 0, bool round = false)
        {
            while (_of.Count < b.TriangleCount)
                _of.Add(new Solid(wall, top, x, y, halfX, halfY, round));
        }

        /// <summary>Metres of ground or building to a metre of texture (<see cref="ShipTextureAtlas.TexelsPerMetre"/>): a storey is 4 m,
        /// a bay of concrete 8.</summary>
        public static float ScaleOf(ShipTile tile) => tile == ShipTile.Wall ? 4 : 2;

        /// <summary>The tiles of a facility's zone by what it is called, what it holds and its shape (<see cref="ColonyZoneView"/>).</summary>
        public static (ShipTile Wall, ShipTile Top) TilesOf(ColonyZoneView zone)
        {
            bool Is(params string[] names)
            {
                foreach (string name in names)
                    if (zone.Id.Contains(name, StringComparison.Ordinal))
                        return true;
                return false;
            }
            if (Is("dome", "greenhouse", "grow-rack"))
                return (ShipTile.Dome, ShipTile.Dome);
            if (Is("solar"))
                return (ShipTile.Solar, ShipTile.Solar);
            if (Is("radiator", "condenser", "cooling"))
                return (ShipTile.Radiator, ShipTile.Radiator);
            if (Is("crane", "gantry", "headframe", "derrick", "mast", "pipe-rack", "conveyor"))
                return (ShipTile.Truss, ShipTile.Truss);
            if (Is("field", "strip", "heap", "berm"))
                return (ShipTile.White, ShipTile.White);
            if (Is("pad", "yard", "plaza", "ground", "slipway", "wall", "fence", "basin", "chimney", "collar", "platform", "dock"))
                return (ShipTile.Concrete, ShipTile.Concrete);
            // The other round ones are tanks, silos and columns; what is left is a building.
            return zone.Op is "disc" or "bell" || zone.Contents == "fuel" ? (ShipTile.Skin, ShipTile.Skin) : (ShipTile.Wall, ShipTile.Roof);
        }

        /// <summary>The skin of <paramref name="mesh"/>, the mesh built.</summary>
        public SkinLayer Build(Mesh3D mesh) => SkinLayer.Build(mesh.TriangleCount, (t, pieces) =>
        {
            var solid = _of[t];
            bool top = mesh.Normals[3 * t + 2] > 0.8f;
            var tile = top ? solid.Top : solid.Wall;
            SkinCorner a = CornerOf(3 * t), b = CornerOf(3 * t + 1), c = CornerOf(3 * t + 2);
            if (tile == ShipTile.White)
            {
                a.Uv = b.Uv = c.Uv = ShipTextureAtlas.WhiteUv;
                pieces.Add(new SkinPiece { A = a, B = b, C = c, Tile = tile });
                return;
            }
            float nx = mesh.Normals[3 * t], ny = mesh.Normals[3 * t + 1], scale = ScaleOf(tile);
            a.Uv = Lay(a.At);
            b.Uv = Lay(b.At);
            c.Uv = Lay(c.At);
            if (solid.Round && !top)
            {
                // Round the axis the short way.
                float turn = (float)(Math.PI * (solid.HalfX + solid.HalfY)) / scale;
                b.Uv.X -= turn * MathF.Round((b.Uv.X - a.Uv.X) / turn);
                c.Uv.X -= turn * MathF.Round((c.Uv.X - a.Uv.X) / turn);
            }
            ShipSkin.CutToTile(a, b, c, tile, pieces);

            // Metres of texture, down the picture the way the wall goes down.
            Vector2 Lay(Vector3 p)
            {
                if (tile == ShipTile.PadTop)
                {
                    float metres = ShipTextureAtlas.Tile(tile).Metres;
                    return new Vector2((float)((p.X - solid.X) / (2 * solid.HalfX) + 0.5), (float)(0.5 - (p.Y - solid.Y) / (2 * solid.HalfY))) * metres;
                }
                if (top)
                    return new Vector2(p.X, -p.Y) / scale;
                if (solid.Round)
                    return new Vector2((float)(Math.Atan2(p.Y - solid.Y, p.X - solid.X) * (solid.HalfX + solid.HalfY) / 2), -p.Z) / scale;
                return new Vector2(MathF.Abs(nx) > MathF.Abs(ny) ? p.Y : p.X, -p.Z) / scale;
            }

            SkinCorner CornerOf(int i)
            {
                int v = 3 * mesh.Triangles[i];
                return new SkinCorner { At = new Vector3(mesh.Points[v], mesh.Points[v + 1], mesh.Points[v + 2]) };
            }
        });
    }
}
