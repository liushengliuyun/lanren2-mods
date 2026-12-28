using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BaseDll;
using LanRen2;
using LanRen2.Logic;
using LanRen2.UI;

namespace EquipHighlight
{
    internal static class BattleBatcher
    {
        private static readonly List<WeakReference> _wins = new List<WeakReference>();
        private static FieldInfo _groundField;
        private static MethodInfo _tickMethod;
        private static FieldInfo _timerField;
        private static bool _running;
        private static bool _stopReq;
        private static int _target;
        private static int _done;
        private static int _losses;
        private static readonly Dictionary<string, ulong> _loot
            = new Dictionary<string, ulong>();
        private static TextBlock _progress;
        private static StackPanel _bar;
        private static DispatcherTimer _chunk;
        private static readonly List<Spec> _specs = new List<Spec>();

        private sealed class Spec
        {
            public GUID id;
            public GUID prefix;
        }

        internal static void OnBattleWindow(InitiativeBattleWindow win)
        {
            for (int i = _wins.Count - 1; i >= 0; i--)
            {
                if (_wins[i].Target == (object)win) { Capture(win); return; }
                if (!_wins[i].IsAlive) _wins.RemoveAt(i);
            }
            _wins.Add(new WeakReference(win));
            Capture(win);
            try { InjectBar(win); } catch (Exception ex) { Log.Write("inject fail: " + ex.Message); }
        }

