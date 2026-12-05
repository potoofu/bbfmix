using System.Globalization;

namespace Bbfmix.Core.Babyface;

/// <summary>How a mono source is spread over a stereo output pair.</summary>
public enum PanLaw
{
    /// <summary>Sine/cosine law: −3 dB per side at centre, constant total power. Default.</summary>
    ConstantPower,

    /// <summary>Linear balance: 0 dB per side at centre, the other side fades out (bbfpromix behaviour).</summary>
    Balance,
}

/// <summary>Level and pan of one source in a stereo mix. Pan is −100 (left) … 0 … +100 (right).</summary>
public readonly record struct Mix(double LevelDb, double Pan);

/// <summary>
/// All conversions between raw control values, dB and pan. See docs/hardware.md for
/// the scales: volume controls are linear, 0 = −∞, 32768 = 0 dB, 65536 = +6 dB.
/// </summary>
public static class Levels
{
    public const long UnityRaw = 32768;
    public const long MaxRaw = 65536;
    public const long MicGainMax = 65;
    public const long LineGainMax = 18;
    public const double PanMin = -100;
    public const double PanMax = 100;

    /// <summary>+6.02 dB, the loudest a volume control can go.</summary>
    public static double MaxDb { get; } = RawToDb(MaxRaw);

    /// <summary>Routes quieter than this are treated as off when listing mixes. Raw 1 is −90.3 dB.</summary>
    public const double SilentBelowDb = -80;

    public static double RawToDb(long raw) =>
        raw <= 0 ? double.NegativeInfinity : 20 * Math.Log10((double)raw / UnityRaw);

    /// <summary>
    /// The value to actually write to a volume control: always even. The kernel driver stores the
    /// value's bit 0 in the same bit as bit 9 of the control's device address, so writing an odd
    /// value sends every later write of that control to the wrong address (see docs/hardware.md).
    /// </summary>
    public static long Even(long raw) => raw & ~1L;

    public static long DbToRaw(double db)
    {
        if (double.IsNaN(db))
        {
            throw new ArgumentException("Level is not a number", nameof(db));
        }

        if (double.IsNegativeInfinity(db))
        {
            return 0;
        }

        return Math.Clamp((long)Math.Round(UnityRaw * Math.Pow(10, db / 20)), 0, MaxRaw);
    }

    public static double MicGainDb(long raw) => raw;

    public static double LineGainDb(long raw) => raw * 0.5;

    public static long MicGainRaw(double db) => Math.Clamp((long)Math.Round(db), 0, MicGainMax);

    public static long LineGainRaw(double db) => Math.Clamp((long)Math.Round(db * 2), 0, LineGainMax);

    /// <summary>Linear gain factors for the left and right side at a given pan.</summary>
    public static (double Left, double Right) PanGains(double pan, PanLaw law)
    {
        pan = Math.Clamp(pan, PanMin, PanMax);
        return law switch
        {
            PanLaw.ConstantPower => (Math.Cos(Angle(pan)), Math.Sin(Angle(pan))),
            PanLaw.Balance => (pan > 0 ? 1 - pan / 100 : 1, pan < 0 ? 1 + pan / 100 : 1),
            _ => throw new ArgumentOutOfRangeException(nameof(law)),
        };

        static double Angle(double p) => (p + 100) / 200 * Math.PI / 2;
    }

    /// <summary>Raw values for the two route controls of a mono source on a stereo pair.</summary>
    public static (long Left, long Right) Split(Mix mix, PanLaw law)
    {
        if (double.IsNegativeInfinity(mix.LevelDb))
        {
            return (0, 0);
        }

        var amplitude = UnityRaw * Math.Pow(10, mix.LevelDb / 20);
        var (left, right) = PanGains(mix.Pan, law);
        return (ToRaw(amplitude * left), ToRaw(amplitude * right));

        static long ToRaw(double value) => Math.Clamp((long)Math.Round(value), 0, MaxRaw);
    }

    /// <summary>Level and pan from the two raw route values. Inverse of <see cref="Split"/>.</summary>
    public static Mix Combine(long left, long right, PanLaw law)
    {
        if (left <= 0 && right <= 0)
        {
            return new Mix(double.NegativeInfinity, 0);
        }

        double l = Math.Max(left, 0), r = Math.Max(right, 0);
        switch (law)
        {
            case PanLaw.ConstantPower:
            {
                var amplitude = Math.Sqrt(l * l + r * r);
                var pan = Math.Atan2(r, l) / (Math.PI / 2) * 200 - 100;
                return new Mix(20 * Math.Log10(amplitude / UnityRaw), pan);
            }

            case PanLaw.Balance:
            {
                var amplitude = Math.Max(l, r);
                var pan = l == r ? 0 : l > r ? -(1 - r / l) * 100 : (1 - l / r) * 100;
                return new Mix(20 * Math.Log10(amplitude / UnityRaw), pan);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(law));
        }
    }

    // Faders (the TUI's level bars and keys). A fader runs linearly in dB from FaderFloorDb to
    // MaxDb; below the floor is off.

