namespace Pulsar4X.Api.Surfaces;

/// <summary>
/// A <see cref="BodySurface"/> as an equirectangular colour map: longitude -180° at the left edge, 0 in the middle, +180 at the
/// right; latitude +90 (north) at the top. Each pixel is sampled at its centre.
/// </summary>
public static class BodySurfaceTexture
{
    /// <summary>Fills <paramref name="rgba"/> (width × height × 4 bytes, rows top to bottom) with the surface's colours.</summary>
    public static void Fill(BodySurface surface, int width, int height, Span<byte> rgba)
        => Fill(surface, width, height, rgba, 0, height);

    /// <summary>Fills rows <paramref name="firstRow"/> to <paramref name="firstRow"/> + <paramref name="rows"/> - 1 only, so a
    /// large map can be filled in bands on several threads.</summary>
    public static void Fill(BodySurface surface, int width, int height, Span<byte> rgba, int firstRow, int rows)
    {
        if (rgba.Length < width * height * 4)
            throw new ArgumentException("rgba is smaller than width x height x 4", nameof(rgba));
        // Each column's longitude, worked out once.
        var cosLon = new double[width];
        var sinLon = new double[width];
        for (int i = 0; i < width; i++)
        {
            double lon = (-180 + (i + 0.5) * 360.0 / width) * Math.PI / 180;
            cosLon[i] = Math.Cos(lon);
            sinLon[i] = Math.Sin(lon);
        }
        for (int j = firstRow; j < Math.Min(height, firstRow + rows); j++)
        {
            double lat = (90 - (j + 0.5) * 180.0 / height) * Math.PI / 180;
            double c = Math.Cos(lat), z = Math.Sin(lat);
            int row = j * width * 4;
            for (int i = 0; i < width; i++)
            {
                var sample = surface.SampleAt(c * cosLon[i], c * sinLon[i], z);
                var (r, g, b) = surface.Colour(sample);
                int o = row + i * 4;
                rgba[o] = r;
                rgba[o + 1] = g;
                rgba[o + 2] = b;
                rgba[o + 3] = 255;
            }
        }
    }

    /// <summary>The surface's mean colour, area-weighted (for a dot or a small disc on the map).</summary>
    public static (byte r, byte g, byte b) MeanColour(BodySurface surface)
    {
        const int N = 1024;
        double r = 0, g = 0, b = 0;
        for (int i = 0; i < N; i++)
        {
            var (x, y, z) = BodySurface.FibonacciPoint(i, N);
            var (cr, cg, cb) = surface.Colour(surface.SampleAt(x, y, z));
            r += cr;
            g += cg;
            b += cb;
        }
        return ((byte)Math.Round(r / N), (byte)Math.Round(g / N), (byte)Math.Round(b / N));
    }
}
