namespace Pulsar4X.Api.Surfaces;

/// <summary>What the ground is at one point of a body's surface.</summary>
public enum SurfaceKind
{
    Ocean,
    SeaIce,
    /// <summary>Ice or snow on land.</summary>
    Ice,
    Rock,
    Regolith,
    Sand,
    /// <summary>Low, wet, temperate land on a habitable body (drawn green).</summary>
    Lowland,
    Lava,
    /// <summary>A gas or ice giant's cloud deck.</summary>
    Cloud,
}

/// <summary>One point of a <see cref="BodySurface"/>.</summary>
/// <param name="HeightM">Height above the datum (sea level on a body with a sea, else the median height), metres.</param>
/// <param name="Kind">What the ground is.</param>
/// <param name="WaterDepthM">Depth of water (or sea ice) over the ground, metres; 0 on land.</param>
/// <param name="RegolithDepthM">Depth of loose regolith, soil or sediment over bedrock, metres.</param>
/// <param name="Detail">Small-scale variation, -1 to 1, for colour (and the band value on a giant).</param>
public readonly record struct SurfaceSample(double HeightM, SurfaceKind Kind, double WaterDepthM, double RegolithDepthM, double Detail);

/// <summary>
/// A body's generated surface: height, ground kind, water depth and regolith depth at any latitude and longitude, from
/// <see cref="BodySurfaceParams"/> alone (noise on the unit sphere, <see cref="SphereNoise"/>). The map draws its colours, the
/// impact cinematic its globe, and strike scenes read water and regolith depth at a colony's site, so they all agree.
/// Latitude +90 is north (+Z), longitude 0 is +X, east is toward +Y. Thread-safe once built (read-only).
/// <para>Every number below that stands for a physical amount (relief, regolith depths, the latitude temperature swing, the
/// lapse rate) is a first guess picked for looks, not measured: verify before relying on it.</para>
/// </summary>
public sealed class BodySurface
{
    /// <summary>Points used to find sea level (a quantile of the height field).</summary>
    public const int SeaLevelSamples = 4096;

    readonly SphereNoise _noise;
    readonly SphereNoise _detail;
    readonly double _datum;
    readonly double _bandFrequency;
    readonly ISurfaceMask? _mask;

    public BodySurfaceParams Params { get; }

    /// <summary>Metres of height per unit of the normalised height field.</summary>
    public double ReliefM { get; }

    /// <summary>The datum in the normalised height field: sea level on a body with a sea, else the median.</summary>
    public double Datum => _datum;

    /// <summary>Builds the surface. A <paramref name="mask"/> (premade land/sea picture, Earth) decides land or sea in place
    /// of the noise; height and regolith still come from the noise.</summary>
    public BodySurface(BodySurfaceParams p, ISurfaceMask? mask = null)
    {
        Params = p;
        _mask = mask;
        _noise = new SphereNoise(p.Seed);
        _detail = new SphereNoise(p.Seed ^ 0x5bd1e995);
        _bandFrequency = 7 + (uint)p.Seed % 5;
        ReliefM = p.Style switch
        {
            SurfaceStyle.Small => p.RadiusM * 0.12,
            SurfaceStyle.Rocky => 5000 * (0.6 + 0.6 * Math.Clamp(p.Tectonics, 0, 1)),
            _ => 0,
        };

        // Sea level is the hydrosphere extent's quantile of the height field (as ImpactCinematicRenderer did); without a sea,
        // the median.
        var heights = new double[SeaLevelSamples];
        for (int i = 0; i < SeaLevelSamples; i++)
        {
            var (x, y, z) = FibonacciPoint(i, SeaLevelSamples);
            heights[i] = RawHeight(x, y, z);
        }
        Array.Sort(heights);
        double share = HasSea ? Math.Clamp(p.HydroExtentPercent / 100, 0, 1) : 0.5;
        _datum = heights[Math.Clamp((int)(share * SeaLevelSamples), 0, SeaLevelSamples - 1)];
    }

    bool HasSea => Params.Style == SurfaceStyle.Rocky && Params.HydroExtentPercent > 0;

