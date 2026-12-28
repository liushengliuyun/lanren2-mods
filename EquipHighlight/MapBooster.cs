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
    internal static class MapBooster
    {
        private sealed class MapInfo
        {
            public WeakReference panel;
            public Delegate tickHandler;
            public FieldInfo groundField;
            public object timerObj;
            public bool timerIsDispatcher;
            public Delegate clockHandler;
            public object clockOwner;
            public FieldInfo clockEventField;
        }

        private static readonly List<MapInfo> _maps = new List<MapInfo>();
        private static DispatcherTimer _driver;
        private static int _mult;
        private static MethodInfo _roundMethod;
        private static FieldInfo _roundTimerField;
        private static Action _savedClock;
        private static TextBlock _speedStatus;
        private static TextBlock _batchStatus;
        private static readonly List<WeakReference> _batchStatuses
            = new List<WeakReference>();

        private static void SetAllStatuses(string text)
        {
            for (int i = _batchStatuses.Count - 1; i >= 0; i--)
            {
                var tb = _batchStatuses[i].Target as TextBlock;
                if (tb == null) { _batchStatuses.RemoveAt(i); continue; }
                tb.Text = text;
            }
        }
        private static readonly List<KeyValuePair<Button, int>> _speedBtns
            = new List<KeyValuePair<Button, int>>();
        private static readonly List<List<Spec>> _groups
            = new List<List<Spec>>();
        private static bool _captured;

        internal sealed class Spec
        {
            public GUID id;
            public GUID prefix;
        }
        private static readonly List<WeakReference> _bars = new List<WeakReference>();

        internal static void OnMap(object map)
        {
            for (int i = _maps.Count - 1; i >= 0; i--)
            {
                if (_maps[i].panel.Target == map) return;
                if (!_maps[i].panel.IsAlive) _maps.RemoveAt(i);
            }
            var mi = new MapInfo();
            mi.panel = new WeakReference(map);
            _maps.Add(mi);
            Log.Write("map hooked: " + map.GetType().Name);
            _rosterValid = false;
            _roster = null;
            _rosterDrops.Clear();
            MapBatcher.InvalidateDungeonCaches();
            try { InjectBar(map, mi); } catch (Exception ex) { Log.Write("mapbar fail: " + ex.Message); }
            EnsureDriver();
        }

        internal static void HideLogs()
        {
            SetLogs(false);
        }

        internal static void ShowLogs()
        {
            SetLogs(true);
        }

        private static void SetLogs(bool show)
        {
            foreach (var mi in _maps)
            {
                var map = mi.panel.Target;
                if (map == null) continue;
                try
                {
                    var f = map.GetType().GetField("logPanel",
                        BindingFlags.NonPublic | BindingFlags.Instance);
                    var v = f != null ? f.GetValue(map) : null;
                    if (v is FrameworkElement fe)
                        fe.Visibility = show ? Visibility.Visible
                            : Visibility.Collapsed;
                }
                catch { }
            }
        }

        internal static BattleGroundPanel GetAnyGround()
        {
            foreach (var mi in _maps)
            {
                var map = mi.panel.Target;
                if (map == null) continue;
                var g = GetGround(map, mi);
                if (g != null) return g;
            }
            return null;
        }

        internal static BattleGroundPanel GetGroundFor(object map)
        {
            foreach (var mi in _maps)
            {
                if (mi.panel.Target != map) continue;
                return GetGround(map, mi);
            }
            return null;
        }

        internal static void SetStatus(string text)
        {
            SetAllStatuses(text);
        }

        internal static string GetGateStateName(object map)
        {
            try
            {
                foreach (var f in map.GetType().GetFields(
                    BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (f.FieldType.Name != "GateState") continue;
                    var v = f.GetValue(map);
                    return v != null ? v.ToString() : "";
                }
            }
            catch { }
            return null;
        }

        internal static int GetMonsterGroupCount(object map)
        {
            try
            {
                foreach (var f in map.GetType().GetFields(
                    BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (!f.FieldType.IsGenericType) continue;
                    if (f.FieldType.GetGenericTypeDefinition() != typeof(List<>))
                        continue;
                    var el = f.FieldType.GetGenericArguments()[0];
                    if (el.GetProperty("EmenyTeam") == null
                        && el.GetField("EmenyTeam") == null) continue;
                    var seq = f.GetValue(map) as System.Collections.IEnumerable;
                    if (seq == null) continue;
                    int n = 0;
                    foreach (var it in seq) n++;
                    return n;
                }
            }
            catch { }
            return -1;
        }

        internal static void PumpGateHandler(object map, int n)
        {
            Delegate d = null;
            foreach (var mi in _maps)
            {
                if (mi.panel.Target != map) continue;
                if (mi.tickHandler == null) ExtractHandler(map, mi);
                d = mi.tickHandler;
                break;
            }
            if (d == null) return;
            for (int k = 0; k < n; k++)
                d.DynamicInvoke(map, EventArgs.Empty);
        }

        internal static bool GetPassPanelVisible(object map)
        {
            try
            {
                var f = map.GetType().GetField("passSettlePanel",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                var fe = f != null ? f.GetValue(map) as FrameworkElement : null;
                return fe != null && fe.Visibility == Visibility.Visible;
            }
            catch { return false; }
        }

        internal static List<GameActionConfigBase> GetPassActions(object map)
        {
            try
            {
                foreach (var pr in map.GetType().GetProperties(
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance))
                {
                    if (pr.GetIndexParameters().Length > 0) continue;
                    object pv = null;
                    try { pv = pr.GetValue(map); } catch { continue; }
                    if (pv == null || pv is string) continue;
                    object sdP = null;
                    try
                    {
                        var pSd2 = pv.GetType().GetProperty("SrcData");
                        sdP = pSd2 != null ? pSd2.GetValue(pv) : null;
                    }
                    catch { }
                    if (sdP == null) continue;
                    object paP = null;
                    try
                    {
                        var pPa2 = sdP.GetType().GetProperty("PassActions");
                        paP = pPa2 != null ? pPa2.GetValue(sdP) : null;
                    }
                    catch { }
                    Log.Write("pass scanP: " + pr.Name
                        + " src=" + sdP.GetType().Name
                        + " pa=" + (paP != null
                            ? ((System.Collections.ICollection)paP).Count.ToString()
                            : "null"));
                    var paP2 = paP as List<GameActionConfigBase>;
                    if (paP2 != null && paP2.Count > 0) return paP2;
                }
                foreach (var f in map.GetType().GetFields(
                    BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    object v = null;
                    try { v = f.GetValue(map); } catch { continue; }
                    if (v == null || v is string) continue;
                    object sd = null;
                    try
                    {
                        var pSd = v.GetType().GetProperty("SrcData");
                        sd = pSd != null ? pSd.GetValue(v) : null;
                        if (sd == null)
                        {
                            var fSd = v.GetType().GetField("SrcData",
                                BindingFlags.Public | BindingFlags.NonPublic
                                | BindingFlags.Instance);
                            sd = fSd != null ? fSd.GetValue(v) : null;
                        }
                    }
                    catch { continue; }
                    if (sd == null) continue;
                    object paObj = null;
                    try
                    {
                        var pPa = sd.GetType().GetProperty("PassActions");
                        paObj = pPa != null ? pPa.GetValue(sd) : null;
                        if (paObj == null)
                        {
                            var fPa = sd.GetType().GetField("PassActions",
                                BindingFlags.Public | BindingFlags.NonPublic
                                | BindingFlags.Instance);
                            paObj = fPa != null ? fPa.GetValue(sd) : null;
                        }
                    }
                    catch { continue; }
                    Log.Write("pass scan: holder=" + v.GetType().Name
                        + " src=" + sd.GetType().Name
                        + " pa=" + (paObj != null
                            ? ((System.Collections.ICollection)paObj).Count.ToString()
                            : "null"));
                    var pa = paObj as List<GameActionConfigBase>;
                    if (pa != null && pa.Count > 0) return pa;
                }
            }
            catch { }
            return null;
        }

        internal static object GetSrcDataDeep(object map)
        {
            var holder = GetTypedField(map, "MapFuncSaveDataGate");
            return holder != null ? GetSrcData(holder) : null;
        }

        internal static object GetTypedField(object map, string typeName)
        {
            foreach (var f in map.GetType().GetFields(
                BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (f.FieldType.Name == typeName)
                    return f.GetValue(map);
            }
            return null;
        }

        internal static object GetSrcData(object obj)
        {
            try
            {
                var p = obj.GetType().GetProperty("SrcData");
                if (p != null) return p.GetValue(obj);
                var f = obj.GetType().GetField("SrcData",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null) return f.GetValue(obj);
            }
            catch { }
            return null;
        }

        internal static object GetMemberValue(object obj, string name)
        {
            try
            {
                var pr = obj.GetType().GetProperty(name);
                if (pr != null) return pr.GetValue(obj);
                var f = obj.GetType().GetField(name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null) return f.GetValue(obj);
            }
            catch { }
            return null;
        }

        internal static void DumpObject(string tag, object o, int depth)
        {
            try
            {
                if (o == null) { Log.Write(tag + " = null"); return; }
                foreach (var pr in o.GetType().GetProperties(
                    BindingFlags.Public | BindingFlags.Instance))
                {
                    if (pr.GetIndexParameters().Length > 0) continue;
                    object v = null;
                    try { v = pr.GetValue(o); } catch { continue; }
                    if (v == null)
                    {
                        Log.Write(tag + "." + pr.Name + " = null");
                        continue;
                    }
                    if (v is string || v is ValueType || v is Guid)
                        Log.Write(tag + "." + pr.Name + " = " + v);
                    else if (v is System.Collections.ICollection col)
                    {
                        Log.Write(tag + "." + pr.Name + " ["
                            + col.Count + "]");
                        if (depth > 0)
                        {
                            int i = 0;
                            foreach (var item in col)
                            {
                                if (i >= 3) break;
                                DumpObject(tag + "." + pr.Name + "[" + i + "]",
                                    item, depth - 1);
                                i++;
                            }
                        }
                    }
                    else if (depth > 0)
                        DumpObject(tag + "." + pr.Name, v, depth - 1);
                }
            }
            catch (Exception ex) { Log.Write("dump fail: " + ex.Message); }
        }

        internal static void DumpTriggersFor(object map)
        {
            try
            {
                var gs = GetTypedField(map, "MapFuncSaveDataGate");
                var sd = gs != null ? GetSrcData(gs) : null;
                var pTr = sd != null ? sd.GetType().GetProperty("Triggers") : null;
                var trigs = pTr != null
                    ? pTr.GetValue(sd) as System.Collections.IEnumerable : null;
                if (trigs == null) { Log.Write("triggers: none"); return; }
                foreach (var tr in trigs)
                {
                    var pType = tr.GetType().GetProperty("TriggerType");
                    Log.Write("trigger: " + (pType != null
                        ? pType.GetValue(tr) + "" : "?"));
                    var pGa = tr.GetType().GetProperty("GameActions");
                    var gas = pGa != null
                        ? pGa.GetValue(tr) as System.Collections.IEnumerable : null;
                    if (gas == null) continue;
                    foreach (var ga in gas)
                    {
                        var t = ga.GetType();
                        var pR = t.GetProperty("RefID");
                        var pN = t.GetProperty("Num");
                        Log.Write("  action: " + t.Name
                            + " ref=" + (pR != null ? pR.GetValue(ga) + "" : "-")
                            + " num=" + (pN != null ? pN.GetValue(ga) + "" : "-"));
                    }
                }
            }
            catch (Exception ex) { Log.Write("trig dump fail: " + ex.Message); }
        }

        internal static void DumpDungeonConfig(object map)
        {
            try
            {
                var src = GetSrcData(GetTypedField(map, "MapFuncSaveDataGate"));
                if (src != null) DumpObject("gateCfg", src, 1);
                int total = GroupCount();
                for (int gi = 0; gi < total && gi < 8; gi++)
                {
                    var team = BuildGroup(gi);
                    if (team == null) continue;
                    var ids = "";
                    foreach (var u in team)
                    {
                        var m = u.RelateObj as Monster;
                        if (m == null) continue;
                        ids += m.TableID + " ";
                        try
                        {
                            if (DataMgr.SP.MonsterDataDict.TryGetValue(
                                m.TableID, out var md))
                                DumpObject("mon" + gi, md, 0);
                        }
                        catch { }
                    }
                    Log.Write("team" + gi + ": " + ids);
                    var tdi = GetTeamDropInfos(gi);
                    if (tdi != null) DumpObject("team" + gi + ".drops", tdi, 0);
                    else Log.Write("team" + gi + ".drops = null");
                }
            }
            catch (Exception ex) { Log.Write("dumpcfg fail: " + ex.Message); }
        }

        internal static void FireKillBossTrigger(object map)
        {
            try
            {
                foreach (var m in map.GetType().GetMethods(
                    BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    var ps = m.GetParameters();
                    if (ps.Length != 2
                        || ps[0].ParameterType.Name != "GameTriggerEnum")
                        continue;
                    var val = Enum.Parse(ps[0].ParameterType, "Map_KillBoss");
                    m.Invoke(map, new[] { val, null });
                    return;
                }
            }
            catch (Exception ex) { Log.Write("trigger fail: " + ex.Message); }
        }

        internal static object GetGateStats(object map)
        {
            try
            {
                foreach (var f in map.GetType().GetFields(
                    BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    var v = null as object;
                    try { v = f.GetValue(map); } catch { continue; }
                    if (v == null || v is string) continue;
                    var hasExp = v.GetType().GetField("exp",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) != null
                        || v.GetType().GetProperty("exp",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) != null;
                    var hasWin = v.GetType().GetField("winCount",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) != null
                        || v.GetType().GetProperty("winCount",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) != null;
                    if (hasExp && hasWin) return v;
                }
            }
            catch { }
            return null;
        }

        internal static void AddGateStats(object map, int wins, double exp)
        {
            try
            {
                var st = GetGateStats(map);
                if (st != null)
                {
                    AddNum(st, "exp", exp);
                    AddNum(st, "winCount", wins);
                    AddNum(st, "battleCount", wins);
                }
            }
            catch { }
            // 游戏只在自家战斗结束路径重绘统计标签；批量期间定时器被暂停，
            // 这里手动重绘，否则面板计数不刷新。
            RefreshCountLabel(map);
        }

        private static void RefreshCountLabel(object map)
        {
            try
            {
                if (map == null) return;
                var st = GetGateStats(map);
                if (st == null) return;
                foreach (var f in map.GetType().GetFields(
                    System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance))
                {
                    if (f.FieldType != typeof(System.Windows.Controls.TextBlock)) continue;
                    if (f.Name != "countLabel") continue;
                    var tb = f.GetValue(map) as System.Windows.Controls.TextBlock;
                    if (tb == null) continue;
                    tb.Text = st.ToString();
                    return;
                }
            }
            catch { }
        }

        private static void AddNum(object obj, string name, double amount)
        {
            var p = obj.GetType().GetProperty(name,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p != null && p.CanWrite)
            {
                var cur = Convert.ToDouble(p.GetValue(obj),
                    System.Globalization.CultureInfo.InvariantCulture);
                p.SetValue(obj, cur + amount);
                return;
            }
            var f = obj.GetType().GetField(name,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null)
            {
                var cur = Convert.ToDouble(f.GetValue(obj),
                    System.Globalization.CultureInfo.InvariantCulture);
                f.SetValue(obj, cur + amount);
            }
        }

        internal static void PauseGrind()
        {
            foreach (var mi in _maps)
            {
                var map0 = mi.panel.Target;
                if (map0 == null) continue;
                if (mi.timerObj == null)
                {
                    ExtractHandler(map0, mi);
                    if (mi.timerObj == null) continue;
                }
                var t = mi.timerObj;
                if (t == null) continue;
                try
                {
                    if (t is DispatcherTimer dt) dt.Stop();
                    else if (t is System.Timers.Timer st) st.Stop();
                }
                catch { }
                var map1 = mi.panel.Target;
                var g1 = map1 != null ? GetGround(map1, mi) : null;
                if (g1 != null && g1.BattleState == BattleStateEnum.InBattle)
                    StopRoundTimer(g1);
            }
            try
            {
                if (_savedClock == null)
                {
                    _savedClock = GameController.SP.OnEventGameClock;
                    GameController.SP.OnEventGameClock = null;
                    Log.Write("clock frozen");
                }
            }
            catch (Exception ex) { Log.Write("clock freeze fail: " + ex.Message); }
        }

        internal static void ResumeGrind()
        {
            foreach (var mi in _maps)
            {
                var t = mi.timerObj;
                if (t == null) continue;
                try
                {
                    if (t is DispatcherTimer dt) dt.Start();
                    else if (t is System.Timers.Timer st) st.Start();
                }
                catch { }
                var map2 = mi.panel.Target;
                var g2 = map2 != null ? GetGround(map2, mi) : null;
                if (g2 != null && g2.BattleState == BattleStateEnum.InBattle)
                    StartRoundTimer(g2);
            }
            try
            {
                if (_savedClock != null)
                {
                    GameController.SP.OnEventGameClock = _savedClock;
                    _savedClock = null;
                    Log.Write("clock restored");
                }
            }
            catch { }
        }

        private static void StartRoundTimer(BattleGroundPanel g)
        {
            try
            {
                if (_roundTimerField == null)
                {
                    foreach (var f in typeof(BattleGroundPanel).GetFields(
                        BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (f.FieldType == typeof(System.Timers.Timer))
                        { _roundTimerField = f; break; }
                    }
                }
                var t = _roundTimerField.GetValue(g) as System.Timers.Timer;
                if (t != null) t.Start();
            }
            catch { }
        }

        private static void LogRosterDone()
        {
            Log.Write("roster done: roster=" + _roster.Count
                + " groups=" + _groups.Count);
        }

        private static List<List<BattleUnit>> _roster;
        internal static readonly List<object> _rosterDrops = new List<object>();

        internal static int GroupCount()
        {
            BuildRoster();
            int n = _roster != null ? _roster.Count : 0;
            return n > 0 ? n : _groups.Count;
        }

        internal static object GetTeamDropInfos(int idx)
        {
            BuildRoster();
            if (_rosterDrops != null && _rosterDrops.Count > idx)
                return _rosterDrops[idx];
            return null;
        }

        internal static BattleUnit[] BuildGroup(int idx)
        {
            BuildRoster();
            if (_roster != null && _roster.Count > 0)
                return _roster[idx % _roster.Count].ToArray();
            if (_groups.Count == 0) return null;
            var sps = _groups[idx % _groups.Count];
            var list = new List<BattleUnit>();
            foreach (var sp in sps)
            {
                var m = Monster.CreateMonster(sp.id, sp.prefix);
                if (m != null) list.Add(m.GetBattleUnit());
            }
            return list.Count > 0 ? list.ToArray() : null;
        }

        private static bool AddTeamById(GUID id, HashSet<string> seenIds)
        {
            var list = new List<BattleUnit>();
            if (DataMgr.SP.MonsterDataDict.TryGetValue(id, out _))
            {
                var m = Monster.CreateMonsterAndPrefix(id);
                if (m != null) list.Add(m.GetBattleUnit());
            }
            else if (DataMgr.SP.MonsterTeamDataDict.TryGetValue(id, out _))
            {
                var arr = Monster.CreateMonsters(id, null);
                if (arr != null)
                    foreach (var m in arr)
                        if (m != null) list.Add(m.GetBattleUnit());
            }
            if (list.Count > 0)
            {
                _roster.Add(list);
                _rosterDrops.Add(null);
                return true;
            }
            return false;
        }

        internal static int ExtractTeamsFromEvents(object data,
            HashSet<string> seenIds)
        {
            int added = 0;
            if (data == null) return 0;
            var pEv = data.GetType().GetProperty("Events");
            var evs = pEv != null
                ? pEv.GetValue(data) as System.Collections.IEnumerable : null;
            if (evs == null) return 0;
            foreach (var ev in evs)
            {
                if (ev == null) continue;
                var pMid = ev.GetType().GetProperty("MonsterID");
                if (pMid == null) continue;
                var id = (GUID)pMid.GetValue(ev);
                if (id == GUID.Empty) continue;
                if (!seenIds.Add(id.ToString())) continue;
                if (AddTeamById(id, seenIds)) added++;
            }
            return added;
        }

        internal static int WalkSrcDataEvents(object map,
            HashSet<string> seenIds)
        {
            int added = 0;
            foreach (var f in map.GetType().GetFields(
                BindingFlags.NonPublic | BindingFlags.Instance))
            {
                object v = null;
                try { v = f.GetValue(map); } catch { continue; }
                if (v == null || v is string) continue;
                System.Collections.IEnumerable evs = null;
                try
                {
                    var pSd = v.GetType().GetProperty("SrcData");
                    var sd = pSd != null ? pSd.GetValue(v) : null;
                    if (sd != null)
                    {
                        var pEv = sd.GetType().GetProperty("Events");
                        evs = pEv != null
                            ? pEv.GetValue(sd) as System.Collections.IEnumerable
                            : null;
                    }
                    if (evs == null)
                    {
                        var pEv2 = v.GetType().GetProperty("Events");
                        evs = pEv2 != null
                            ? pEv2.GetValue(v) as System.Collections.IEnumerable
                            : null;
                    }
                }
                catch { continue; }
                if (evs == null) continue;
                foreach (var ev in evs)
                {
                    if (ev == null) continue;
                    var pMid = ev.GetType().GetProperty("MonsterID");
                    if (pMid == null) continue;
                    var id = (GUID)pMid.GetValue(ev);
                    if (id == GUID.Empty) continue;
                    if (!seenIds.Add(id.ToString())) continue;
                    if (AddTeamById(id, seenIds)) added++;
                }
            }
            return added;
        }

        private static bool _rosterValid;

        private static void BuildRoster()
        {
            if (_rosterValid && _roster != null) return;
            _roster = new List<List<BattleUnit>>();
            _rosterDrops.Clear();
            var seenIds = new HashSet<string>();
            Log.Write("buildRoster maps=" + _maps.Count);
            foreach (var mi in _maps)
            {
                var map = mi.panel.Target;
                if (map == null) continue;
                try
                {
                    var pPd = map.GetType().GetProperty("CurrentPatrolData");
                    var pd = pPd != null ? pPd.GetValue(map) : null;
                    Log.Write("patrol: prop=" + (pPd != null)
                        + " data=" + (pd != null)
                        + " type=" + (pd != null ? pd.GetType().Name : "null"));
                    if (pd != null)
                    {
                        var pEv = pd.GetType().GetProperty("Events");
                        object evVal = pEv != null ? pEv.GetValue(pd) : null;
                        var evList = evVal as System.Collections.IEnumerable;
                        int evCount = 0;
                        var typeSample = "";
                        if (evList != null)
                        {
                            foreach (var ev in evList)
                            {
                                evCount++;
                                if (typeSample.Length < 40 && ev != null)
                                    typeSample += " " + ev.GetType().Name;
                            }
                        }
                        Log.Write("patrol events: hasProp=" + (pEv != null)
                            + " count=" + evCount
                            + " types:" + (typeSample.Length == 0
                                ? " (empty)" : typeSample));
                    }
                    var teams = ExtractTeamsFromEvents(pd, seenIds);
                    if (teams > 0)
                        Log.Write("patrol teams=" + teams);
                }
                catch (Exception exC)
                {
                    Log.Write("patrol fail: " + exC.Message);
                }
                try
                {
                    var viaSrc = WalkSrcDataEvents(map, seenIds);
                    if (viaSrc > 0)
                        Log.Write("srcdata teams=" + viaSrc);
                }
                catch (Exception exD)
                {
                    Log.Write("srcdata fail: " + exD.Message);
                }
                foreach (var f in map.GetType().GetFields(
                    BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (!f.FieldType.IsGenericType) continue;
                    if (f.FieldType.GetGenericTypeDefinition() != typeof(List<>))
                        continue;
                    var seq = f.GetValue(map) as System.Collections.IEnumerable;
                    if (seq == null) continue;
                    foreach (var item in seq)
                    {
                        if (item == null) continue;
                        try
                        {
                            var pt = item.GetType().GetProperty("EmenyTeam");
                            var team = pt != null
                                ? pt.GetValue(item) as List<BattleUnit> : null;
                            if (team != null && team.Count > 0)
                            {
                                var k1 = string.Join("|", team.ConvertAll(
                                    x =>
                                    {
                                        var mm = x.RelateObj as Monster;
                                        return mm != null
                                            ? mm.TableID.ToString() : "?";
                                    }).ToArray());
                                if (seenIds.Add("T" + k1))
                                {
                                    object drops = null;
                                    try
                                    {
                                        var pNd = item.GetType().GetProperty("Node");
                                        var node = pNd != null
                                            ? pNd.GetValue(item) : null;
                                        var pEv = node != null
                                            ? node.GetType().GetProperty("EventID")
                                            : null;
                                        var evId = pEv != null
                                            ? pEv.GetValue(node) : null;
                                        if (evId is GUID gid
                                            && DataMgr.SP.MonsterTeamDataDict
                                                .TryGetValue(gid, out var td))
                                            drops = GetMemberValue(td, "DropInfos");
                                    }
                                    catch { }
                                    _roster.Add(new List<BattleUnit>(team));
                                    _rosterDrops.Add(drops);
                                }
                                continue;
                            }
                        }
                        catch { }
                        try
                        {
                            var pMid = item.GetType().GetProperty("MonsterID");
                            if (pMid == null) continue;
                            var id = (GUID)pMid.GetValue(item);
                            if (id == GUID.Empty) continue;
                            if (!seenIds.Add(id.ToString())) continue;
                            AddTeamById(id, seenIds);
                        }
                        catch { }
                    }
                }
            }
            LogRosterDone();
            Log.Write("roster cached until map change");
            _rosterValid = true;
        }

        internal static void ReportProgress(int done, int target)
        {
            SetAllStatuses(string.Format(
                "\u5df2\u6253 {0}/{1}", done, target));
        }

        private static void CaptureGroup(BattleGroundPanel g)
        {
            try
            {
                var specs = new List<Spec>();
                foreach (var u in g.EnemyTeam)
                {
                    var m = u.RelateObj as Monster;
                    if (m == null) continue;
                    var sp = new Spec();
                    sp.id = m.TableID;
                    try
                    {
                        if (m.PrefixTableData != null)
                            sp.prefix = m.PrefixTableData.TableID;
                    }
                    catch { }
                    specs.Add(sp);
                }
                if (specs.Count == 0) return;
                var key = string.Join("|", specs.ConvertAll(
                    x => x.id + "," + x.prefix).ToArray());
                foreach (var grp in _groups)
                {
                    var k2 = string.Join("|", grp.ConvertAll(
                        x => x.id + "," + x.prefix).ToArray());
                    if (k2 == key) return;
                }
                _groups.Add(specs);
                Log.Write("group captured n=" + specs.Count
                    + " total=" + _groups.Count);
            }
            catch (Exception ex) { Log.Write("cap fail: " + ex.Message); }
        }

        private static void EnsureDriver()
        {
            if (_driver != null) return;
            _driver = new DispatcherTimer(DispatcherPriority.Input);
            _driver.Interval = TimeSpan.FromMilliseconds(20);
            _driver.Tick += DriverTick;
            _driver.Start();
        }

        private static void DriverTick(object s, EventArgs e)
        {
            for (int i = _maps.Count - 1; i >= 0; i--)
            {
                var map = _maps[i].panel.Target;
                if (map == null) { _maps.RemoveAt(i); continue; }
                var mi = _maps[i];
                try
                {
                    var initialGround = GetGround(map, mi);
                    if (initialGround != null)
                    {
                        if (initialGround.BattleState == BattleStateEnum.InBattle)
                        {
                            if (!_captured)
                            {
                                CaptureGroup(initialGround);
                                _captured = true;
                            }
                        }
                        else
                        {
                            _captured = false;
                        }
                    }
                }
                catch { }
                if (_mult <= 0) continue;
                try { PumpMap(map, mi); }
                catch (Exception ex) { Log.Write("pump fail: " + ex.Message); }
            }
        }

        private static void PumpMap(object map, MapInfo mi)
        {
            if (GameController.CurrentRole == null) return;
            var ground = GetGround(map, mi);
            if (ground != null && ground.BattleState == BattleStateEnum.InBattle)
            {
                PumpBattle(ground);
                ClearFx(ground);
                return;
            }
            if (map is ExploreModeMap)
            {
                var clk = GameController.SP.OnEventGameClock;
                if (clk == null) return;
                for (int k = 0; k < _mult; k++)
                    clk.DynamicInvoke(Array.Empty<object>());
                return;
            }
            if (mi.tickHandler == null)
            {
                ExtractHandler(map, mi);
                if (mi.tickHandler == null) return;
            }
            for (int k = 0; k < _mult; k++)
                mi.tickHandler.DynamicInvoke(map, EventArgs.Empty);
        }

        private static void ExtractClock(object map, MapInfo mi)
        {
            foreach (var f in map.GetType().GetFields(
                BindingFlags.NonPublic | BindingFlags.Instance))
            {
                object v = null;
                try { v = f.GetValue(map); } catch { continue; }
                if (v == null) continue;
                var tf = v.GetType().GetField("OnEventGameClock",
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance);
                var tp = v.GetType().GetProperty("OnEventGameClock",
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance);
                Delegate del = null;
                try
                {
                    if (tf != null) del = tf.GetValue(v) as Delegate;
                    else if (tp != null) del = tp.GetValue(v) as Delegate;
                }
                catch { }
                if (del != null && del.GetInvocationList().Length > 0)
                {
                    mi.clockHandler = del.GetInvocationList()[0];
                    mi.clockOwner = v;
                    mi.clockEventField = tf;
                    return;
                }
            }
        }

        internal static void ClearFx(BattleGroundPanel g)
        {
            try
            {
                var f = typeof(BattleGroundPanel).GetField("popupLayer",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                var c = f != null ? f.GetValue(g) as Canvas : null;
                if (c != null && c.Children.Count > 0)
                    c.Children.Clear();
            }
            catch { }
        }

        private static void ExtractHandler(object map, MapInfo mi)
        {
            var t = map.GetType();
            foreach (var f in t.GetFields(BindingFlags.NonPublic | BindingFlags.Instance))
            {
                object timer = null;
                if (f.FieldType == typeof(System.Timers.Timer)
                    || f.FieldType == typeof(DispatcherTimer))
                {
                    try { timer = f.GetValue(map); } catch { continue; }
                    if (timer == null) continue;
                    var del = FindHandlerDelegate(timer, map);
                    if (del == null) continue;
                    mi.tickHandler = del;
                    mi.timerObj = timer;
                    mi.timerIsDispatcher = f.FieldType == typeof(DispatcherTimer);
                    return;
                }
            }
        }

        private static Delegate FindHandlerDelegate(object timerObj, object map)
        {
            foreach (var tf in timerObj.GetType().GetFields(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (!typeof(Delegate).IsAssignableFrom(tf.FieldType)) continue;
                Delegate d = null;
                try { d = tf.GetValue(timerObj) as Delegate; } catch { continue; }
                if (d == null) continue;
                foreach (var part in d.GetInvocationList())
                {
                    if (part.Target == map) return part;
                }
            }
            return null;
        }

        private static BattleGroundPanel GetGround(object map, MapInfo mi)
        {
            if (mi.groundField == null)
            {
                foreach (var f in map.GetType().GetFields(
                    BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (f.FieldType == typeof(BattleGroundPanel))
                    { mi.groundField = f; break; }
                }
            }
            if (mi.groundField == null) return null;
            return mi.groundField.GetValue(map) as BattleGroundPanel;
        }

        internal static void PumpBattle(BattleGroundPanel g)
        {
            try
            {
                if (_roundMethod == null)
                {
                    foreach (var m in typeof(BattleGroundPanel).GetMethods(
                        BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        var ps = m.GetParameters();
                        if (ps.Length == 2 && ps[0].ParameterType == typeof(object)
                            && ps[1].ParameterType.Name == "ElapsedEventArgs")
                        { _roundMethod = m; break; }
                    }
                }
                if (_roundMethod == null) return;
                StopRoundTimer(g);
                int guard = 0;
                while (g.BattleState == BattleStateEnum.InBattle && guard < 2000)
                {
                    _roundMethod.Invoke(g, new object[] { null, null });
                    guard++;
                }
            }
            catch (Exception ex) { Log.Write("rounds fail: " + ex.Message); }
        }

        private static void StopRoundTimer(BattleGroundPanel g)
        {
            try
            {
                if (_roundTimerField == null)
                {
                    foreach (var f in typeof(BattleGroundPanel).GetFields(
                        BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (f.FieldType == typeof(System.Timers.Timer))
                        { _roundTimerField = f; break; }
                    }
                }
                var t = _roundTimerField.GetValue(g) as System.Timers.Timer;
                if (t != null) t.Stop();
            }
            catch { }
        }

        private static void InjectBar(object map, MapInfo mi)
        {
            var dep = map as DependencyObject;
            if (dep == null) return;
            Grid host = FindGrid(dep);
            if (host == null) return;
            var speedBar = NewBar();
            speedBar.Children.Add(Label("\u52a0\u901f:"));
            AddSpeedBtn(speedBar, "\u00d710", 10);
            AddSpeedBtn(speedBar, "\u00d750", 50);
            AddSpeedBtn(speedBar, "\u00d7100", 100);
            var off = new Button
            {
                IsHitTestVisible = true,
                Content = "\u5173",
                MinWidth = 36,
                Height = 22,
                Margin = new Thickness(3)
            };
            off.Click += (s, e) => { _mult = 0; UpdateSpeedStyle(); };
            speedBar.Children.Add(off);
            _speedBtns.Add(new KeyValuePair<Button, int>(off, 0));
            _speedStatus = Label("");
            speedBar.Children.Add(_speedStatus);
            var speedBorder = Wrap(speedBar);
            speedBorder.Margin = new Thickness(470, 4, 8, 146);
            host.Children.Add(speedBorder);
            Grid.SetZIndex(speedBorder, 999);

            var batchBar = NewBar();
            batchBar.Children.Add(Label("\u6279\u91cf\u5237\u602a:"));
            AddBatchBtn(batchBar, "\u00d71\u4e07", 10000, map, mi);
            AddBatchBtn(batchBar, "\u00d710\u4e07", 100000, map, mi);
            LoadCfg();
            var tb = new TextBox
            {
                IsHitTestVisible = true,
                Text = _lastBatch,
                Width = 64,
                Height = 22,
                Margin = new Thickness(3, 2, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(
                    Color.FromArgb(255, 60, 60, 60)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(
                    Color.FromArgb(255, 120, 120, 120))
            };
            batchBar.Children.Add(tb);
            var go = new Button
            {
                IsHitTestVisible = true,
                Content = "\u5f00\u59cb",
                MinWidth = 40,
                Height = 22,
                Margin = new Thickness(3)
            };
            go.Click += (s2, e2) =>
            {
                int n2;
                if (!int.TryParse(tb.Text.Trim(), out n2) || n2 < 1)
                {
                    MessageBox.Show("\u8bf7\u8f93\u5165\u6b63\u6574\u6570");
                    return;
                }
                if (n2 > 100000000) n2 = 100000000;
                SaveCfg(n2);
                StartBatch(n2, map, mi);
            };
            batchBar.Children.Add(go);
            var stop = new Button
            {
                IsHitTestVisible = true,
                Content = "\u505c",
                MinWidth = 36,
                Height = 22,
                Margin = new Thickness(3)
            };
            stop.Click += (s, e) => MapBatcher.Stop();
            batchBar.Children.Add(stop);
            var fj = new Button
            {
                IsHitTestVisible = true,
                Content = "\u5206\u89e3",
                MinWidth = 44,
                Height = 22,
                Margin = new Thickness(3)
            };
            fj.Click += (s, e) =>
            {
                if (MapBatcher.Running) return;
                string pre = MapBatcher.DismantlePreview();
                if (pre == null) return;
                if (MessageBox.Show(pre + "\r\n\r\n确认分解？",
                    "EquipHighlight", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                    return;
                var r = MapBatcher.DismantleKeepFive();
                if (r != null) MessageBox.Show(r, "EquipHighlight");
            };
            batchBar.Children.Add(fj);
            _batchStatus = Label("");
            batchBar.Children.Add(_batchStatus);
            _batchStatuses.Add(new WeakReference(_batchStatus));
            var batchBorder = Wrap(batchBar);
            batchBorder.Margin = new Thickness(470, 4, 8, 110);
            host.Children.Add(batchBorder);
            Grid.SetZIndex(batchBorder, 999);
            _bars.Add(new WeakReference(speedBorder));
            _bars.Add(new WeakReference(batchBorder));
            UpdateSpeedStyle();
        }

        private static StackPanel NewBar()
        {
            return new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
        }

        private static Border Wrap(StackPanel bar)
        {
            var back = new SolidColorBrush(Color.FromArgb(170, 25, 25, 25));
            back.Freeze();
            // 双层结构：底层只画背景（点击穿透），上层放按钮（保持默认可点击）。
            // 不在按钮的祖先上设 IsHitTestVisible=false，避免命中测试连带失效。
            var grid = new Grid();
            var backdrop = new Border
            {
                Background = back,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 3, 6, 3),
                IsHitTestVisible = false
            };
            grid.Children.Add(backdrop);
            grid.Children.Add(bar);
            bar.Margin = new Thickness(6, 3, 6, 3);
            return new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Tag = "EQBAR",
                Child = grid
            };
        }

        private static TextBlock Label(string text)
        {
            return new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brushes.White,
                Margin = new Thickness(0, 0, 6, 0)
            };
        }

        private static void AddSpeedBtn(StackPanel bar, string label, int n)
        {
            var b = new Button
            {
                IsHitTestVisible = true,
                Content = label,
                MinWidth = 44,
                Height = 22,
                Margin = new Thickness(3)
            };
            int captured = n;
            b.Click += (s, e) => { _mult = captured; UpdateSpeedStyle(); };
            bar.Children.Add(b);
            _speedBtns.Add(new KeyValuePair<Button, int>(b, captured));
        }

        internal static string _lastBatch = "100000000";
        internal static int BagCapacity = 9999;
        internal static ulong BossCD = 1;
        internal static double DropRate = 1.0;
        // 每场战斗主动技能（Used 类）熟练度经验的倍率，cfg: skillExp=
        internal static double SkillExpMult = 10.0;
        internal static int BoostDefault = 10;
        internal static ulong TrainingPower = 999999;

        internal static void LoadBagCfg()
        {
            try
            {
                var p = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "EquipHighlight.cfg");
                if (!System.IO.File.Exists(p)) return;
                foreach (var line in System.IO.File.ReadAllLines(p))
                {
                    var t = line.Trim();
                    if (t.StartsWith("bag="))
                    {
                        int n;
                        if (int.TryParse(t.Substring(4), out n) && n > 0)
                            BagCapacity = n;
                    }
                }
            }
            catch { }
        }

        internal static void ApplyBagCapacity()
        {
            try
            {
                try
                {
                    DataMgr.Config.ChallengeCD = BossCD;
                    DataMgr.Config.TrainingPowerInit = TrainingPower;
                }
                catch { }
                var role = GameController.CurrentRole;
                var bag = role != null ? role.Bag : null;
                if (bag == null) return;
                if (bag.BaseCapacity < BagCapacity)
                {
                    bag.SetCapacity(BagCapacity);
                    Log.Write("bag capacity set " + BagCapacity);
                }
            }
            catch (Exception ex) { Log.Write("bag fail: " + ex.Message); }
        }
        private static bool _cfgLoaded;

        private static void LoadCfg()
        {
            if (_cfgLoaded) return;
            _cfgLoaded = true;
            LoadBagCfg();
            try
            {
                var p = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "EquipHighlight.cfg");
                if (!System.IO.File.Exists(p)) return;
                foreach (var line in System.IO.File.ReadAllLines(p))
                {
                    var t = line.Trim();
                    int n;
                    double d;
                    if (int.TryParse(t, out n) && n > 0)
                        _lastBatch = n.ToString();
                    else if (t.StartsWith("batch="))
                    {
                        if (int.TryParse(t.Substring(6), out n) && n > 0)
                            _lastBatch = n.ToString();
                    }
                    else if (t.StartsWith("bag="))
                    {
                        if (int.TryParse(t.Substring(4), out n) && n > 0)
                            BagCapacity = n;
                    }
                    else if (t.StartsWith("bossCD="))
                    {
                        if (ulong.TryParse(t.Substring(7), out var u))
                            BossCD = u;
                    }
                    else if (t.StartsWith("dropRate="))
                    {
                        var ts = t.Substring(9).Replace(",", ".");
                        if (double.TryParse(ts,
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out d) && d > 0) DropRate = d;
                    }
                                       else if (t.StartsWith("skillExp="))
                    {
                        var ts2 = t.Substring(9).Replace(",", ".");
                        if (double.TryParse(ts2,
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out var d2) && d2 >= 0) SkillExpMult = d2;
                    }
                    else if (t.StartsWith("boost="))
                    {
                        if (int.TryParse(t.Substring(6), out n) && n > 0)
                            BoostDefault = n;
                    }
                    else if (t.StartsWith("power="))
                    {
                        if (ulong.TryParse(t.Substring(6), out var u2))
                            TrainingPower = u2;
                    }
                }
                // boost 默认不自动启用——进图保持原版速度，点按钮才加速
            }
            catch { }
        }

        private static void SaveCfg(int n)
        {
            _lastBatch = n.ToString();
            try
            {
                var p = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "EquipHighlight.cfg");
                System.IO.File.WriteAllText(p,
                    "batch=" + n + "\r\nbag=" + BagCapacity
                    + "\r\nbossCD=" + BossCD
                    + "\r\ndropRate=" + DropRate
                    + "\r\nboost=" + BoostDefault
                    + "\r\npower=" + TrainingPower
                    + "\r\nskillExp=" + SkillExpMult);
            }
            catch { }
        }

        private static void StartBatch(int n, object map, MapInfo mi)
        {
            if (MapBatcher.Running) return;
            var gc = GroupCount();
            Log.Write("batch click: groupCount=" + gc);
            if (gc == 0)
            {
                MessageBox.Show("\u5148\u5728\u5730\u56fe\u6253\u4e00\u573a\u602a");
                return;
            }
            int lvl = 0;
            try
            {
                var g0 = GetGround(map, mi);
                if (g0 != null) lvl = g0.GetBattleLevel();
            }
            catch { }
            Log.Flush();
            MapBatcher.Start(n, lvl, map);
        }

        private static void AddBatchBtn(StackPanel bar, string label,
            int n, object map, MapInfo mi)
        {
            var b = new Button
            {
                IsHitTestVisible = true,
                Content = label,
                MinWidth = 52,
                Height = 22,
                Margin = new Thickness(3)
            };
            int captured = n;
            b.Click += (s, e) => StartBatch(captured, map, mi);
            bar.Children.Add(b);
        }

        private static void UpdateSpeedStyle()
        {
            var active = new SolidColorBrush(Color.FromArgb(255, 34, 139, 34));
            active.Freeze();
            var idle = new SolidColorBrush(Color.FromArgb(255, 70, 70, 70));
            idle.Freeze();
            foreach (var kv in _speedBtns)
            {
                bool on = kv.Value == _mult;
                kv.Key.Background = on ? active : idle;
                kv.Key.Foreground = Brushes.White;
                kv.Key.FontWeight = on ? FontWeights.Bold : FontWeights.Normal;
            }
            if (_speedStatus != null)
                _speedStatus.Text = _mult > 0 ? "\u00d7" + _mult : "";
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
    }
}
