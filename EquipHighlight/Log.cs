using System;
using System.Collections.Generic;

namespace EquipHighlight
{
    internal static class Log
    {
        internal static int _n;
        private static readonly List<string> _buf = new List<string>();

        internal static void Write(string msg)
        {
            if (_n > 4000) return;
            _n++;
            _buf.Add(DateTime.Now.ToString("HH:mm:ss.fff ") + msg);
            if (_buf.Count >= 8) Flush();
        }

        internal static void Flush()
        {
            if (_buf.Count == 0) return;
            try
            {
                var p = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "EquipHighlight.log");
                System.IO.File.AppendAllText(p,
                    string.Join("\r\n", _buf.ToArray()) + "\r\n");
                _buf.Clear();
            }
            catch
            {
                try
                {
                    var p2 = System.IO.Path.Combine(
                        System.IO.Path.GetTempPath(), "EquipHighlight.log");
                    System.IO.File.AppendAllText(p2,
                        string.Join("\r\n", _buf.ToArray()) + "\r\n");
                }
                catch { }
                _buf.Clear();
            }
        }
    }
}