    /// <summary>The unit vector of a latitude and longitude, degrees.</summary>
    public static (double x, double y, double z) ToUnit(double latDeg, double lonDeg)
    {
        double lat = latDeg * Math.PI / 180, lon = lonDeg * Math.PI / 180;
        double c = Math.Cos(lat);
        return (c * Math.Cos(lon), c * Math.Sin(lon), Math.Sin(lat));
    }

    /// <summary>Point <paramref name="i"/> of <paramref name="n"/> spread evenly over the unit sphere (Fibonacci lattice).</summary>
    public static (double x, double y, double z) FibonacciPoint(int i, int n)
    {
        double z = 1 - (2.0 * i + 1) / n;
        double r = Math.Sqrt(Math.Max(0, 1 - z * z));
        double phi = i * 2.399963229728653; // the golden angle
        return (r * Math.Cos(phi), r * Math.Sin(phi), z);
    }

    // The normalised height field, about -1 to 1. Continents at low frequency, detail on top.
    double RawHeight(double x, double y, double z)
    {
        double h = _noise.Fbm(x * 1.3, y * 1.3, z * 1.3, 6);
        if (Params.Style == SurfaceStyle.Small)
            h = 0.7 * h + 0.3 * _noise.Fbm(x * 0.6 + 5.1, y * 0.6, z * 0.6, 2);
        return h;
    }

    /// <summary>The surface at a latitude and longitude, degrees.</summary>
    public SurfaceSample Sample(double latDeg, double lonDeg)
    {
        var (x, y, z) = ToUnit(latDeg, lonDeg);
        return SampleAt(x, y, z);
    }

    /// <summary>The surface at a unit vector (see the class summary for the axes).</summary>
    public SurfaceSample SampleAt(double x, double y, double z) => SampleAt(x, y, z, 0);

    /// <summary>The height field's finest octave's frequency (cycles per unit length on the unit sphere).</summary>
    public const double FinestFrequency = 1.3 * 32;

