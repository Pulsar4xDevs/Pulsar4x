using System;
using System.Numerics;
using System.Threading.Tasks;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The pictures of the colony texture atlas (<see cref="ColonyTextureAtlas"/>). Most hold a whole number of modules each way (bays,
    /// storeys, slabs), so <see cref="ColonyPatchSkin"/> can fit a whole number of them to any face. The round tops hold one quarter,
    /// mirrored into the other three.
    /// </summary>
    public enum ColonyTile : byte
    {
        White,
        /// <summary>Bare ground: soft patches only, no lines.</summary>
        Soil,
        /// <summary>8 by 8 poured slabs, with stains that fade out before the edge so it can be turned any way beside itself.</summary>
        Concrete,
        /// <summary>2 by 2 bays of a big roof, each a low gable: standing seams, rooflights either side of the ridge, a gutter in the valley.</summary>
        Roof,
        /// <summary>8 bays of industrial cladding between pilasters with a ribbon window: an upper floor, and a ground floor with doors.</summary>
        SidingHigh,
        SidingLow,
        /// <summary>8 bays by 4 storeys of an office front.</summary>
        Office,
        /// <summary>A quarter of a glazed dome, a shell dome, a tank's top, a settling basin and a chimney's mouth, seen from above.</summary>
        DomeGlass,
        DomeShell,
        TankTop,
        Basin,
        StackTop,
        /// <summary>A landing pad's whole top: blast marks, painted rings, a striped rim.</summary>
        PadTop,
        /// <summary>4 bays by 4 spans of greenhouse glass over planted rows.</summary>
        Greenhouse,
        /// <summary>2 by 2 blocks of 8 crop rows, each with a pair of wheel tracks.</summary>
        Field,
        /// <summary>A spoil heap's whole top, and an open pit's with its benches and haul road (clear outside its rim).</summary>
        Heap,
        Pit,
        /// <summary>4 by 4 bays of girders, of solar modules; 2 by 2 radiator panels.</summary>
        Truss,
        Solar,
        Radiator,
        /// <summary>8 plates by 4 courses of a welded tank.</summary>
        TankWall,
        /// <summary>4 by 4 shuttered concrete panels.</summary>
        ConcreteWall,
        // Laid over the others, see-through where there is nothing.
        /// <summary>An air handling unit, a round roof fan and 2 bays of a glazed ridge, each with its shadow.</summary>
        Hvac,
        Fan,
        Monitor,
        // Trims, the same all along: down the picture is inward from the edge, or down the wall.
        Parapet,
        Cornice,
        Plinth,
        Margin,
    }

    /// <summary>A picture's rectangle in the full-size atlas, texels, with the gutter inside its edge that carries it on; and the
    /// <paramref name="Gain"/> that makes up for its average darkness.</summary>
    public readonly record struct ColonyAtlasTile(int X, int Y, int Width, int Height, float Gain)
    {
        /// <summary>Texels of gutter, enough for one at the smallest level.</summary>
        public const int Gutter = 1 << (ColonyTextureAtlas.Levels - 1);

        /// <summary>Its size inside the gutter, texels.</summary>
        public Vector2 Inner => new(Width - 2 * Gutter, Height - 2 * Gutter);

        /// <summary>Where (<paramref name="x"/>, <paramref name="y"/>), shares of the picture inside its gutter, is in the full-size atlas, shares of that.</summary>
        public Vector2 Uv(float x, float y) => (new Vector2(X + Gutter, Y + Gutter) + new Vector2(x, y) * Inner) / new Vector2(ColonyTextureAtlas.Size, ColonyTextureAtlas.Height);
    }

    /// <summary>
    /// The one texture a colony's ground patch is drawn with, painted in code (<see cref="ColonyTexturePainter"/>) on a background task
    /// the first time a colony is near enough. A colony has slabs of 2 m and roofs of 300 m in the same draw call, so no one size of
    /// the atlas suits it all: the half-size copies (<see cref="Levels"/>) lie beside the full-size one in the same texture, and each
    /// surface takes its own (<see cref="At"/>). Used on the UI thread only.
    /// </summary>
    public sealed class ColonyTextureAtlas
    {
        /// <summary>The full-size atlas, texels across and down; and across the whole texture, with the smaller copies in a column on its right.</summary>
        public const int Size = 2048, Height = 4096, Width = Size + Size / 2;
        /// <summary>Sizes kept, each half the last.</summary>
        public const int Levels = 6;

        static readonly ColonyAtlasTile[] s_tiles = Layout();

        static ColonyAtlasTile[] Layout()
        {
            var t = new ColonyAtlasTile[Enum.GetValues<ColonyTile>().Length];
            t[(int)ColonyTile.Roof] = new(0, 0, 1024, 1024, 1.21f);
            t[(int)ColonyTile.Concrete] = new(1024, 0, 1024, 1024, 1.16f);
            t[(int)ColonyTile.SidingHigh] = new(0, 1024, 1024, 256, 1.4f);
            t[(int)ColonyTile.SidingLow] = new(0, 1280, 1024, 256, 1.4f);
            t[(int)ColonyTile.Office] = new(1024, 1024, 1024, 512, 1.5f);
            t[(int)ColonyTile.DomeGlass] = new(0, 1536, 512, 512, 1.4f);
            t[(int)ColonyTile.DomeShell] = new(512, 1536, 512, 512, 1.13f);
            t[(int)ColonyTile.TankTop] = new(1024, 1536, 512, 512, 1.15f);
            t[(int)ColonyTile.Basin] = new(1536, 1536, 512, 512, 1.5f);
            t[(int)ColonyTile.PadTop] = new(0, 2048, 1024, 1024, 1.5f);
            // No gain: the patch's ground is the planet's own colour.
            t[(int)ColonyTile.Soil] = new(1024, 2048, 512, 512, 1f);
            t[(int)ColonyTile.Greenhouse] = new(1536, 2048, 512, 512, 1.5f);
            t[(int)ColonyTile.Field] = new(1024, 2560, 512, 512, 1.4f);
            t[(int)ColonyTile.Heap] = new(1536, 2560, 512, 512, 1.25f);
            t[(int)ColonyTile.Truss] = new(0, 3072, 512, 512, 1.9f);
            t[(int)ColonyTile.Solar] = new(512, 3072, 512, 512, 1.95f);
            t[(int)ColonyTile.Radiator] = new(1024, 3072, 512, 512, 1.65f);
            t[(int)ColonyTile.TankWall] = new(1536, 3072, 512, 512, 1.14f);
            t[(int)ColonyTile.ConcreteWall] = new(0, 3584, 512, 512, 1.2f);
            // Its palette colour is nearly black.
            t[(int)ColonyTile.Pit] = new(512, 3584, 512, 512, 3f);
            t[(int)ColonyTile.Hvac] = new(1024, 3584, 256, 256, 1.2f);
            t[(int)ColonyTile.Fan] = new(1280, 3584, 256, 256, 1.2f);
            t[(int)ColonyTile.Monitor] = new(1536, 3584, 256, 256, 1.2f);
            t[(int)ColonyTile.StackTop] = new(1792, 3584, 256, 256, 1.6f);
            t[(int)ColonyTile.White] = new(1024, 3840, 128, 128, 1f);
            t[(int)ColonyTile.Parapet] = new(1152, 3840, 128, 128, 1.2f);
            t[(int)ColonyTile.Cornice] = new(1280, 3840, 128, 128, 1.2f);
            t[(int)ColonyTile.Plinth] = new(1408, 3840, 128, 128, 1.2f);
            t[(int)ColonyTile.Margin] = new(1536, 3840, 128, 128, 1.2f);
            return t;
        }

        public static ColonyAtlasTile Tile(ColonyTile tile) => s_tiles[(int)tile];

        /// <summary>Whether a picture is laid over others, see-through where it has nothing.</summary>
        public static bool IsOverlay(ColonyTile tile) => tile >= ColonyTile.Hvac;

        /// <summary>The middle of the white tile, for a triangle drawn plain.</summary>
        public static readonly Vector2 WhiteUv = At(Tile(ColonyTile.White).Uv(0.5f, 0.5f), 0);

        /// <summary>Where a level's copy starts in the texture, texels.</summary>
        public static (int X, int Y) Corner(int level) => level == 0 ? (0, 0) : (Size, Height - (Height >> (level - 1)));

        /// <summary>The texture coordinate, at a level, of a place in the full-size atlas (<see cref="ColonyAtlasTile.Uv"/>).</summary>
        public static Vector2 At(Vector2 uv, int level)
        {
            var (x, y) = Corner(level);
            return new Vector2((x + uv.X * (Size >> level)) / Width, (y + uv.Y * (Height >> level)) / Height);
        }

        /// <summary>The level whose texels are nearest a pixel, for a surface of 2^<paramref name="detail"/> full-size texels a metre drawn at
        /// 2^<paramref name="zoom"/> pixels a metre; a little to the sharp side.</summary>
        public static int LevelFor(float detail, float zoom) => (int)Math.Clamp(MathF.Round(detail - zoom - 0.25f), 0, Levels - 1);

        /// <summary>The one the map draws with.</summary>
        public static readonly ColonyTextureAtlas Shared = new();

        readonly Func<IntPtr, byte[], int, IntPtr> _create;
        Task<byte[]>? _painting;
        IntPtr _renderer, _texture;
        bool _failed;

        /// <param name="create">Makes a texture from RGBA pixels (renderer, pixels, width), zero when it cannot; SDL by default.</param>
        public ColonyTextureAtlas(Func<IntPtr, byte[], int, IntPtr>? create = null) => _create = create ?? ShipTextureAtlas.CreateSdl;

        /// <summary>Whether a colony can be drawn textured now. The first call starts the painting.</summary>
        public bool Ready
        {
            get
            {
                if (_failed)
                    return false;
                if (_texture != IntPtr.Zero)
                    return true;
                _painting ??= Task.Run(Paint);
                if (_painting.IsFaulted)
                    Fail(_painting.Exception!.GetBaseException().Message);
                return _painting.IsCompletedSuccessfully;
            }
        }

        /// <summary>Waits until it is painted (for tests and pictures).</summary>
        public void Wait()
        {
            if (!Ready)
                _painting?.Wait();
        }

        /// <summary>The texture, made once per renderer; zero until it is painted or when there is none.</summary>
        public IntPtr Texture(IntPtr renderer)
        {
            if (renderer == IntPtr.Zero)
                return IntPtr.Zero;
            if (renderer != _renderer)
            {
                // Another renderer's texture went with it.
                Release();
                _renderer = renderer;
            }
            if (_texture != IntPtr.Zero || !Ready)
                return _texture;
            _texture = _create(renderer, _painting!.Result, Width);
            // 50 MB not needed again, unless for another renderer: then it is painted anew.
            _painting = null;
            if (_texture == IntPtr.Zero)
                Fail(SDL.GetError());
            return _texture;
        }

        void Fail(string why)
        {
            _failed = true;
            Console.WriteLine($"Colony textures: {why}; colonies are drawn plain.");
        }

        /// <summary>Forgets the texture of a renderer that is going (SDL frees it with it).</summary>
        public void Release()
        {
            SdlTextureTracker.TrackDestroy(_texture);
            _texture = _renderer = IntPtr.Zero;
        }

        /// <summary>The whole texture, RGBA rows from the top, <see cref="Width"/> across: the full-size atlas and its smaller copies.</summary>
        public static byte[] Paint()
        {
            var pixels = new byte[Width * Height * 4];
            ColonyTexturePainter.Paint(pixels);
            for (int level = 1; level < Levels; level++)
            {
                var (fx, fy) = Corner(level - 1);
                var (tx, ty) = Corner(level);
                ShipTextureAtlas.Halve(pixels, Width, fx, fy, pixels, Width, tx, ty, Size >> level, Height >> level);
            }
            return pixels;
        }
    }
}
