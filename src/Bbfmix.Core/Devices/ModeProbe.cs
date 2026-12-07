namespace Bbfmix.Core.Devices;

/// <summary>A Babyface Pro on the USB bus, whatever drives it.</summary>
/// <param name="Port">The USB port in sysfs, such as <c>1-2.2.2</c>.</param>
/// <param name="Drivers">The kernel drivers bound to its interfaces; empty when none is.</param>
public sealed record BabyfaceUsb(DeviceMode Mode, string Port, string Product, IReadOnlyList<string> Drivers)
{
    public string UsbId => $"{ModeProbe.VendorId}:{(Mode == DeviceMode.Pro ? ModeProbe.PcProductId : ModeProbe.CcProductId)}";

    /// <summary>True when the driver this mode needs has the unit (snd-usb-audio, snd-usb-babyface-pro).</summary>
    public bool IsDriven => Drivers.Contains(Mode == DeviceMode.Pro ? ModeProbe.PcUsbDriver : ModeProbe.CcUsbDriver);
}

/// <summary>The units on the bus and the state of the PC-mode driver.</summary>
/// <param name="DriverInstalled">The PC-mode driver's module is there for the running kernel.</param>
/// <param name="DriverLoaded">The PC-mode driver's module is loaded.</param>
public sealed record ModeStatus(IReadOnlyList<BabyfaceUsb> Units, string KernelRelease, bool DriverInstalled, bool DriverLoaded)
{
    /// <summary>
    /// Why no Babyface card shows up although a unit is plugged in, or null when that isn't the case
    /// (no unit at all, or its driver has it).
    /// </summary>
    public string? NoCardExplanation()
    {
        var unit = Units.FirstOrDefault(u => !u.IsDriven);
        if (unit is null || Units.Any(u => u.IsDriven))
        {
            return null;
        }

        if (unit.Mode == DeviceMode.ClassCompliant)
        {
            return $"The Babyface Pro is plugged in (USB {unit.UsbId}, class-compliant mode), but snd-usb-audio doesn't have it" +
                (unit.Drivers.Count > 0 ? $" ({string.Join(", ", unit.Drivers)} does)" : "") + ". Unplug it and plug it back in.";
        }

        var start = $"The Babyface Pro is in PC mode (USB {unit.UsbId}), which needs the out-of-tree driver {ModeProbe.PcModule}";
        return !DriverInstalled
            ? $"{start}, and it isn't installed for this kernel ({KernelRelease}). \"bbfmix mode\" shows how to install it, or how to switch the unit back to class-compliant mode."
            : !DriverLoaded
                ? $"{start}. It is installed but not loaded: unplug the Babyface and plug it back in (or run \"sudo modprobe {ModeProbe.PcModule}\")."
                : $"{start}. It is loaded but doesn't have the unit: unplug the Babyface and plug it back in, and check \"journalctl -k\" for its messages.";
    }

    /// <summary>The state in words, for <c>bbfmix mode</c> and the Setup screen.</summary>
    public IReadOnlyList<StatusLine> Lines()
    {
        var lines = new List<StatusLine>();
        if (Units.Count == 0)
        {
            lines.Add(new("Babyface         ○ not on the USB bus", StatusLevel.Optional));
        }

        foreach (var unit in Units)
        {
            var driver = unit.Drivers.Count == 0 ? "no driver has it" : "driver " + string.Join(", ", unit.Drivers);
            lines.Add(new($"Babyface         {(unit.IsDriven ? "●" : "⚠")} {SettingNames.Label(unit.Mode)} (USB {unit.UsbId}, port {unit.Port}), {driver}",
                unit.IsDriven ? StatusLevel.Ok : StatusLevel.Problem));
        }

        var needed = Units.Any(u => u.Mode == DeviceMode.Pro);
        var level = needed ? StatusLevel.Problem : StatusLevel.Optional;
        lines.Add((DriverInstalled, DriverLoaded) switch
        {
            (_, true) => new($"PC-mode driver   ● {ModeProbe.PcModule} loaded", StatusLevel.Ok),
            (true, _) => new($"PC-mode driver   ● {ModeProbe.PcModule} installed for {KernelRelease}, loads when the unit is in PC mode",
                needed ? StatusLevel.Problem : StatusLevel.Ok),
            _ => new($"PC-mode driver   ○ {ModeProbe.PcModule} not installed for {KernelRelease} (only needed for PC mode)", level),
        });
        return lines;
    }