    /// <summary>The quietest level a fader shows; one step down from here is off.</summary>
    public const double FaderFloorDb = -60;

    /// <summary>Readback slack: a level read back from raw values is within this of what was set.</summary>
    private const double Slack = 0.05;

    /// <summary>
    /// The next level when stepping a fader by <paramref name="step"/> dB: snaps to multiples of the
    /// step (−18.93 up by 1 is −18), comes up from off at <see cref="FaderFloorDb"/>, goes off below
    /// it, and never goes above <paramref name="max"/> (a level already above it can only go down).
    /// </summary>
    public static double StepDb(double current, double step, double max)
    {
        if (step == 0 || double.IsNaN(current))
        {
            return current;
        }

        var size = Math.Abs(step);
        if (step > 0)
        {
            if (double.IsNegativeInfinity(current))
            {
                return Math.Min(FaderFloorDb, max);
            }

            if (current >= max - Slack)
            {
                return current;
            }

            return Math.Min(Math.Floor((current + Slack) / size) * size + size, max);
        }

        if (double.IsNegativeInfinity(current))
        {
            return current;
        }

        var down = Math.Ceiling((current - Slack) / size) * size - size;
        return down < FaderFloorDb - Slack ? double.NegativeInfinity : down;
    }

    /// <summary>The next pan when stepping by <paramref name="step"/>: snaps to multiples of the step, stays in −100..100.</summary>
    public static double StepPan(double current, double step)
    {
        if (step == 0)
        {
            return current;
        }

        var size = Math.Abs(step);
        var next = step > 0
            ? Math.Floor((current + Slack) / size) * size + size
            : Math.Ceiling((current - Slack) / size) * size - size;
        return Math.Clamp(next, PanMin, PanMax);
    }

    /// <summary>Where a level sits on a fader, 0 (off or at the floor) .. 1 (+6 dB).</summary>
    public static double FaderPosition(double db) =>
        double.IsNegativeInfinity(db) ? 0 : Math.Clamp((db - FaderFloorDb) / (MaxDb - FaderFloorDb), 0, 1);

    /// <summary>The level at a fader position (inverse of <see cref="FaderPosition"/>), rounded to 0.5 dB, capped at <paramref name="max"/>.</summary>
    public static double FaderDb(double position, double max)
    {
        if (position <= 0)
        {
            return double.NegativeInfinity;
        }

        var db = FaderFloorDb + Math.Min(position, 1) * (MaxDb - FaderFloorDb);
        return Math.Min(Math.Round(db * 2) / 2, max);
    }

    /// <summary>"-12.0 dB", "+3.0 dB", "0.0 dB", "-inf dB".</summary>
    public static string FormatDb(double db)
    {
        if (double.IsNegativeInfinity(db))
        {
            return "-inf dB";
        }

        var rounded = Math.Round(db, 1);
        if (rounded == 0)
        {
            return "0.0 dB";
        }

        return (rounded > 0 ? "+" : "") + rounded.ToString("0.0", CultureInfo.InvariantCulture) + " dB";
    }

    /// <summary>"C", "L35", "R100".</summary>
    public static string FormatPan(double pan)
    {
        var rounded = (int)Math.Round(pan);
        return rounded == 0 ? "C" : rounded < 0 ? $"L{-rounded}" : $"R{rounded}";
    }

    /// <summary>
    /// Parses a level: <c>-12</c>, <c>-12db</c>, <c>+3 dB</c>, <c>0</c>, or <c>off</c> / <c>-inf</c> / <c>mute</c>.
    /// </summary>
    public static bool TryParseDb(string text, out double db)
    {
        var t = text.Trim();
        if (t.Equals("off", StringComparison.OrdinalIgnoreCase) || t.Equals("mute", StringComparison.OrdinalIgnoreCase)
            || t.Equals("-inf", StringComparison.OrdinalIgnoreCase))
        {
            db = double.NegativeInfinity;
            return true;
        }

        if (t.EndsWith("db", StringComparison.OrdinalIgnoreCase))
        {
            t = t[..^2].TrimEnd();
        }

        return double.TryParse(t, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out db)
            && double.IsFinite(db);
    }

    /// <summary>Parses a pan: <c>0</c>, <c>-50</c>, <c>30</c>, <c>c</c>, <c>l50</c>, <c>r100</c>.</summary>
    public static bool TryParsePan(string text, out double pan)
    {
        var t = text.Trim();
        if (t.Equals("c", StringComparison.OrdinalIgnoreCase) || t.Equals("center", StringComparison.OrdinalIgnoreCase))
        {
            pan = 0;
            return true;
        }

        var sign = 1;
        if (t.Length > 1 && (t[0] is 'l' or 'L' or 'r' or 'R'))
        {
            sign = t[0] is 'l' or 'L' ? -1 : 1;
            t = t[1..];
            if (t.StartsWith('-') || t.StartsWith('+'))
            {
                pan = 0;
                return false;
            }
        }

        if (double.TryParse(t, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            && value >= PanMin && value <= PanMax)
        {
            pan = sign * value;
            return true;
        }

        pan = 0;
        return false;
    }
}
