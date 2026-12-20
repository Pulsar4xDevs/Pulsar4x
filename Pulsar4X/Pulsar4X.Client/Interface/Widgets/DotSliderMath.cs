using System;
using System.Globalization;
using System.Text;

namespace Pulsar4X.Client;

/// <summary>
/// The ImGui-free half of <see cref="DotSlider"/>: value and pixel mapping, clamping, integer
/// rounding, printf-style formats as ImGui sliders use them ("%.2f", "%.0f px", "%d", a literal
/// caption, or ""), the ctrl-click text, and where the track sits inside the frame.
/// </summary>
public static class DotSliderMath
{
    /// <summary>The part of an ImGui label that is shown: everything before "##".</summary>
    public static string VisibleLabel(string label)
    {
        int hash = label.IndexOf("##", StringComparison.Ordinal);
        return hash < 0 ? label : label.Substring(0, hash);
    }

    /// <summary>Where the value sits between min and max, 0 to 1. A zero-width range is 0.</summary>
    public static double Ratio(double value, double min, double max)
    {
        if (max == min || double.IsNaN(value))
            return 0;
        double t = (value - min) / (max - min);
        return Math.Clamp(t, 0, 1);
    }

    /// <summary>Clamp into the range, whichever way round min and max are given.</summary>
    public static double ClampToRange(double value, double min, double max)
    {
        return min <= max ? Math.Clamp(value, min, max) : Math.Clamp(value, max, min);
    }

    /// <summary>The x of the dot centre for a value. Values outside the range sit at the ends.</summary>
    public static float ValueToPx(double value, double min, double max, float trackLeft, float trackWidth)
    {
        return trackLeft + (float)(Ratio(value, min, max) * trackWidth);
    }

    /// <summary>The value under a pointer x, clamped to the track ends.</summary>
    public static double PxToValue(float x, double min, double max, float trackLeft, float trackWidth)
    {
        if (trackWidth <= 0)
            return min;
        double t = Math.Clamp((x - trackLeft) / (double)trackWidth, 0, 1);
        return min + t * (max - min);
    }

    /// <summary>
    /// Where the value sits on a log track, 0 to 1: t with value = min * (max/min)^t. When min is
    /// not above zero or max is not above min this is the linear <see cref="Ratio"/>.
    /// </summary>
    public static double LogRatio(double value, double min, double max)
    {
        if (!(min > 0) || max <= min || double.IsNaN(value))
            return Ratio(value, min, max);
        if (value <= min)
            return 0;
        double t = Math.Log(value / min) / Math.Log(max / min);
        return Math.Clamp(t, 0, 1);
    }

    /// <summary>The x of the dot centre for a value on a log track.</summary>
    public static float LogValueToPx(double value, double min, double max, float trackLeft, float trackWidth)
    {
        return trackLeft + (float)(LogRatio(value, min, max) * trackWidth);
    }

    /// <summary>
    /// The value under a pointer x on a log track, clamped to the track ends. When min is not above
    /// zero or max is not above min this is the linear <see cref="PxToValue"/>.
    /// </summary>
    public static double LogPxToValue(float x, double min, double max, float trackLeft, float trackWidth)
    {
        if (!(min > 0) || max <= min)
            return PxToValue(x, min, max, trackLeft, trackWidth);
        if (trackWidth <= 0)
            return min;
        double t = Math.Clamp((x - trackLeft) / (double)trackWidth, 0, 1);
        return min * Math.Pow(max / min, t);
    }

    /// <summary>
    /// The value a drag on a decimal log track gives for a pointer x. The track ends give min and max
    /// exactly. In between, a step above zero snaps to the nearest multiple of the step (multiples of
    /// the step, not min plus steps), then the result is clamped into the range; a step of 0 or less
    /// leaves the log value as it is. So with min 0.01 and step 1, the left end gives 0.01, the drag
    /// then gives 1, 2, 3 ..., and values between min and the first step are typed in the number box.
    /// When min is not above zero or max is not above min the track is linear, as in
    /// <see cref="LogPxToValue"/>.
    /// </summary>
    public static double LogDragDouble(float x, double min, double max, double step, float trackLeft, float trackWidth)
    {
        if (trackWidth <= 0)
            return min;
        double t = (x - trackLeft) / (double)trackWidth;
        if (t <= 0)
            return min;
        if (t >= 1)
            return max;
        double raw = LogPxToValue(x, min, max, trackLeft, trackWidth);
        if (!(step > 0))
            return ClampToRange(raw, min, max);
        return ClampToRange(Math.Round(raw / step, MidpointRounding.AwayFromZero) * step, min, max);
    }

    /// <summary>The mantissas of the nice-number ladder, repeated in every decade: 1, 2, 2.5, 5, 10, 20, 25, 50 ...</summary>
    static readonly double[] LadderMantissas = { 1, 2, 2.5, 5 };