    /// <summary>
    /// The surface at a unit vector with <paramref name="extraOctaves"/> more octaves of height and detail noise past the usual
    /// six (map-zoom item 7: the map's close-up detail). 0 is exactly <see cref="SampleAt(double, double, double)"/>, which the
    /// engine uses; the extra octaves only add small-scale relief, so coasts and colours change only in the fine detail.
    /// </summary>
    public SurfaceSample SampleAt(double x, double y, double z, int extraOctaves)
    {
        var p = Params;
        double detail = _detail.Fbm(x * 9, y * 9, z * 9, 3);
        if (extraOctaves > 0)
            detail += 0.6 * _detail.Fbm(x * 72, y * 72, z * 72, Math.Min(extraOctaves, 6));
        if (p.Style is SurfaceStyle.GasGiant or SurfaceStyle.IceGiant)
        {
            // Bands: latitude, wobbled by noise.
            double lat = Math.Asin(Math.Clamp(z, -1, 1));
            double band = Math.Sin(lat * _bandFrequency + 0.7 * _noise.Fbm(x * 2.5, y * 2.5, z * 6, 4));
            return new SurfaceSample(0, SurfaceKind.Cloud, 0, 0, band);
        }

        double raw = RawHeight(x, y, z);
        if (extraOctaves > 0)
        {
            // The fBm carried on: each octave twice the frequency and half the weight of the last (Fbm's six weights sum to
            // about 2, so the seventh is 1/64 of that scale).
            double f = 2 * FinestFrequency, w = 1.0 / 64 / 1.97;
            for (int k = 0; k < extraOctaves; k++, f *= 2, w *= 0.5)
                raw += w * _noise.Noise(x * f + 17.3 * k, y * f, z * f);
        }
        double heightM = (raw - _datum) * ReliefM;
        double sinLat = z;

        if (p.Style == SurfaceStyle.Small)
            return new SurfaceSample(heightM, IceCold ? SurfaceKind.Ice : SurfaceKind.Regolith, 0, SmallRegolithM * (0.6 + 0.4 * detail), detail);

        bool sea = HasSea && (_mask?.IsSea(x, y, z) ?? raw <= _datum);
        double tempC = TemperatureC(sinLat);
        if (sea)
        {
            // Under a mask a sea point can lie above the noise datum: give it a shallow shelf instead.
            double depth = Math.Max(raw <= _datum ? -heightM : 0, 30 + 120 * (0.5 + 0.5 * detail));
            var kind = tempC < SeaFreezesC ? SurfaceKind.SeaIce : SurfaceKind.Ocean;
            return new SurfaceSample(Math.Min(heightM, -depth), kind, depth, SeabedSedimentM, detail);
        }
        if (_mask != null && heightM < 0)
            heightM = 20 + 200 * (0.5 + 0.5 * detail); // mask land the noise put under the sea: a low coastal plain

        double moisture = _detail.Fbm(x * 2.1 + 31.7, y * 2.1, z * 2.1, 4);
        double lapse = p.PressureAtm > 0.05 ? LapseRateCPerKm : 0;
        double localC = tempC - lapse * Math.Max(0, heightM) / 1000;
        double baseRegolith = p.PressureAtm < 0.001 ? AirlessRegolithM : p.PressureAtm < 0.1 ? ThinAirRegolithM : ThickAirSoilM;
        double regolith = baseRegolith * (0.6 + 0.4 * (0.5 + 0.5 * detail) * 2);

        SurfaceKind ground;
        if (p.SurfaceTempC > 400 && p.Tectonics > 0.6 && _detail.Fbm(x * 4, y * 4, z * 4, 3) > 0.45)
            ground = SurfaceKind.Lava;
        else if (p.HydroExtentPercent > 0 && localC < LandIceC)
            ground = SurfaceKind.Ice;
        else if (IceCold)
            ground = SurfaceKind.Ice;
        else if (p.HydroExtentPercent > 0 && p.PressureAtm > 0.3 && localC is > 0 and < 35 && moisture > -0.15 && heightM < 2500)
            ground = SurfaceKind.Lowland;
        else if (p.PressureAtm > 0.003 && moisture < -0.1)
            ground = SurfaceKind.Sand;
        else if (heightM > 0.45 * ReliefM && p.PressureAtm >= 0.003)
            ground = SurfaceKind.Rock;
        else
            ground = p.PressureAtm < 0.003 ? SurfaceKind.Regolith : SurfaceKind.Rock;

        regolith *= ground switch
        {
            SurfaceKind.Lava => 0,
            SurfaceKind.Rock => 0.3,
            SurfaceKind.Ice => 0.5,
            SurfaceKind.Sand => 3,
            _ => 1,
        };
        return new SurfaceSample(heightM, ground, 0, regolith, detail);
    }

    // A cold, bright, airless body is ice-covered (Europa, Enceladus); a dark cold one (Callisto) is not.
    bool IceCold => Params.SurfaceTempC < -120 && Params.Albedo > 0.4;

    /// <summary>Mean temperature at a latitude (by its sine): warm at the equator, cold at the poles, the area mean equal to
    /// <see cref="BodySurfaceParams.SurfaceTempC"/>. The swing (verify) is 45 °C equator to pole with air, more without.</summary>
    public double TemperatureC(double sinLat)
    {
        double swing = Params.PressureAtm > 0.05 ? 45 : 90;
        return Params.SurfaceTempC + swing * (1.0 / 3 - sinLat * sinLat);
    }

    // First guesses, verify: sea ice below -8 °C mean (ocean heat keeps it open a little below 0), land ice below -5 °C,
    // 6.5 °C/km lapse (Earth's standard atmosphere), regolith 8 m airless (lunar regolith is about 4 to 15 m), 5 m under a thin
    // air (Mars), 2 m of soil under a thick one, 3 m on a small body, 2 m of seabed sediment.
    public const double SeaFreezesC = -8;
    public const double LandIceC = -5;
    public const double LapseRateCPerKm = 6.5;
    public const double AirlessRegolithM = 8;
    public const double ThinAirRegolithM = 5;
    public const double ThickAirSoilM = 2;
    public const double SmallRegolithM = 3;
    public const double SeabedSedimentM = 2;

    // ----- colour -----

