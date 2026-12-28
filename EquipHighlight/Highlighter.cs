using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading; 

using LanRen2;
using LanRen2.Logic;
using LanRen2.UI;
namespace EquipHighlight
{
    public static class Highlighter
    {
        private static readonly List<WeakReference> _panels = new List<WeakReference>();
        private static SkillComponent _comp;
        private static FieldInfo _listField;
        private static DispatcherTimer _timer;
        private static bool _installed;
        private static bool _marked;
        private static readonly Brush _gold;
        private static readonly Brush _tint;
        private static readonly Brush _badgeBack;
        private static readonly Brush _badgeFore;
        private static readonly ConditionalWeakTable<ListBoxItem, Box> _orig
            = new ConditionalWeakTable<ListBoxItem, Box>();
        private static int _okBorder, _nullBorder, _badges;
        private static string _lastSig;
        private static string _lastTitle;

        static Highlighter()
        {
            var g = new SolidColorBrush(Color.FromArgb(255, 255, 215, 0));
            g.Freeze();
            _gold = g;
            var t = new SolidColorBrush(Color.FromArgb(90, 255, 215, 0));
            t.Freeze();
            _tint = t;
            var bb = new SolidColorBrush(Color.FromArgb(235, 255, 215, 0));
            bb.Freeze();
            _badgeBack = bb;
            var bf = new SolidColorBrush(Color.FromArgb(255, 45, 25, 0));
            bf.Freeze();
            _badgeFore = bf;
        }

