using Bbfmix.Core.Devices;
using Bbfmix.Core.Devices.ClassCompliant;

namespace Bbfmix.Core.Tests;

public class LevelsTests
{
    [Fact]
    public void Raw_to_db_scale()
    {
        Assert.Equal(0, Levels.RawToDb(32768), 6);
        Assert.Equal(6.02, Levels.RawToDb(65536), 2);
        Assert.Equal(-6.02, Levels.RawToDb(16384), 2);
        Assert.Equal(-90.3, Levels.RawToDb(1), 1);
        Assert.True(double.IsNegativeInfinity(Levels.RawToDb(0)));
    }

    [Fact]
    public void Db_to_raw_scale()
    {
        Assert.Equal(32768, Levels.DbToRaw(0));
        Assert.Equal(0, Levels.DbToRaw(double.NegativeInfinity));
        Assert.Equal(65536, Levels.DbToRaw(6.0206));
        Assert.Equal(65536, Levels.DbToRaw(20)); // clamped
        Assert.Equal(0, Levels.DbToRaw(-200));
        Assert.Throws<ArgumentException>(() => Levels.DbToRaw(double.NaN));
    }

    // Low levels are coarse (raw 33 at -60 dB), so the round trip is only checked to 0.05 dB.
    [Theory]
    [InlineData(-40)]
    [InlineData(-21.9)]
    [InlineData(-3)]
    [InlineData(0)]
    [InlineData(5.5)]
    public void Db_round_trips(double db) => Assert.Equal(db, Levels.RawToDb(Levels.DbToRaw(db)), 1);

    [Fact]
    public void Constant_power_centre_is_minus_3_db()
    {
        var (left, right) = Levels.PanGains(0, PanLaw.ConstantPower);
        Assert.Equal(Math.Sqrt(0.5), left, 9);
        Assert.Equal(Math.Sqrt(0.5), right, 9);
        Assert.Equal((1.0, 0.0), Round(Levels.PanGains(-100, PanLaw.ConstantPower)));
        Assert.Equal((0.0, 1.0), Round(Levels.PanGains(100, PanLaw.ConstantPower)));
    }

    [Fact]
    public void Balance_keeps_full_level_at_centre()
    {
        Assert.Equal((1.0, 1.0), Levels.PanGains(0, PanLaw.Balance));
        Assert.Equal((1.0, 0.5), Levels.PanGains(-50, PanLaw.Balance));
        Assert.Equal((0.0, 1.0), Levels.PanGains(100, PanLaw.Balance));
    }

    [Theory]
    [InlineData(PanLaw.ConstantPower, 0, 0)]
    [InlineData(PanLaw.ConstantPower, -12, -50)]
    [InlineData(PanLaw.ConstantPower, -30, 75)]
    [InlineData(PanLaw.ConstantPower, 0, -100)]
    [InlineData(PanLaw.Balance, 0, 0)]
    [InlineData(PanLaw.Balance, -12, -50)]
    [InlineData(PanLaw.Balance, -30, 75)]
    [InlineData(PanLaw.Balance, -6, 100)]
    public void Split_and_combine_round_trip(PanLaw law, double db, double pan)
    {
        var (left, right) = Levels.Split(new Mix(db, pan), law);
        var mix = Levels.Combine(left, right, law);
        Assert.Equal(db, mix.LevelDb, 1);
        Assert.Equal(pan, mix.Pan, 0);
    }

    [Fact]
    public void Combine_reads_one_sided_routes_as_hard_pan()
    {
        // The user's current setup: PCM-AN2 only to PH3 at unity.
        var mix = Levels.Combine(32769, 0, PanLaw.ConstantPower);
        Assert.Equal(0, mix.LevelDb, 1);
        Assert.Equal(-100, mix.Pan, 6);
        Assert.True(double.IsNegativeInfinity(Levels.Combine(0, 0, PanLaw.Balance).LevelDb));
    }

    [Fact]
    public void Split_off_is_zero() => Assert.Equal((0L, 0L), Levels.Split(new Mix(double.NegativeInfinity, 30), PanLaw.ConstantPower));

    [Fact]
    public void Gain_steps()
    {
        Assert.Equal(30, Levels.MicGainDb(30));
        Assert.Equal(4.5, Levels.LineGainDb(9));
        Assert.Equal(65, Levels.MicGainRaw(80));
        Assert.Equal(0, Levels.MicGainRaw(-3));
        Assert.Equal(9, Levels.LineGainRaw(4.4));
        Assert.Equal(18, Levels.LineGainRaw(12));
    }