    /// <summary>How to install the driver, switch modes, and undo both. bbfmix runs none of it.</summary>
    public IReadOnlyList<string> Instructions() =>
    [
        "PC mode (RME's own USB mode) gives EQ, width, DIM, loopback and the FX bus; class-compliant",
        "mode needs no extra driver. bbfmix works in both. PC mode needs the out-of-tree driver",
        $"{ModeProbe.PcModule} ({ModeProbe.PcDriverUrl}, GPL-2.0, not in the kernel yet).",
        "",
        .. DriverInstalled
            ? (string[])[$"The driver is installed for {KernelRelease}.", ""]
            :
            [
                "Install the driver (Arch Linux, from the AUR; needs your kernel's headers package):",
                $"  paru -S {ModeProbe.PcAurPackage}        (or yay, or git clone + makepkg -si)",
                "  Other distributions: build it with DKMS as its README describes.",
                "  With Secure Boot on, the module must be signed (see the driver's README).",
                "",
            ],
        "Switch the unit between the modes (the same way both ways):",
        "  1. Unplug the USB cable.",
        "  2. Hold SELECT and DIM on the Babyface and plug the cable back in.",
        "  3. Let go when the unit has started. \"bbfmix mode\" shows the new mode.",
        "  Switching to PC mode changes what you hear: the driver sets its own mix on load.",
        "",
        "Undo:",
        "  Switch the unit back to class-compliant mode as above, then remove the driver:",
        $"  sudo pacman -Rns {ModeProbe.PcAurPackage}",
    ];
}

/// <summary>
/// Finds Babyface units in sysfs and checks the PC-mode driver, without running anything. The
/// paths can be pointed elsewhere for tests.
/// </summary>
public sealed class ModeProbe(string sysRoot = "/sys", string modulesRoot = "/lib/modules", string? kernelRelease = null)
{
    public const string VendorId = "2a39";
    public const string CcProductId = "3fb0";
    public const string PcProductId = "3fc0";
    public const string CcUsbDriver = "snd-usb-audio";
    public const string PcUsbDriver = "snd-usb-babyface-pro";
    public const string PcModule = "snd-usb-babyface-pro";
    public const string PcAurPackage = "snd-usb-babyface-pro-dkms";
    public const string PcDriverUrl = "https://github.com/ismail-bahloul/babyface-pro-linux";

    public ModeStatus Probe()
    {
        var release = kernelRelease ?? ReadOrNull("/proc/sys/kernel/osrelease") ?? "unknown";
        return new ModeStatus(Units(), release, IsInstalled(release), Directory.Exists(Path.Combine(sysRoot, "module", PcModule.Replace('-', '_'))));
    }

    private List<BabyfaceUsb> Units()
    {
        var units = new List<BabyfaceUsb>();
        var devices = Path.Combine(sysRoot, "bus", "usb", "devices");
        if (!Directory.Exists(devices))
        {
            return units;
        }

        foreach (var dir in Directory.EnumerateDirectories(devices).Order(StringComparer.Ordinal))
        {
            if (ReadOrNull(Path.Combine(dir, "idVendor")) != VendorId)
            {
                continue;
            }

            var mode = ReadOrNull(Path.Combine(dir, "idProduct")) switch
            {
                CcProductId => DeviceMode.ClassCompliant,
                PcProductId => DeviceMode.Pro,
                _ => (DeviceMode?)null,
            };
            if (mode is null)
            {
                continue;
            }

            var port = Path.GetFileName(dir);
            var drivers = Directory.EnumerateDirectories(dir, port + ":*")
                .Select(i => Path.Combine(i, "driver"))
                .Where(Path.Exists)
                .Select(d => Path.GetFileName(new DirectoryInfo(d).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? d))
                .Distinct()
                .Order(StringComparer.Ordinal)
                .ToList();
            units.Add(new BabyfaceUsb(mode.Value, port, ReadOrNull(Path.Combine(dir, "product")) ?? "Babyface Pro", drivers));
        }

        return units;
    }

    // depmod lists every module of a kernel in modules.dep, DKMS ones included.
    private bool IsInstalled(string release)
    {
        var dep = ReadOrNull(Path.Combine(modulesRoot, release, "modules.dep"));
        return dep is not null && dep.Contains($"/{PcModule}.ko", StringComparison.Ordinal);
    }

    private static string? ReadOrNull(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