        private static FieldInfo ListField()
        {
            if (_listField != null) return _listField;
            var t = typeof(SkillInventoryPanel);
            _listField = t.GetField("skillListControl",
                BindingFlags.NonPublic | BindingFlags.Instance);
            if (_listField == null)
            {
                foreach (var f in t.GetFields(BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (f.FieldType == typeof(ListBox)) { _listField = f; break; }
                }
            }
            return _listField;
        }

        private sealed class Box
        {
            public Border border;
            public Brush brush;
            public Thickness th;
            public Brush bg;
            public UIElement origChild;
            public bool appliedToContainer;
            public string skillId;
        }
        private static System.Threading.Timer _bootPoll;

        public static void Bootstrap()
        {
            _bootPoll = new System.Threading.Timer(_ =>
            {
                try
                {
                    var app = System.Windows.Application.Current;
                    if (app == null) return;
                    _bootPoll.Dispose();
                    _bootPoll = null;
                    app.Dispatcher.BeginInvoke(new Action(Install));
                }
                catch { }
            }, null, 800, 300);
        }

        internal static void Install()
        {
            if (_installed) return;
            try
            {
                ShutdownGuard.InstallOnce();
                var app0 = Application.Current;
                if (app0 != null)
                    app0.DispatcherUnhandledException += (s0, e0) =>
                    {
                        if (e0.Exception != null
                            && e0.Exception.Message.Contains("Callback dispatcher"))
                            e0.Handled = true;
                    };
            }
            catch { }
            _installed = true;
            _timer = new DispatcherTimer(DispatcherPriority.Input);
            _timer.Interval = TimeSpan.FromMilliseconds(120);
            _timer.Tick += (s, e) => Scan();
            _timer.Start();
            Log.Write("install v5 timer started");
        }

        private static void Scan()
        {
            try
            {
                var app = Application.Current;
                if (app == null) return;
                if (!_marked)
                {
                    var mw = app.MainWindow;
                    if (mw != null)
                    {
                        string mt = mw.Title ?? "";
                        if (!mt.Contains("[EQ-ALIVE]"))
                            mw.Title = mt + " [EQ-ALIVE]";
                        _marked = true;
                        InstallClickSpy(mw);
                    }
                }
                foreach (Window w in app.Windows)
                {
                    try { Walk(w); }
                    catch (Exception exw)
                    {
                        if (_walkFails < 20)
                        {
                            _walkFails++;
                            Log.Write("walk fail: " + exw.Message);
                        }
                    }
                }
                var role = GameController.CurrentRole;
                var comp = role != null ? role.Skill : null;
                if (!ReferenceEquals(comp, _comp))
                {
                    Resub(comp);
                    if (comp != null)
                    {
                        MapBooster.LoadBagCfg();
                        MapBooster.ApplyBagCapacity();
                        MapBatcher.RestoreOrClampHunger();
                    }
                }
                RefreshAll();
            }
            catch { }
            if (++_tickCount % 50 == 0) Log.Flush();
        }
        private static int _tickCount;
        private static int _walkFails;
        private static bool _spyDone;
        private static int _clickLogs;

        // 诊断：记录每次鼠标点击命中的元素链（含 handled），定位点击被谁拦截
        internal static void InstallClickSpy(Window mw)
        {
            if (_spyDone || mw == null) return;
            _spyDone = true;
            mw.AddHandler(System.Windows.UIElement.PreviewMouseDownEvent,
                new MouseButtonEventHandler((s, e) =>
            {
                try
                {
                    if (_clickLogs > 300) return;
                    _clickLogs++;
                    DependencyObject src = e.OriginalSource as DependencyObject;
                    var chain = new System.Text.StringBuilder();
                    string eq = "";
                    int depth = 0;
                    while (src != null && depth < 10)
                    {
                        chain.Append('/').Append(src.GetType().Name);
                        if (eq == "" && src is FrameworkElement fe2
                            && "EQBAR".Equals(fe2.Tag as string))
                            eq = " [EQBAR]";
                        src = ParentOf(src);
                        depth++;
                    }
                    var pt = e.GetPosition(mw);
                    Log.Write("click#" + _clickLogs + " cc=" + e.ClickCount
                        + " pos=" + (int)pt.X + "," + (int)pt.Y
                        + " handled=" + e.Handled + eq + " " + chain);
                }
                catch { }
            }), true);
            Log.Write("click spy on");
        }

        private static void Resub(SkillComponent comp)
        {
            if (_comp != null)
            {
                _comp.OnConfigSkillChanged -= RefreshAll;
                _comp.OnSkillSlotChanged -= RefreshAll;
            }
            _comp = comp;
            Log.Write("comp=" + (comp != null ? "bound" : "null"));
            if (comp != null)
            {
                comp.OnConfigSkillChanged += RefreshAll;
                comp.OnSkillSlotChanged += RefreshAll;
            }
        }

        private static void Walk(DependencyObject o)
        {
            int n = VisualTreeHelper.GetChildrenCount(o);
            for (int i = 0; i < n; i++)
            {
                var ch = VisualTreeHelper.GetChild(o, i);
                if (ch is SkillInventoryPanel) Hook((SkillInventoryPanel)ch);
                if (ch is InitiativeBattleWindow) BattleBatcher.OnBattleWindow((InitiativeBattleWindow)ch);
                if (ch is GateModeMap) MapBooster.OnMap(ch);
                if (ch is ExploreModeMap) MapBooster.OnMap(ch);
                if (ch is TowerModeMap) MapBooster.OnMap(ch);
                if (ch is BossModeMap) MapBooster.OnMap(ch);
                if (ch is ExpeditionModeMap) MapBooster.OnMap(ch);
                if (ch is HomeModeMap) MapBooster.OnMap(ch);
                
                Walk(ch);
            }
        }

        private static void Hook(SkillInventoryPanel p)
        {
            for (int i = 0; i < _panels.Count; i++)
            {
                if (_panels[i].Target == p) return;
            }
            _panels.Add(new WeakReference(p));
            Log.Write("panel hooked total=" + _panels.Count);
            try
            {
                var lb = ListField().GetValue(p) as ListBox;
                if (lb != null)
                {
                    lb.ItemContainerGenerator.StatusChanged += (s2, e2) =>
                    {
                        try
                        {
                            if (lb.ItemContainerGenerator.Status
                                == System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
                            {
                                lb.Dispatcher.BeginInvoke(
                                    new Action(RefreshAll),
                                    System.Windows.Threading.DispatcherPriority.Loaded);
                            }
                        }
                        catch { }
                    };
                }
                EnsureSwapHook(p);
            }
            catch { }
        }

        private static void RefreshAll()
        {
            List<SkillInventoryPanel> live = new List<SkillInventoryPanel>();
            for (int i = _panels.Count - 1; i >= 0; i--)
            {
                var p = _panels[i].Target as SkillInventoryPanel;
                if (p == null) { _panels.RemoveAt(i); continue; }
                live.Add(p);
            }
            var role = GameController.CurrentRole;
            if (role == null)
            {
                foreach (var p in live) UnhighlightPanel(p);
                return;
            }
            foreach (var p in live)
            {
                try { HighlightPanel(p, role); }
                catch (Exception ex) { Log.Write("hl panel fail: " + ex.Message); }
            }
        }

        private static void HighlightPanel(SkillInventoryPanel p, Role role)
        {
            var lb = ListField().GetValue(p) as ListBox;
            if (lb == null) return;
            int containers = 0;
            for (int i = 0; i < lb.Items.Count; i++)
            {
                var skill = lb.Items[i] as Skill;
                if (skill == null) continue;
                var c = lb.ItemContainerGenerator.ContainerFromItem(skill) as ListBoxItem;
                if (c == null) continue;
                containers++;
                bool on = false;
                try { on = role.Skill.IsOnEquip(skill); } catch { }
                try { Apply(c, on); } catch (Exception ex) { Log.Write("hl item fail: " + ex.Message); }
            }
            if (_lastSig != lb.Items.Count + "/" + containers)
            {
                _lastSig = lb.Items.Count + "/" + containers;
                Log.Write("items=" + lb.Items.Count + " containers=" + containers);
            }
        }

        // 游戏自己的双击在 UIInventoryListItem.MouseDown(ClickCount>1) -> Role.UseEntity -> EquipSkill。
        // 若目标技能存在冲突已装备技能，EquipSkill 会直接拒绝（弹“技能冲突”）。
        // 所以在 Preview 阶段（早于游戏的 MouseDown 冒泡）先卸掉冲突技能，让游戏自己的
        // EquipSkill 顺利把目标装进空出来的槽位。
        // 挂在 SkillInventoryPanel 上，handledEventsToo=true，保证 ListBox 吞事件也能收到。
        private static readonly ConditionalWeakTable<SkillInventoryPanel, object> _swapPanel
            = new ConditionalWeakTable<SkillInventoryPanel, object>();

        private static void EnsureSwapHook(SkillInventoryPanel p)
        {
            if (_swapPanel.TryGetValue(p, out _)) return;
            _swapPanel.Add(p, new object());
            p.AddHandler(System.Windows.UIElement.PreviewMouseDownEvent,
                new MouseButtonEventHandler(OnPanelPreviewDown), true);
            Log.Write("swap hook on panel");
        }

        private static void OnPanelPreviewDown(object sender, MouseButtonEventArgs e)
        {
            try
            {
                if (e.ClickCount < 2) return;
                DependencyObject d = e.OriginalSource as DependencyObject;
                UIInventoryListItem item = null;
                while (d != null)
                {
                    if (d is System.Windows.Controls.Primitives.ButtonBase) return;
                    if (d is UIInventoryListItem it) { item = it; break; }
                    d = ParentOf(d);
                }
                if (item == null) return;
                var sk = item.DataContext as Skill;
                var role = GameController.CurrentRole;
                if (sk == null || role == null) return;
                var comp = role.Skill;
                bool equipped = comp.IsOnEquip(sk);
                var conflict = equipped ? null : comp.FindActivateConflictSkill(sk.TableID);
                Log.Write("swap click sk=" + sk.TableID.IDStr + " eq=" + equipped
                    + " conflict=" + (conflict != null ? conflict.TableID.IDStr : "none"));
                Log.Flush();
                if (equipped || conflict == null) return;
                int guard = 0;
                while (guard++ < 8)
                {
                    var cf = comp.FindActivateConflictSkill(sk.TableID);
                    if (cf == null) break;
                    comp.UnequipSkill(cf.TableID);
                    cf.NotityChanged();
                    Log.Write("swap pre-unequip " + cf.TableID.IDStr);
                }
                Log.Flush();
            }
            catch (Exception ex) { Log.Write("swap fail: " + ex.Message); Log.Flush(); }
        }

        private static DependencyObject ParentOf(DependencyObject d)
        {
            if (d == null) return null;
            if (d is Visual || d is System.Windows.Media.Media3D.Visual3D)
                return VisualTreeHelper.GetParent(d);
            return LogicalTreeHelper.GetParent(d);
        }

        private static void UnhighlightPanel(SkillInventoryPanel p)
        {
            var lb = ListField().GetValue(p) as ListBox;
            if (lb == null) return;
            int containers = 0;
            for (int i = 0; i < lb.Items.Count; i++)
            {
                var c = lb.ItemContainerGenerator.ContainerFromItem(lb.Items[i]) as ListBoxItem;
                if (c != null) Clear(c);
            }
        }

        private static void Apply(ListBoxItem c, bool on)
        {
            try
            {
                if (!on) { Clear(c); return; }
                var ds = c.DataContext as Skill;
                string sid = ds != null ? ds.TableID.ToString() : "?";
                Box box;
                if (_orig.TryGetValue(c, out box))
                {
                    if (box.skillId == sid) return;
                    Clear(c);
                }
                Border b = FindBorder(c);
                if (b == null) _nullBorder++; else _okBorder++;
                Log.Write("apply skill=" + sid
                    + " border=" + (b == null ? "NULL" : "ok")
                    + " child=" + (b != null && b.Child == null ? "NULL" : "ok"));
                if (b == null || b.Child == null) return;
                var nb = new Box();
                nb.border = b;
                nb.skillId = sid;
                AddBadge(b, nb);
                _orig.Add(c, nb);
            }
            catch (Exception ex)
            {
                Log.Write("apply fail: " + ex.Message);
                try { _orig.Remove(c); } catch { }
            }
        }

        private static void Clear(ListBoxItem c)
        {
            try
            {
                Box box;
                if (!_orig.TryGetValue(c, out box)) return;
                var b = box.border;
                if (b != null && box.origChild != null)
                {
                    var oc = box.origChild;
                    var g = b.Child as Grid;
                    if (g != null && ReferenceEquals(b.Child, g))
                    {
                        // origChild 仍挂在我们包装的 Grid 里，先移除再还原，
                        // 否则 b.Child=oc 会抛“元素已经是另一个元素的逻辑子元素”。
                        g.Children.Remove(oc);
                        b.Child = oc;
                    }
                    box.origChild = null;
                }
                _orig.Remove(c);
            }
            catch (Exception ex)
            {
                Log.Write("clear fail: " + ex.Message);
                try { _orig.Remove(c); } catch { }
            }
        }

        private static void AddBadge(Border b, Box nb)
        {
            var child = b.Child;
            if (child == null) return;
            var grid = new Grid();
            try
            {
                b.Child = null;
                var lp = LogicalTreeHelper.GetParent(child);
                if (lp != null)
                {
                    Log.Write("addbadge: child parented by " + lp.GetType().Name);
                    var pa = lp as System.Windows.Controls.Primitives.Popup;
                    var content = lp as ContentControl;
                    if (content != null && ReferenceEquals(content.Content, child)) content.Content = null;
                }
                grid.Children.Add(child);
                var badge = new Border
                {
                    Background = _badgeBack,
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(5, 1, 5, 2),
                    Margin = new Thickness(2),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    IsHitTestVisible = false
                };
                badge.Child = new TextBlock
                {
                    Text = "\u5DF2\u88C5\u5907",
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = _badgeFore
                };
                grid.Children.Add(badge);
                b.Child = grid;
                nb.origChild = child;
                _badges++;
            }
            catch
            {
                try { grid.Children.Remove(child); } catch { }
                try { if (b.Child == null) b.Child = child; } catch { }
                throw;
            }
        }


        private static Border FindBorder(DependencyObject o)
        {
            var q = new Queue<DependencyObject>();
            q.Enqueue(o);
            while (q.Count > 0)
            {
                var x = q.Dequeue();
                int n = VisualTreeHelper.GetChildrenCount(x);
                for (int i = 0; i < n; i++)
                {
                    var ch = VisualTreeHelper.GetChild(x, i);
                    if (ch is Border) return (Border)ch;
                    q.Enqueue(ch);
                }
            }
            return null;
        }
    }
}
