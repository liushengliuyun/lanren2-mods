using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace EquipHighlight
{
    internal static class ShutdownGuard
    {
        private static bool _done;
        private static DispatcherTimer _steamTimer;

        internal static void InstallOnce()
        {
            if (_done) return;
            var app = Application.Current;
            if (app == null || app.MainWindow == null) return;
            _done = true;
            try
            {
                var mw = app.MainWindow;
                foreach (var f in mw.GetType().GetFields(
                    BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (f.FieldType == typeof(DispatcherTimer))
                    {
                        _steamTimer = f.GetValue(mw) as DispatcherTimer;
                        break;
                    }
                }
                Log.Write("shutdown guard: timer=" + (_steamTimer != null));
                mw.Closing += (s, e) => { StopSteamTimer("closing"); Log.Flush(); };
                app.Dispatcher.ShutdownStarted += (s, e) => { StopSteamTimer("shutdown"); Log.Flush(); };
                NeutralizeGameHandler(app);
            }
            catch (Exception ex) { Log.Write("guard fail: " + ex.Message); }
        }

        private static void StopSteamTimer(string why)
        {
            try
            {
                if (_steamTimer != null)
                {
                    _steamTimer.Stop();
                    Log.Write("steam timer stopped at " + why);
                }
            }
            catch { }
        }

        private static void NeutralizeGameHandler(Application app)
        {
            try
            {
                var disp = app.Dispatcher;
                var f = typeof(Dispatcher).GetField("UnhandledException",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (f == null) { Log.Write("guard: field missing"); return; }
                var cur = f.GetValue(disp) as Delegate;
                if (cur != null)
                {
                    foreach (var d in cur.GetInvocationList())
                    {
                        if (d.Target == app)
                        {
                            f.SetValue(disp, Delegate.Remove(cur, d));
                            Log.Write("game handler removed");
                            break;
                        }
                    }
                }
                disp.UnhandledException += (s, e) =>
                {
                    try
                    {
                        var msg = e.Exception != null
                            ? e.Exception.Message : "";
                        var ex0_msg_full = e.Exception != null
                            ? e.Exception.ToString() : "";
                        if (msg.Contains("Callback dispatcher")
                            || e.Dispatcher.HasShutdownStarted)
                        {
                            e.Handled = true;
                            return;
                        }
                        Log.Write("dispatch ex: " + ex0_msg_full);
                        Log.Flush();
                        e.Handled = true;
                    }
                    catch { e.Handled = true; }
                };
            }
            catch (Exception ex) { Log.Write("neutralize fail: " + ex.Message); }
        }
    }
}