    /// <summary>
    /// The nice-number ladder value nearest to the value in log space, kept inside the range. The
    /// ladder is 1, 2, 2.5 and 5 times each power of ten (... 0.1, 0.2, 0.25, 0.5, 1, 2, 2.5, 5, 10 ...);
    /// min and max count as rungs too, so a range whose ends are off the ladder can still reach them.
    /// With wholeNumbers only whole rungs of 1 or more count (1, 2, 5, 10, 20, 25, 50 ...). A tie
    /// goes to the lower rung. When min is not above zero or max is not above min the value is only
    /// clamped.
    /// </summary>
    public static double SnapToLadder(double value, double min, double max, bool wholeNumbers)
    {
        if (!(min > 0) || max <= min || double.IsNaN(value))
            return ClampToRange(value, min, max);
        double v = Math.Clamp(value, min, max);
        double best = min;
        double bestDist = Math.Abs(Math.Log(v / min));
        double maxDist = Math.Abs(Math.Log(max / v));
        if (maxDist < bestDist)
        {
            best = max;
            bestDist = maxDist;
        }
        int decade = (int)Math.Floor(Math.Log10(v));
        for (int k = decade - 1; k <= decade + 1; k++)
        {
            foreach (double m in LadderMantissas)
            {
                // A division by an exact power of ten gives the same double as the literal (0.0025).
                double rung = k >= 0 ? m * Math.Pow(10, k) : m / Math.Pow(10, -k);
                if (rung < min || rung > max)
                    continue;
                if (wholeNumbers && (rung < 1 || rung != Math.Floor(rung)))
                    continue;
                double dist = Math.Abs(Math.Log(rung / v));
                if (dist < bestDist || (dist == bestDist && rung < best))
                {
                    best = rung;
                    bestDist = dist;
                }
            }
        }
        return best;
    }

    /// <summary>
    /// The value a drag on a log track with nice-number snapping gives for a pointer x: the log
    /// value under the pointer (see <see cref="LogPxToValue"/>) snapped by <see cref="SnapToLadder"/>.
    /// The track ends give min and max exactly.
    /// </summary>
    public static double LadderDrag(float x, double min, double max, bool wholeNumbers, float trackLeft, float trackWidth)
    {
        if (trackWidth <= 0)
            return min;
        double t = (x - trackLeft) / (double)trackWidth;
        if (t <= 0)
            return min;
        if (t >= 1)
            return max;
        return SnapToLadder(LogPxToValue(x, min, max, trackLeft, trackWidth), min, max, wholeNumbers);
    }

    /// <summary>
    /// The nearest multiple of the step (half rounds away from zero), kept inside the range. A step
    /// that is not above zero rounds to a whole number.
    /// </summary>
    public static double SnapToStep(double value, double step, double min, double max)
    {
        double snapped = step > 0
            ? Math.Round(value / step, MidpointRounding.AwayFromZero) * step
            : Math.Round(value, MidpointRounding.AwayFromZero);
        return ClampToRange(snapped, min, max);
    }

    /// <summary>Nearest whole number, half rounds up, kept inside the range.</summary>
    public static int RoundInt(double value, int min, int max)
    {
        double rounded = Math.Floor(value + 0.5);
        return (int)ClampToRange(rounded, min, max);
    }

