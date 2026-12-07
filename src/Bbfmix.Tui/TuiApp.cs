using Bbfmix.Core.Devices;
using Bbfmix.Core.Hotplug;
using Bbfmix.Core.Logging;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.PipeWire;
using Bbfmix.Core.Session;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Bbfmix.Tui;

/// <summary>Why the interactive mixer stopped.</summary>
public enum TuiExit
{
    /// <summary>The user quit.</summary>
    Quit,

    /// <summary>
    /// The Babyface came back in the other USB mode. The backend already holds the new card; the
    /// caller starts the mixer again with a device for that mode.
    /// </summary>
    ModeChanged,
}

/// <summary>Runs the interactive mixer until the user quits.</summary>
public static class TuiApp
{
    /// <param name="hotplug">Null with <c>--fake</c>, which must not install anything.</param>
    /// <param name="device">The backend the sessions use; it survives an unplug.</param>
    /// <param name="reopen">Opens the Babyface again after it was plugged back in; throws while it isn't there.</param>
    public static TuiExit Run(MixerSession session, RoutingSession routing, HotplugSetup? hotplug, ReconnectingBackend device, Func<IMixerBackend> reopen)
    {
        var exit = TuiExit.Quit;
        using var app = Application.Create().Init();
        using var top = new Runnable { Width = Dim.Fill(), Height = Dim.Fill() };
        var view = new MixerView(session, routing, hotplug, () => app.RequestStop());
        top.Add(view);

        // Change events come from the backend's thread. Redraw once per burst (applying a preset
        // changes hundreds of controls), on the UI thread.
        var pending = 0;
        void OnChanged(object? sender, EventArgs e)
        {
            if (Interlocked.Exchange(ref pending, 1) == 0)
            {
                app.Invoke(() =>
                {
                    Volatile.Write(ref pending, 0);
                    view.SetNeedsDraw();
                });
            }
        }

        session.Changed += OnChanged;
        device.Disconnected += OnChanged; // shows the "unplugged" screen

        // Every 2 seconds: while the Babyface is unplugged, try to open it again; and let the
        // Routing and Setup screens notice a Babyface that shows up in PipeWire later.
        app.AddTimeout(TimeSpan.FromSeconds(2), () =>
        {
            if (!device.IsConnected)
            {
                if (TryReconnect(device, reopen, view, session.Model.Mode))
                {
                    exit = TuiExit.ModeChanged;
                    app.RequestStop();
                }
            }

            view.Tick();
            return true;
        });
        try
        {
            view.SetFocus();
            app.Run(top);
        }
        finally
        {
            device.Disconnected -= OnChanged;
            session.Changed -= OnChanged;
            if (device.IsConnected && exit == TuiExit.Quit)
            {
                session.EndSolos(); // not after a mode change: the solos were on the old mode's mixer
            }
        }

        return exit;
    }

    /// <summary>Opens the Babyface again if it is back. True when it came back in another mode.</summary>
    private static bool TryReconnect(ReconnectingBackend device, Func<IMixerBackend> reopen, MixerView view, DeviceMode mode)
    {
        IMixerBackend fresh;
        try
        {
            fresh = reopen();
        }
        catch (Exception ex) when (ex is MixerException or IOException)
        {
            Log.Debug($"Babyface not back yet: {ex.Message}");
            return false;
        }

        device.Replace(fresh);
        if (MixerDevices.ModeOf(fresh) != mode)
        {
            Log.Info($"The Babyface came back in {SettingNames.Label(MixerDevices.ModeOf(fresh))}");
            return true;
        }

        view.Reconnected();
        return false;
    }
}
