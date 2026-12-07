using Bbfmix.Core.Mixer;
using Bbfmix.Core.Presets;

namespace Bbfmix.Core.Devices;

/// <summary>
/// The Babyface Pro's mixer in one of its USB modes, in typed channels and dB. Sessions, presets,
/// commands and the interactive mixer use only this; control names, scales and driver quirks stay
/// in the mode's implementation (<c>Devices/ClassCompliant</c>, <c>Devices/Pro</c>).
/// </summary>
public interface IMixerDevice
{
    DeviceMode Mode { get; }

    IMixerBackend Backend { get; }

    /// <summary>How many controls this mode's driver creates, for <see cref="MissingControls"/>.</summary>
    int ExpectedControlCount { get; }

    /// <summary>Controls the mode expects but the card doesn't have (empty for a real Babyface Pro).</summary>
    IReadOnlyList<string> MissingControls();

    // Routes

    /// <summary>Everything that can be mixed into an output, in mixer order.</summary>
    IReadOnlyList<Source> Sources { get; }

    /// <summary>Parses a source key such as <c>in4</c>, <c>mic1</c> or <c>pcm-ph3</c>.</summary>
    bool TryParseSource(string text, out Source source);

    double GetRouteDb(Source source, Output output);

    void SetRouteDb(Source source, Output output, double db);

    /// <summary>Level and pan of a source on a stereo output pair.</summary>
    Mix GetMix(Source source, OutputPair pair, PanLaw law);

    void SetMix(Source source, OutputPair pair, Mix mix, PanLaw law);

    /// <summary>
    /// True when the device still holds exactly what <see cref="SetMix"/> wrote for this mix. Values
    /// near the bottom of the scale are coarse, so reading them back gives a slightly different mix.
    /// </summary>
    bool Holds(Source source, OutputPair pair, Mix mix, PanLaw law);

    /// <summary>True when the driver can't currently change this route (see the mode's notes).</summary>
    bool IsRouteBroken(Source source, Output output);

    /// <summary>Controls of routes that can't be changed right now; empty when the mode has no such problem.</summary>
    IReadOnlyList<string> BrokenRoutes();

    // Output levels

    double GetOutputLevelDb(Output output);

    /// <summary>True when the driver has no real value for this output's level.</summary>
    bool IsOutputLevelUnknown(Output output);

    void SetOutputLevelDb(Output output, double db);

    // Input settings: AN1/AN2 have gain, 48V and PAD, IN3/IN4 gain and sensitivity.

    double GetGainDb(Input input);

    void SetGainDb(Input input, double db);

    bool GetPhantom(Input input);

    void SetPhantom(Input input, bool on);

    bool GetPad(Input input);

    void SetPad(Input input, bool on);

    LineSensitivity GetSensitivity(Input input);

    void SetSensitivity(Input input, LineSensitivity value);

    // Device settings

    ClockSource GetClockSource();

    void SetClockSource(ClockSource value);

    bool Has(DeviceSwitch setting);

    bool GetSwitch(DeviceSwitch setting);

    void SetSwitch(DeviceSwitch setting, bool on);

    /// <summary>
    /// The settings this mode has beyond the ones above, such as PC mode's EQ, width and DIM, in
    /// the order to show them. Empty in class-compliant mode.
    /// </summary>
    IReadOnlyList<DeviceSetting> Settings { get; }

    /// <summary>The raw value of one of <see cref="Settings"/>.</summary>
    long GetSetting(DeviceSetting setting);

    void SetSetting(DeviceSetting setting, long raw);

    /// <summary>
    /// A control's value in words: "-12.0 dB (raw 8231)", "on", "+4dBu". <paramref name="brief"/>
    /// leaves out the raw value and notes.
    /// </summary>
    string Describe(ControlId id, long raw, bool brief = false);

    // Presets

    /// <summary>The controls applying the preset would change.</summary>
    IReadOnlyList<ControlChange> Diff(Preset preset);

    /// <summary>
    /// Writes every control the preset decides that differs from the device. With
    /// <paramref name="resync"/>, controls the driver may hold wrongly after plug-in are written
    /// even when they already read right.
    /// </summary>
    ApplyResult Apply(Preset preset, bool resync);
}
