using System;
using System.Threading.Tasks;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>The tiles of the ship texture atlas (<see cref="ShipTextureAtlas"/>).</summary>
    public enum ShipTile : byte
    {
        /// <summary>Hull plating: panels 2 to 4 m a side between frames 8 m apart.</summary>
        Hull,
        Radiator,
        Solar,
        /// <summary>Nozzle metal, x metres in from the lip: soot, heat-blued bands, then ribbed bare metal.</summary>
        Engine,
        /// <summary>Foil and metal bands, for rounded parts of no other kind.</summary>
        Tank,
        /// <summary>A bay door's leaf from its edges inward: hazard-striped frame, then ribs and hinges.</summary>
        Door,
        /// <summary>Smaller, plainer plating, for boxy parts of no other kind.</summary>
        Plate,
        /// <summary>Machined metal: weapons and sensors.</summary>
        Machined,
        /// <summary>An open mesh: antennas.</summary>
        Lattice,
        /// <summary>A near-plain finish with no lines, for the small moving craft (shuttles, pods, hoses, missiles).</summary>
        Craft,
        /// <summary>Black heat-shield tiles, 0.25 m, some a shade off where they were replaced.</summary>
        Thermal,
        /// <summary>A shuttle's skin: panels half a metre to a metre, screws, an access hatch here and there.</summary>
        Skin,
        /// <summary>Poured concrete in 4 m bays (a colony's aprons and its runway): joints, stains, a few cracks.</summary>
        Concrete,
        /// <summary>A landing pad's whole top, once across: blast marks in the middle, the painted rings and the target.</summary>
        PadTop,
        /// <summary>A building's wall: cladding in storeys a metre of texture high, a band of windows in some, some lit.</summary>
        Wall,
        /// <summary>A building's roof: decking, ducts, vents and skylights.</summary>
        Roof,
        /// <summary>A lattice of girders: masts, cranes, the launch tower.</summary>
        Truss,
        /// <summary>A dome's glazing: triangular panes in pale ribs.</summary>
        Dome,
        /// <summary>Solid white: plumes and everything else self-lit.</summary>
        White,
        // The parts of a ship with no armour (ADA-410).
        /// <summary>A bare fuel tank's skin, near white so the livery's colours hold: welded gores between ring seams.</summary>
        Shell,
        /// <summary>A bare cargo bay's sides, near white too: corrugated panels in a frame, with latches.</summary>
        Cargo,
        /// <summary>Pressure hull: padded panels, rows of lit windows and handrails.</summary>
        Habitat,
        /// <summary>The bars of the ship's frame: painted metal with bolted collars.</summary>
        Frame,
        // The damage decals, see-through where there is no mark.
        ScorchA,
        ScorchB,
        Pits,
        Streak,
        Scar,
    }

    /// <summary>
    /// One tile's square in the atlas, texels of the full-size level: its corner, its side, the gutter inside its edge (the
    /// pattern carried on, or a decal's clear margin, so filtering and the smaller levels never reach a neighbour), and
    /// <paramref name="Gain"/>, what a part's colour is multiplied by so that the tile's average brightness leaves it as light as untextured.
    /// </summary>
    public readonly record struct AtlasTile(int X, int Y, int Size, int Gutter, float Gain)
    {
        /// <summary>Metres across the tile inside its gutter (a repeating tile's period).</summary>
        public float Metres => (Size - 2 * Gutter) / (float)ShipTextureAtlas.TexelsPerMetre;

        /// <summary>The texture coordinate at (<paramref name="x"/>, <paramref name="y"/>), shares of the tile inside its gutter (0 to 1).</summary>
        public System.Numerics.Vector2 Uv(float x, float y) => new(
            (X + Gutter + x * (Size - 2 * Gutter)) / ShipTextureAtlas.Size,
            (Y + Gutter + y * (Size - 2 * Gutter)) / ShipTextureAtlas.Height);
    }

    /// <summary>
    /// The one texture every 3D ship, shuttle and colony building is drawn with, painted in code the first time a ship needs it (<see cref="ShipTexturePainter"/>,
    /// on a background task) and kept, pixels and all. SDL has no mipmaps, so it is kept at <see cref="Levels"/> sizes, each half the
    /// last, and a ship takes the one whose texels are nearest a pixel (<see cref="LevelFor"/>): far off the lines average away to
    /// plain metal instead of shimmering. Until it is painted, or when a texture cannot be made, ships keep their untextured look
    /// (<see cref="Ready"/>). Textures are made on the UI thread.
    /// </summary>
    public sealed class ShipTextureAtlas
    {
        /// <summary>Texels across the full-size level, and down it.</summary>
        public const int Size = 2048, Height = 3584;
        /// <summary>Texels per metre of a repeating tile at the full-size level.</summary>
        public const int TexelsPerMetre = 60;
        /// <summary>Sizes kept: 2048 across down to 128.</summary>
        public const int Levels = 5;

        static readonly AtlasTile[] s_tiles = Layout();

        static AtlasTile[] Layout()
        {
            var t = new AtlasTile[Enum.GetValues<ShipTile>().Length];
            t[(int)ShipTile.Hull] = new(0, 0, 1024, 32, 1.13f);
            t[(int)ShipTile.Radiator] = new(1024, 0, 512, 16, 1.65f);
            t[(int)ShipTile.Solar] = new(1536, 0, 512, 16, 1.95f);
            t[(int)ShipTile.Engine] = new(1024, 512, 512, 16, 1.56f);
            t[(int)ShipTile.Tank] = new(1536, 512, 512, 16, 1.38f);
            // A little under its due: more would wash out the plate inside the dark-striped frame.
            t[(int)ShipTile.Door] = new(0, 1024, 512, 16, 1.3f);
            t[(int)ShipTile.Plate] = new(512, 1024, 512, 16, 1.13f);
            t[(int)ShipTile.Machined] = new(1024, 1024, 512, 16, 1.36f);
            t[(int)ShipTile.Lattice] = new(1536, 1024, 256, 8, 1.66f);
            t[(int)ShipTile.Craft] = new(1792, 1024, 256, 8, 1.05f);
            t[(int)ShipTile.White] = new(1536, 1280, 256, 32, 1f);
            t[(int)ShipTile.Streak] = new(1792, 1280, 256, 16, 1f);
            t[(int)ShipTile.ScorchA] = new(0, 1536, 512, 16, 1f);
            t[(int)ShipTile.ScorchB] = new(512, 1536, 512, 16, 1f);
            t[(int)ShipTile.Pits] = new(1024, 1536, 512, 16, 1f);
            t[(int)ShipTile.Scar] = new(1536, 1536, 512, 16, 1f);
            t[(int)ShipTile.Thermal] = new(0, 2048, 512, 16, 1.49f);
            t[(int)ShipTile.Skin] = new(512, 2048, 512, 16, 1.18f);
            t[(int)ShipTile.Concrete] = new(1024, 2048, 512, 16, 1.23f);
            t[(int)ShipTile.PadTop] = new(1536, 2048, 512, 16, 1.64f);
            t[(int)ShipTile.Wall] = new(0, 2560, 512, 16, 1.42f);
            t[(int)ShipTile.Roof] = new(512, 2560, 512, 16, 1.27f);
            t[(int)ShipTile.Truss] = new(1024, 2560, 512, 16, 1.9f);
            t[(int)ShipTile.Dome] = new(1536, 2560, 512, 16, 1.55f);
            t[(int)ShipTile.Shell] = new(0, 3072, 512, 16, 1.13f);
            t[(int)ShipTile.Cargo] = new(512, 3072, 512, 16, 1.29f);
            t[(int)ShipTile.Habitat] = new(1024, 3072, 512, 16, 1.2f);
            t[(int)ShipTile.Frame] = new(1536, 3072, 512, 16, 1.34f);
            return t;
        }

        public static AtlasTile Tile(ShipTile tile) => s_tiles[(int)tile];

        /// <summary>Whether a tile is a damage decal (see-through) and not a surface.</summary>
        public static bool IsDecal(ShipTile tile) => tile >= ShipTile.ScorchA;

        /// <summary>The middle of the white tile, where every vertex with no texture points.</summary>
        public static readonly System.Numerics.Vector2 WhiteUv = Tile(ShipTile.White).Uv(0.5f, 0.5f);

        /// <summary>The one the map draws with.</summary>
        public static readonly ShipTextureAtlas Shared = new();

        readonly Func<IntPtr, byte[], int, IntPtr> _create;
        readonly object _lock = new();
        Task<byte[][]>? _painting;
        IntPtr _renderer;
        readonly IntPtr[] _textures = new IntPtr[Levels];
        bool _failed;

        /// <param name="create">Makes a texture from RGBA pixels (renderer, pixels, width), zero when it cannot; SDL by default.</param>
        public ShipTextureAtlas(Func<IntPtr, byte[], int, IntPtr>? create = null) => _create = create ?? CreateSdl;

        Task<byte[][]> Painting()
        {
            lock (_lock)
                return _painting ??= Task.Run(() => BuildLevels(ShipTexturePainter.Paint()));
        }

        /// <summary>Whether ships can be drawn textured now. The first call starts the painting.</summary>
        public bool Ready
        {
            get
            {
                if (_failed)
                    return false;
                var painting = Painting();
                if (painting.IsFaulted)
                {
                    Fail(painting.Exception!.GetBaseException().Message);
                    return false;
                }
                return painting.IsCompleted;
            }
        }

        /// <summary>A level's pixels, RGBA rows from the top (level 0 is <see cref="Size"/> across, <see cref="Height"/> down); waits for the painting.</summary>
        public byte[] Pixels(int level) => Painting().GetAwaiter().GetResult()[level];

        /// <summary>The level whose texels are nearest a pixel at <paramref name="ppm"/> pixels per (texture) metre, a little to the sharp side.</summary>
        public static int LevelFor(double ppm)
            => ppm > 0 ? (int)Math.Clamp(Math.Round(Math.Log2(TexelsPerMetre / ppm) - 0.35), 0, Levels - 1) : Levels - 1;

        /// <summary>The texture to draw a ship at <paramref name="ppm"/> pixels per metre with, made once per renderer and size; zero when there is none.</summary>
        public IntPtr Texture(IntPtr renderer, double ppm)
        {
            if (renderer == IntPtr.Zero || !Ready)
                return IntPtr.Zero;
            if (renderer != _renderer)
            {
                // Another renderer's textures went with it.
                Release();
                _renderer = renderer;
            }
            int level = LevelFor(ppm);
            if (_textures[level] == IntPtr.Zero)
            {
                _textures[level] = _create(renderer, Pixels(level), Size >> level);
                if (_textures[level] == IntPtr.Zero)
                    Fail(SDL.GetError());
            }
            return _textures[level];
        }

        void Fail(string why)
        {
            _failed = true;
            Console.WriteLine($"Ship textures: {why}; ships are drawn plain.");
        }

        /// <summary>Forgets the textures of a renderer that is going (SDL frees them with it).</summary>
        public void Release()
        {
            foreach (var t in _textures)
                SdlTextureTracker.TrackDestroy(t);
            Array.Clear(_textures);
            _renderer = IntPtr.Zero;
        }

        static unsafe IntPtr CreateSdl(IntPtr renderer, byte[] pixels, int width)
        {
            int height = pixels.Length / (4 * width);
            var texture = SDL.CreateTexture(renderer, SDL.PixelFormat.ABGR8888, SDL.TextureAccess.Static, width, height);
            SdlTextureTracker.TrackCreate(texture, "ShipTextureAtlas", width, height);
            if (texture == IntPtr.Zero)
                return IntPtr.Zero;
            fixed (byte* p = pixels)
                SDL.UpdateTexture(texture, IntPtr.Zero, (IntPtr)p, width * 4);
            SDL.SetTextureScaleMode(texture, SDL.ScaleMode.Linear);
            SDL.SetTextureBlendMode(texture, SDL.BlendMode.Blend);
            return texture;
        }

        /// <summary>The full-size picture and each half-size one under it, every texel the mean of four (its colour weighed by alpha).</summary>
        static byte[][] BuildLevels(byte[] full)
        {
            var levels = new byte[Levels][];
            levels[0] = full;
            for (int level = 1; level < Levels; level++)
            {
                int size = Size >> level, above = size * 2;
                var from = levels[level - 1];
                int height = Height >> level;
                var to = new byte[size * height * 4];
                Parallel.For(0, height, y =>
                {
                    for (int x = 0; x < size; x++)
                    {
                        int r = 0, g = 0, b = 0, a = 0, r0 = 0, g0 = 0, b0 = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            int at = 4 * ((2 * y + (k >> 1)) * above + 2 * x + (k & 1));
                            int alpha = from[at + 3];
                            r += from[at] * alpha;
                            g += from[at + 1] * alpha;
                            b += from[at + 2] * alpha;
                            a += alpha;
                            r0 += from[at];
                            g0 += from[at + 1];
                            b0 += from[at + 2];
                        }
                        int o = 4 * (y * size + x);
                        to[o] = (byte)(a > 0 ? (r + a / 2) / a : r0 / 4);
                        to[o + 1] = (byte)(a > 0 ? (g + a / 2) / a : g0 / 4);
                        to[o + 2] = (byte)(a > 0 ? (b + a / 2) / a : b0 / 4);
                        to[o + 3] = (byte)((a + 2) / 4);
                    }
                });
                levels[level] = to;
            }
            return levels;
        }
    }
}
