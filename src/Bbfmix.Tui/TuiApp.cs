using Bbfmix.Core.Hotplug;
using Bbfmix.Core.Logging;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.PipeWire;
using Bbfmix.Core.Session;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Bbfmix.Tui;

/// <summary>Runs the interactive mixer until the user quits.</summary>
public static class TuiApp
{
    /// <param name="hotplug">Null with <c>--fake</c>, which must not install anything.</param>
    /// <param name="device">The backend the sessions use; it survives an unplug.</param>
    /// <param name="reopen">Opens the Babyface again after it was plugged back in; throws while it isn't there.</param>
    public static void Run(MixerSession session, RoutingSession routing, HotplugSetup? hotplug, ReconnectingBackend device, Func<IMixerBackend> reopen)
    {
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
                TryReconnect(device, reopen, view);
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
            if (device.IsConnected)
            {
                session.EndSolos();
            }
        }
    }

    private static void TryReconnect(ReconnectingBackend device, Func<IMixerBackend> reopen, MixerView view)
    {
        IMixerBackend fresh;
        try
        {
            fresh = reopen();
        }
        catch (Exception ex) when (ex is MixerException or IOException)
        {
            Log.Debug($"Babyface not back yet: {ex.Message}");
            return;
        }

        device.Replace(fresh);
        view.Reconnected();
    }
}