    /// <summary>
    /// Round a float value to what its format shows, as ImGui does while dragging: "%.2f" keeps
    /// two decimals, "%.0f px" none, "%.3g" three significant figures. A format with no number
    /// in it (a caption or "") leaves the value alone.
    /// </summary>
    public static double RoundToFormat(double value, string format)
    {
        var spec = FindSpec(format);
        if (spec == null || double.IsNaN(value) || double.IsInfinity(value))
            return value;
        var s = spec.Value;
        if (IsIntegerConversion(s.Conversion))
            return Math.Round(value, MidpointRounding.AwayFromZero);
        string shown = FormatNumber(value, s.Conversion, s.Precision, plusSign: false, width: 0, zeroPad: false, leftAlign: false);
        return double.TryParse(shown, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : value;
    }

    /// <summary>The value as the slider shows it, with the format's text around the number.</summary>
    public static string Format(double value, string format)
    {
        var spec = FindSpec(format);
        if (spec == null)
            return format.Replace("%%", "%");
        var s = spec.Value;
        string number = FormatNumber(value, s.Conversion, s.Precision, s.Plus, s.Width, s.ZeroPad, s.LeftAlign);
        return format.Substring(0, s.Start).Replace("%%", "%") + number + format.Substring(s.End).Replace("%%", "%");
    }

    /// <summary>
    /// The text a ctrl-click box opens with: the number alone, without the format's caption or
    /// unit. A format without a number falls back to the plain value.
    /// </summary>
    public static string EditText(double value, string format, bool isInt)
    {
        if (isInt)
            return ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
        var spec = FindSpec(format);
        if (spec == null)
            return value.ToString("R", CultureInfo.InvariantCulture);
        var s = spec.Value;
        return FormatNumber(value, s.Conversion, s.Precision, plusSign: false, width: 0, zeroPad: false, leftAlign: false).Trim();
    }

    /// <summary>Read a typed figure. Accepts "12", "-3.5", "1e3"; a comma or blank is refused.</summary>
    public static bool TryParseTyped(string text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            return false;
        if (double.IsNaN(parsed) || double.IsInfinity(parsed))
            return false;
        value = parsed;
        return true;
    }

    /// <summary>
    /// The value a typed figure gives. Like ImGui, a typed figure is only clamped when the slider
    /// has <c>AlwaysClamp</c>; an int slider takes the nearest whole number.
    /// </summary>
    public static double ApplyTyped(double typed, double min, double max, bool clamp, bool isInt)
    {
        double v = isInt ? Math.Floor(typed + 0.5) : typed;
        if (isInt)
            v = Math.Clamp(v, int.MinValue, int.MaxValue);
        return clamp ? ClampToRange(v, min, max) : v;
    }

    /// <summary>
    /// Where the track runs inside the frame. The value text gets a right-hand slot as wide as its
    /// widest figure (at most half the frame); the dot centre range is inset by the dot radius.
    /// </summary>
    public static (float trackLeft, float trackRight) Layout(float frameLeft, float frameWidth, float textWidth, float radius, float gap)
    {
        float reserve = textWidth > 0 ? textWidth + gap : 0;
        reserve = MathF.Min(reserve, frameWidth * 0.5f);
        float trackLeft = frameLeft + radius;
        float trackRight = MathF.Max(trackLeft + 1f, frameLeft + frameWidth - reserve - radius);
        return (trackLeft, trackRight);
    }

    readonly record struct Spec(int Start, int End, char Conversion, int Precision, bool Plus, int Width, bool ZeroPad, bool LeftAlign);

    static bool IsIntegerConversion(char c) => c is 'd' or 'i' or 'u';

    /// <summary>The first printf conversion in the format, skipping "%%". Null when there is none.</summary>
    static Spec? FindSpec(string format)
    {
        int i = 0;
        while (i < format.Length)
        {
            if (format[i] != '%')
            {
                i++;
                continue;
            }
            if (i + 1 < format.Length && format[i + 1] == '%')
            {
                i += 2;
                continue;
            }
            int start = i;
            int p = i + 1;
            bool plus = false, zero = false, left = false;
            while (p < format.Length && "-+ #0".IndexOf(format[p]) >= 0)
            {
                if (format[p] == '+') plus = true;
                if (format[p] == '0') zero = true;
                if (format[p] == '-') left = true;
                p++;
            }
            int width = 0;
            while (p < format.Length && char.IsDigit(format[p]))
                width = width * 10 + (format[p++] - '0');
            int precision = -1;
            if (p < format.Length && format[p] == '.')
            {
                p++;
                precision = 0;
                while (p < format.Length && char.IsDigit(format[p]))
                    precision = precision * 10 + (format[p++] - '0');
            }
            while (p < format.Length && "hlLqjzt".IndexOf(format[p]) >= 0)
                p++;
            if (p >= format.Length || "diufFeEgG".IndexOf(format[p]) < 0)
                return null;
            return new Spec(start, p + 1, format[p], precision, plus, width, zero, left);
        }
        return null;
    }

    static string FormatNumber(double value, char conversion, int precision, bool plusSign, int width, bool zeroPad, bool leftAlign)
    {
        var inv = CultureInfo.InvariantCulture;
        string body;
        switch (conversion)
        {
            case 'd':
            case 'i':
            case 'u':
                body = ((long)Math.Round(value, MidpointRounding.AwayFromZero)).ToString(inv);
                break;
            case 'f':
            case 'F':
                body = value.ToString("F" + (precision < 0 ? 6 : precision), inv);
                break;
            case 'e':
            case 'E':
            {
                int prec = precision < 0 ? 6 : precision;
                string pattern = (prec > 0 ? "0." + new string('0', prec) : "0") + "e+00";
                body = value.ToString(pattern, inv);
                if (conversion == 'E')
                    body = body.ToUpperInvariant();
                break;
            }
            default: // g, G
            {
                int prec = precision < 0 ? 6 : Math.Max(1, precision);
                body = value.ToString("G" + prec, inv);
                body = conversion == 'g' ? body.Replace('E', 'e') : body;
                break;
            }
        }
        if (plusSign && !body.StartsWith('-'))
            body = "+" + body;
        if (body.Length >= width)
            return body;
        if (leftAlign)
            return body.PadRight(width);
        if (!zeroPad)
            return body.PadLeft(width);
        var sb = new StringBuilder();
        int signLen = body.Length > 0 && (body[0] == '-' || body[0] == '+') ? 1 : 0;
        sb.Append(body, 0, signLen);
        sb.Append('0', width - body.Length);
        sb.Append(body, signLen, body.Length - signLen);
        return sb.ToString();
    }
}
