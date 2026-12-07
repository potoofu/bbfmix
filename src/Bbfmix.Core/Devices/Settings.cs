namespace Bbfmix.Core.Devices;

/// <summary>The Babyface Pro's two USB modes (see docs/hardware.md).</summary>
public enum DeviceMode
{
    /// <summary>Class-compliant mode (<c>2a39:3fb0</c>), driven by the kernel's snd-usb-audio.</summary>
    ClassCompliant,

    /// <summary>RME's proprietary "PC mode" (<c>2a39:3fc0</c>), driven by the out-of-tree snd-usb-babyface-pro.</summary>
    Pro,
}

public enum LineSensitivity
{
    Minus10dBV = 0,
    Plus4dBu = 1,

    /// <summary>PC mode only: the driver's third reference level.</summary>
    Boost = 2,
}

public enum ClockSource
{
    AutoSync = 0,
    Internal = 1,
}

/// <summary>On/off settings of the whole device that not every mode has.</summary>
public enum DeviceSwitch
{
    /// <summary>The optical output sends S/PDIF instead of ADAT.</summary>
    SpdifOptical,

    /// <summary>S/PDIF output in professional (AES) format.</summary>
    SpdifPro,

    /// <summary>S/PDIF emphasis flag.</summary>
    SpdifEmphasis,
}

/// <summary>Names of the settings, as bbfmix shows them.</summary>
public static class SettingNames
{
    public static string Label(LineSensitivity value) => value switch
    {
        LineSensitivity.Plus4dBu => "+4dBu",
        LineSensitivity.Boost => "Boost",
        _ => "-10dBV",
    };

    public static string Label(ClockSource value) => value switch
    {
        ClockSource.Internal => "Internal",
        _ => "AutoSync",
    };

    public static string Label(DeviceSwitch value) => value switch
    {
        DeviceSwitch.SpdifOptical => "S/PDIF optical",
        DeviceSwitch.SpdifPro => "S/PDIF pro",
        _ => "S/PDIF emphasis",
    };

    public static string Label(DeviceMode mode) => mode switch
    {
        DeviceMode.Pro => "PC mode",
        _ => "class-compliant mode",
    };
}
