using Bbfmix.Core.Hotplug;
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
    public static void Run(MixerSession session, RoutingSession routing, HotplugSetup? hotplug)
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
        try
        {
            view.SetFocus();
            app.Run(top);
        }
        finally
        {
            session.Changed -= OnChanged;
            session.EndSolos();
        }
    }
}