        private static FieldInfo GroundField()
        {
            if (_groundField == null)
            {
                foreach (var f in typeof(InitiativeBattleWindow).GetFields(
                    BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (f.FieldType == typeof(BattleGroundPanel)) { _groundField = f; break; }
                }
            }
            return _groundField;
        }

        private static void Capture(InitiativeBattleWindow win)
        {
            try
            {
                var gf = GroundField();
                if (gf == null) return;
                var g = gf.GetValue(win) as BattleGroundPanel;
                if (g == null) return;
                _specs.Clear();
                foreach (var u in g.EnemyTeam)
                {
                    var m = u.RelateObj as Monster;
                    if (m == null) continue;
                    var sp = new Spec();
                    sp.id = m.TableID;
                    try
                    {
                        if (m.PrefixTableData != null) sp.prefix = m.PrefixTableData.TableID;
                    }
                    catch { }
                    _specs.Add(sp);
                }
                Log.Write("battle captured enemies=" + _specs.Count);
            }
            catch (Exception ex) { Log.Write("capture fail: " + ex.Message); }
        }

        private static void InjectBar(InitiativeBattleWindow win)
        {
            var host = FindGrid(win);
            if (host == null) { Log.Write("no grid host"); return; }
            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(4),
                IsHitTestVisible = true
            };
            var back = new SolidColorBrush(Color.FromArgb(200, 30, 30, 30));
            back.Freeze();
            var grid2 = new Grid();
            var backdrop = new Border
            {
                Background = back,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 3, 6, 3),
                IsHitTestVisible = false
            };
            grid2.Children.Add(backdrop);
            grid2.Children.Add(bar);
            bar.Margin = new Thickness(6, 3, 6, 3);
            var bd = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Tag = "EQBAR",
                Child = grid2
            };
            bar.Children.Add(new TextBlock
            {
                Text = "\u6279\u91CF\u6311\u6218:",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brushes.White,
                Margin = new Thickness(0, 0, 6, 0)
            });
            AddBtn(bar, "\u00d7100", 100);
            AddBtn(bar, "\u00d71000", 1000);
            AddBtn(bar, "\u00d710000", 10000);
            var stopB = new Button
            {
                IsHitTestVisible = true,
                Content = "\u505c\u6b62",
                MinWidth = 44,
                Height = 22,
                Margin = new Thickness(4, 0, 0, 0)
            };
            stopB.Click += (s, e) => { _stopReq = true; };
            bar.Children.Add(stopB);
            _progress = new TextBlock
            {
                Text = "",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brushes.Yellow,
                Margin = new Thickness(8, 0, 0, 0)
            };
            bar.Children.Add(_progress);
            host.Children.Add(bd);
            Grid.SetZIndex(bd, 999);
            _bar = bar;
        }

        private static void AddBtn(StackPanel bar, string label, int n)
        {
            var b = new Button
            {
                IsHitTestVisible = true,
                Content = label,
                MinWidth = 56,
                Height = 22,
                Margin = new Thickness(3, 0, 3, 0)
            };
            int captured = n;
            b.Click += (s, e) => Start(captured);
            bar.Children.Add(b);
        }

        private static Grid FindGrid(DependencyObject o)
        {
            var q = new Queue<DependencyObject>();
            q.Enqueue(o);
            while (q.Count > 0)
            {
                var x = q.Dequeue();
                if (x is Grid g) return g;
                int n = VisualTreeHelper.GetChildrenCount(x);
                for (int i = 0; i < n; i++) q.Enqueue(VisualTreeHelper.GetChild(x, i));
            }
            return null;
        }

        private static void Start(int target)
        {
            if (_running) return;
            var role = GameController.CurrentRole;
            if (role == null) return;
            if (_specs.Count == 0) { MessageBox.Show("\u5148\u6253\u4e00\u573a\u624d\u80fd\u91cd\u590d"); return; }
            _running = true;
            _stopReq = false;
            _target = target;
            _done = 0;
            _losses = 0;
            _loot.Clear();
            if (_chunk != null) { _chunk.Stop(); }
            _chunk = new DispatcherTimer(DispatcherPriority.Input);
            _chunk.Interval = TimeSpan.FromMilliseconds(10);
            _chunk.Tick += ChunkTick;
            _chunk.Start();
        }

        private static void ChunkTick(object s, EventArgs e)
        {
            if (_stopReq || GameController.CurrentRole == null)
            {
                Finish(true);
                return;
            }
            for (int i = 0; i < 50 && _done < _target; i++)
            {
                var g = CurrentGround();
                if (g == null) { Finish(true); return; }
                bool win = RunOneBattle(g);
                if (win)
                {
                    CollectLoot(g);
                    _done++;
                }
                else
                {
                    _losses++;
                    Finish(false);
                    return;
                }
            }
            if (_progress != null)
                _progress.Text = string.Format(
                    "\u5df2\u5b8c\u6210 {0}/{1}", _done, _target);
            if (_done >= _target) Finish(false);
        }

        private static BattleGroundPanel CurrentGround()
        {
            for (int i = _wins.Count - 1; i >= 0; i--)
            {
                var w = _wins[i].Target as InitiativeBattleWindow;
                if (w == null) { _wins.RemoveAt(i); continue; }
                var gf = GroundField();
                if (gf == null) return null;
                return gf.GetValue(w) as BattleGroundPanel;
            }
            return null;
        }

        private static bool RunOneBattle(BattleGroundPanel g)
        {
            try
            {
                var role = GameController.CurrentRole;
                if (role == null) return false;
                var enemies = new List<BattleUnit>();
                foreach (var sp in _specs)
                {
                    var m = Monster.CreateMonster(sp.id, sp.prefix);
                    if (m != null) enemies.Add(m.GetBattleUnit());
                }
                if (enemies.Count == 0) return false;
                BattleUnit ru; BattleUnit pu;
                role.Battle.GetBattleUnites(out ru, out pu);
                g.InitRoleTeam(ru, pu);
                g.InitEnemyTeam(enemies.ToArray());
                g.StartBattle(true);
                StopTimer(g);
                if (_tickMethod == null)
                {
                    foreach (var m2 in typeof(BattleGroundPanel).GetMethods(
                        BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        var ps = m2.GetParameters();
                        if (ps.Length == 2 && ps[0].ParameterType == typeof(object)
                            && ps[1].ParameterType.Name == "ElapsedEventArgs")
                        { _tickMethod = m2; break; }
                    }
                }
                if (_tickMethod == null) return false;
                int guard = 0;
                while (g.BattleState == BattleStateEnum.InBattle && guard < 2000)
                {
                    _tickMethod.Invoke(g, new object[] { null, null });
                    guard++;
                }
                return g.BattleState == BattleStateEnum.Win;
            }
            catch (Exception ex)
            {
                Log.Write("battle fail: " + ex.Message);
                return false;
            }
        }

        private static void StopTimer(BattleGroundPanel g)
        {
            try
            {
                if (_timerField == null)
                {
                    foreach (var f in typeof(BattleGroundPanel).GetFields(
                        BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (f.FieldType == typeof(System.Timers.Timer))
                        { _timerField = f; break; }
                    }
                }
                var t = _timerField.GetValue(g) as System.Timers.Timer;
                if (t != null) t.Stop();
            }
            catch { }
        }

        private static void CollectLoot(BattleGroundPanel g)
        {
            try
            {
                var role = GameController.CurrentRole;
                if (role == null) return;
                var dict = new Dictionary<GUID, double>();
                g.CalculateBaseLoot(dict);
                MapBatcher.CalcMonsterLootAlive(g, dict, MapBatcher.GetDP(role));
                var bag = new EntityContainerList();
                var param = new CreateFactoryParam();
                param.Level = g.GetBattleLevel();
                foreach (var key in new List<GUID>(dict.Keys))
                {
                    var list = CreateFactory.CreateEntitys(
                        key, dict[key].ToUlong(), param);
                    bag.Pick(list);
                }
                var list2 = bag.ToList();
                role.BattleEnd(true, g.EnemyTeam, list2, false);
                if (list2.Count > 0)
                    role.Pick(PickSourceEnum.Loot, list2.ToArray());
                foreach (var e2 in list2)
                {
                    if (_loot.ContainsKey(e2.Name)) _loot[e2.Name] += e2.StackNum;
                    else _loot[e2.Name] = e2.StackNum;
                }
            }
            catch (Exception ex) { Log.Write("loot fail: " + ex.Message); }
        }

        private static void Finish(bool stopped)
        {
            if (_chunk != null) { _chunk.Stop(); _chunk = null; }
            _running = false;
            if (_progress != null)
                _progress.Text = stopped
                    ? string.Format("\u5df2\u505c\u6b62 ({0})", _done)
                    : string.Format("\u5b8c\u6210 {0}", _done);
            var sb = new System.Text.StringBuilder();
            sb.Append("\u80dc\u573a: ").Append(_done);
            sb.Append("  \u8d25\u573a: ").Append(_losses);
            if (_loot.Count > 0)
            {
                sb.AppendLine().Append("\u6218\u5229\u54c1\u7edf\u8ba1:");
                int shown = 0;
                foreach (var kv in _loot)
                {
                    if (shown >= 20) { sb.AppendLine().Append("..."); break; }
                    sb.AppendLine().Append(kv.Key).Append(" x").Append(kv.Value);
                    shown++;
                }
            }
            MessageBox.Show(sb.ToString(), "EquipHighlight");
        }
    }
}