    [Theory]
    [InlineData(double.NegativeInfinity, "-inf dB")]
    [InlineData(0.0, "0.0 dB")]
    [InlineData(-0.04, "0.0 dB")]
    [InlineData(-12.34, "-12.3 dB")]
    [InlineData(3.0, "+3.0 dB")]
    public void Formats_db(double db, string expected) => Assert.Equal(expected, Levels.FormatDb(db));

    [Theory]
    [InlineData(0.0, "C")]
    [InlineData(-49.6, "L50")]
    [InlineData(100.0, "R100")]
    public void Formats_pan(double pan, string expected) => Assert.Equal(expected, Levels.FormatPan(pan));

    [Theory]
    [InlineData("-12", -12)]
    [InlineData("-12db", -12)]
    [InlineData("+3 dB", 3)]
    [InlineData("0", 0)]
    [InlineData("-0.5", -0.5)]
    [InlineData("off", double.NegativeInfinity)]
    [InlineData("-inf", double.NegativeInfinity)]
    public void Parses_db(string text, double expected)
    {
        Assert.True(Levels.TryParseDb(text, out var db));
        Assert.Equal(expected, db);
    }

    [Theory]
    [InlineData("loud")]
    [InlineData("")]
    [InlineData("1e3")]
    [InlineData("nan")]
    public void Rejects_bad_db(string text) => Assert.False(Levels.TryParseDb(text, out _));

    [Theory]
    [InlineData("0", 0)]
    [InlineData("c", 0)]
    [InlineData("-50", -50)]
    [InlineData("l50", -50)]
    [InlineData("R100", 100)]
    [InlineData("30", 30)]
    public void Parses_pan(string text, double expected)
    {
        Assert.True(Levels.TryParsePan(text, out var pan));
        Assert.Equal(expected, pan);
    }

    [Theory]
    [InlineData("101")]
    [InlineData("l-5")]
    [InlineData("left")]
    public void Rejects_bad_pan(string text) => Assert.False(Levels.TryParsePan(text, out _));

    private static (double, double) Round((double Left, double Right) g) => (Math.Round(g.Left, 9), Math.Round(g.Right, 9));

    [Theory]
    [InlineData(-18.93, 1, -18)]
    [InlineData(-18.0001, 1, -17)] // readback slack
    [InlineData(-17.9999, -1, -19)]
    [InlineData(-18.93, -1, -19)]
    [InlineData(-3, 6, 0)] // capped at max
    [InlineData(-0.5, 1, 0)]
    [InlineData(-60, -1, double.NegativeInfinity)]
    [InlineData(double.NegativeInfinity, 1, -60)]
    [InlineData(double.NegativeInfinity, -1, double.NegativeInfinity)]
    [InlineData(3, 1, 3)] // above max: stays
    [InlineData(3, -1, 2)] // above max: can come down
    [InlineData(0, 1, 0)]
    public void Step_db_snaps_and_limits(double current, double step, double expected) =>
        Assert.Equal(expected, Levels.StepDb(current, step, max: 0), 6);

    [Fact]
    public void Step_db_with_boost_goes_to_max()
    {
        Assert.Equal(6, Levels.StepDb(5, 1, Levels.MaxDb), 6);
        Assert.Equal(6, Levels.StepDb(6, 1, Levels.MaxDb), 6); // within slack of the max: stays
    }

    [Theory]
    [InlineData(0, 10, 10)]
    [InlineData(-25, 10, -20)]
    [InlineData(-25, -10, -30)]
    [InlineData(95, 10, 100)]
    [InlineData(100, 10, 100)]
    [InlineData(-100, -10, -100)]
    [InlineData(19.98, 10, 30)] // 19.98 counts as 20 (slack)
    public void Step_pan_snaps_and_clamps(double current, double step, double expected) =>
        Assert.Equal(expected, Levels.StepPan(current, step), 6);

    [Fact]
    public void Fader_position_round_trips()
    {
        Assert.Equal(0, Levels.FaderPosition(double.NegativeInfinity));
        Assert.Equal(0, Levels.FaderPosition(-80));
        Assert.Equal(1, Levels.FaderPosition(Levels.MaxDb), 6);
        Assert.Equal(-12, Levels.FaderDb(Levels.FaderPosition(-12), max: 0), 6);
        Assert.Equal(0, Levels.FaderDb(1, max: 0)); // capped
        Assert.True(double.IsNegativeInfinity(Levels.FaderDb(0, max: 0)));
    }
}