    static readonly (double r, double g, double b) DeepSea = (10, 34, 86);
    static readonly (double r, double g, double b) ShallowSea = (34, 88, 148);
    static readonly (double r, double g, double b) SeaIceCol = (214, 226, 238);
    static readonly (double r, double g, double b) IceCol = (236, 240, 246);
    static readonly (double r, double g, double b) Green = (52, 92, 42);
    static readonly (double r, double g, double b) DryGreen = (112, 118, 64);
    static readonly (double r, double g, double b) SandCol = (198, 170, 120);
    static readonly (double r, double g, double b) RockCol = (118, 110, 102);
    static readonly (double r, double g, double b) RegolithCol = (146, 141, 134);
    static readonly (double r, double g, double b) Rust = (176, 92, 52);
    static readonly (double r, double g, double b) LavaCol = (58, 30, 26);
    static readonly (double r, double g, double b) LavaGlow = (250, 116, 40);
    static readonly (double r, double g, double b) CloudTop = (226, 206, 152);
    static readonly (double r, double g, double b) GasLight = (228, 210, 172);
    static readonly (double r, double g, double b) GasDark = (168, 118, 78);
    static readonly (double r, double g, double b) IceGiantLight = (172, 214, 228);
    static readonly (double r, double g, double b) IceGiantDark = (118, 168, 198);

    /// <summary>The colour of a sample (from <see cref="SampleAt"/>), unlit.</summary>
    public (byte r, byte g, byte b) Colour(in SurfaceSample s)
    {
        var p = Params;
        (double r, double g, double b) c;
        if (p.Style == SurfaceStyle.GasGiant)
            c = Mix(GasDark, GasLight, 0.5 + 0.5 * s.Detail);
        else if (p.Style == SurfaceStyle.IceGiant)
            c = Mix(IceGiantDark, IceGiantLight, 0.65 + 0.35 * s.Detail);
        else if (p.PressureAtm > 10)
            c = Mix(CloudTop, (240, 228, 190), 0.5 + 0.5 * s.Detail); // only the cloud tops show (Venus)
        else
        {
            c = s.Kind switch
            {
                SurfaceKind.Ocean => Mix(ShallowSea, DeepSea, Math.Clamp(s.WaterDepthM / 4000, 0, 1)),
                SurfaceKind.SeaIce => SeaIceCol,
                SurfaceKind.Ice => IceCol,
                SurfaceKind.Lowland => Mix(Green, DryGreen, 0.5 + 0.5 * s.Detail),
                SurfaceKind.Sand => SandCol,
                SurfaceKind.Rock => RockCol,
                SurfaceKind.Lava => s.Detail > 0.55 ? LavaGlow : LavaCol,
                _ => RegolithCol,
            };
            if (s.Kind == SurfaceKind.Regolith && ReliefM > 0)
            {
                // Airless ground: low plains (maria) darker, highlands brighter.
                double t = Math.Clamp(s.HeightM / ReliefM + 0.5, 0, 1);
                double k = 0.7 + 0.45 * t;
                c = (c.r * k, c.g * k, c.b * k);
            }
            if (s.Kind is SurfaceKind.Sand or SurfaceKind.Rock or SurfaceKind.Regolith)
            {
                // Iron oxide reddens dry ground; less without air to oxidise it.
                double dry = Math.Clamp(1 - p.HydroExtentPercent / 30, 0, 1);
                double rust = Math.Clamp(p.IronShare * 2.5 * dry * (p.PressureAtm > 0.001 ? 1 : 0.35), 0, 0.85);
                c = Mix(c, Rust, rust);
            }
            if (s.Kind != SurfaceKind.Ocean)
            {
                double k = Math.Clamp(0.85 + 1.2 * ((p.Albedo > 0 ? p.Albedo : 0.3) - 0.3), 0.6, 1.3);
                c = (c.r * k, c.g * k, c.b * k);
            }
        }
        double shade = 0.9 + 0.1 * s.Detail;
        return (ToByte(c.r * shade), ToByte(c.g * shade), ToByte(c.b * shade));
    }

    static (double r, double g, double b) Mix((double r, double g, double b) a, (double r, double g, double b) b, double t)
        => (a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t);

    static byte ToByte(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
}

/// <summary>A premade land/sea picture over a body (Earth's land mask): where it says sea, <see cref="BodySurface"/> puts sea.</summary>
public interface ISurfaceMask
{
    /// <summary>True where the picture shows sea at the unit vector (x, y, z).</summary>
    bool IsSea(double x, double y, double z);
}
