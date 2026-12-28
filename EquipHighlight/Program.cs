using System;
using System.IO;
using System.Reflection;

namespace EquipHighlight
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var dir = AppDomain.CurrentDomain.BaseDirectory;
            Log.Write("launcher start dir=" + dir);
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                try
                {
                    var n = new AssemblyName(e.Name).Name;
                    if (n.Equals("LanRen2", StringComparison.OrdinalIgnoreCase)) return null;
                    var p = Path.Combine(dir, n + ".dll");
                    if (!File.Exists(p)) p = Path.Combine(dir, n + ".exe");
                    return File.Exists(p) ? Assembly.LoadFrom(p) : null;
                }
                catch { return null; }
            };
            Highlighter.Bootstrap();
            Log.Write("bootstrap ok");
            var game = Assembly.Load("LanRen2");
            try
            {
                var f = typeof(System.Windows.Application).GetField("_resourceAssembly",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                if (f != null) f.SetValue(null, game);
                Log.Write("resource assembly patched via field");
            }
            catch (Exception ex) { Log.Write("resource patch fail: " + ex.Message); }
            Log.Write("game asm loaded");
            foreach (var f in Directory.GetFiles(dir, "*.dll"))
            {
                if (Path.GetFileName(f).Equals("LanRen2.dll", StringComparison.OrdinalIgnoreCase)) continue;
                try { Assembly.LoadFrom(f); }
                catch (Exception ex) { Log.Write("preload fail " + Path.GetFileName(f) + ": " + ex.Message); }
            }
            Log.Write("preload done");
            var ep = game.EntryPoint;
            object r;
            if (ep.GetParameters().Length == 0)
                r = ep.Invoke(null, null);
            else
                r = ep.Invoke(null, new object[] { args });
            Log.Write("entry invoked, returned " + (r is int i2 ? i2.ToString() : "void"));
            return r is int i ? i : 0;
        }
    }
}
