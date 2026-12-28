using System;
using System.Reflection;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BaseDll;
using LanRen2;
using LanRen2.Logic;
using LanRen2.UI;

namespace EquipHighlight
{
    internal static class MapBatcher
    {
        private sealed class Spec
        {
            public GUID id;
            public GUID prefix;
        }

        private static bool _running;
        private static bool _stopReq;
        private static readonly Dictionary<GUID, double> _dict = new Dictionary<GUID, double>();
        private static bool _verbose = true;
        private static int _target;
        private static int _done;
        private static int _lastRebuild;
        private static int _lastSpeedLog;
        private static readonly System.Diagnostics.Stopwatch _sw
            = new System.Diagnostics.Stopwatch();
        private static readonly Dictionary<int, BattleGroundPanel> _tp
            = new Dictionary<int, BattleGroundPanel>();
        private static readonly List<Window> _tw
            = new List<Window>();
        private static int _level;
        private static DispatcherTimer _chunk;
        private static Window _host;
        private static BattleGroundPanel _panel;
        private static readonly Dictionary<string, ulong> _loot
            = new Dictionary<string, ulong>();
        private static readonly Dictionary<string, ulong> _lost
            = new Dictionary<string, ulong>();

        internal static void Start(int target, int level, object map)
        {
            if (_running) return;
            var role = GameController.CurrentRole;
            if (role == null) return;
            try
            {
                if (!_hungerSaved)
                {
                    _savedHunger = role.Hunger.Hunger;
                    _hungerSaved = true;
                }
                role.Hunger.Hunger = 1000000000.0;
            }
            catch (Exception ex) { Log.Write("hunger save fail: " + ex.Message); }
            try
            {
                _bagSnapshot.Clear();
                foreach (var e in role.Bag.EntitySlots.ToList())
                {
                    if (e == null) continue;
                    ulong cur;
                    _bagSnapshot.TryGetValue(e.TableID, out cur);
                    _bagSnapshot[e.TableID] = cur + e.StackNum;
                }
                var sm = role.StoreMaterial;
                if (sm != null && sm.IsEnable)
                {
                    foreach (var er in sm.Items)
                    {
                        if (er == null) continue;
                        ulong cur;
                        _bagSnapshot.TryGetValue(er.TableID, out cur);
                        _bagSnapshot[er.TableID] = cur + er.StackNum;
                    }
                }
            }
            catch (Exception ex) { Log.Write("bag snap fail: " + ex.Message); }
            DetachWait();
            _waiting = !(map is GateModeMap);
            try
            {
                var mapSave = MapBooster.GetTypedField(map, "MapSaveData");
                var task = mapSave != null
                    ? MapBooster.GetMemberValue(mapSave, "HDQoqQxIna") : null;
                if (task == null)
                {
                    foreach (var f in map.GetType().GetFields(
                        BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        var v = f.GetValue(map);
                        if (v != null && v.GetType().GetProperty("ChallengeCount") != null)
                        { task = v; break; }
                    }
                }
                if (task != null)
                {
                    Log.Write("challenge: count="
                        + MapBooster.GetMemberValue(task, "ChallengeCount")
                        + " nextTime="
                        + MapBooster.GetMemberValue(task, "NextChallengeTime"));
                }
            }
            catch (Exception ex) { Log.Write("challenge log fail: " + ex.Message); }
            _patrolDrops = null;
            if (!(map is GateModeMap))
            {
                try
                {
                    var pd0 = MapBooster.GetTypedField(map, "MapFuncSaveDataPatrol");
                    var src0 = pd0 != null ? MapBooster.GetSrcData(pd0) : null;
                    if (src0 != null)
                    {
                        _patrolDrops = MapBooster.GetMemberValue(src0, "Drops");
                        Log.Write("patrol drops: " + (_patrolDrops != null));
                    }
                }
                catch { }
            }
            _passActions = map is GateModeMap
                ? MapBooster.GetPassActions(map) : null;
            _gateSave = null;
            _areaDrops = null;
            _globalDrops = null;
            _gateCfgDrops = null;
            if (map is GateModeMap)
            {
                try
                {
                    var gateSrc = MapBooster.GetSrcDataDeep(map);
                    _gateCfgDrops = gateSrc != null
                        ? MapBooster.GetMemberValue(gateSrc, "Drops") : null;
                    _gateSave = MapBooster.GetTypedField(map, "MapFuncSaveDataGate");
                    var mapSave = MapBooster.GetTypedField(map, "MapSaveData");
                    var worldId = mapSave != null
                        ? MapBooster.GetMemberValue(
                            MapBooster.GetSrcData(mapSave), "WorldID") : null;
                    if (worldId != null
                        && DataMgr.SP.MapAreaDataDict.TryGetValue(
                            (GUID)worldId, out var area))
                        _areaDrops = MapBooster.GetMemberValue(area, "DropInfos");
                    _globalDrops = MapBooster.GetMemberValue(
                        DataMgr.SP.GameConfig, "GlobalDropInfos");
                }
                catch (Exception ex) { Log.Write("drops resolve: " + ex.Message); }
            }
                MapBooster.DumpDungeonConfig(map);
                MapBooster.DumpTriggersFor(map);
            if (_passActions != null)
            {
                foreach (var a in _passActions)
                {
                    var pR = a.GetType().GetProperty("RefID");
                    var pN = a.GetType().GetProperty("Num");
                    Log.Write("passAction: " + a.GetType().Name
                        + " ref=" + (pR != null ? pR.GetValue(a) + "" : "-")
                        + " num=" + (pN != null ? pN.GetValue(a) + "" : "-"));
                }
            }
            else
            {
                Log.Write("passActions: NULL");
            }
            _batchMap = map;
            _sw.Restart();
            EnsurePanel();
            if (!_waiting)
            {
                MapBooster.PauseGrind();
                MapBooster.HideLogs();
            }
            _acc.Clear();
            _accExp = 0;
            _fightBase = 0;
            _castUses = 0;
            _castSw.Restart();
            _skillDiagDone = false;
            _skipLogged.Clear();
            _sim.Clear();
            _expPer.Clear();
            _losses = 0;
            foreach (var w in _tw)
            {
                try { w.Close(); } catch { }
            }
            _tw.Clear();
            _tp.Clear();
            _running = true;
            _stopReq = false;
            _target = target;
            _done = 0;
            _lastRebuild = 0;
            _lastSpeedLog = 0;
            _level = level;
            _loot.Clear();
            _lost.Clear();
            EnsurePanel();
            if (_chunk != null) _chunk.Stop();
            _chunk = new DispatcherTimer(DispatcherPriority.Input);
            _chunk.Interval = TimeSpan.FromMilliseconds(8);
            _chunk.Tick += ChunkTick;
            _chunk.Start();
        }

        internal static void Stop()
        {
            _stopReq = true;
        }

        // 分解背包未锁装备：每种 TableID 保留 5 件，多余走游戏原生 ResolveAllUnlcok。
        // 仅普通装备（GetType()==typeof(Equip)，排除法宝等子类），锁定的不动。
        internal static string DismantlePreview()
        {
            var role = GameController.CurrentRole;
            if (role == null) return null;
            List<Entity> plan = BuildDismantlePlan(role);
            if (plan.Count <= 0) return null;
            var per = new Dictionary<GUID, int>();
            foreach (var e in plan)
            {
                if (per.ContainsKey(e.TableID)) per[e.TableID]++;
                else per[e.TableID] = 1;
            }
            var sb = new System.Text.StringBuilder();
            sb.Append("将分解 ").Append(plan.Count)
                .AppendLine(" 件未锁装备（每种保留5件）：");
            int shown = 0;
            foreach (var kv in per)
            {
                if (shown >= 12) { sb.AppendLine().Append("..."); break; }
                sb.AppendLine().Append(kv.Key.RefName).Append(" x").Append(kv.Value);
                shown++;
            }
            return sb.ToString();
        }

        private static List<Entity> BuildDismantlePlan(Role role)
        {
            var slots = role.Bag.EntitySlots.ToList();
            var keep = new Dictionary<GUID, int>();
            foreach (var e in slots)
            {
                if (e == null || e.IsLocked) continue;
                if (e.GetType() != typeof(Equip)) continue;
                if (keep.ContainsKey(e.TableID)) keep[e.TableID]++;
                else keep[e.TableID] = 1;
            }
            var plan = new List<Entity>();
            foreach (var e in slots)
            {
                if (e == null || e.IsLocked) continue;
                if (e.GetType() != typeof(Equip)) continue;
                int c;
                if (!keep.TryGetValue(e.TableID, out c) || c <= 5) continue;
                keep[e.TableID] = c - 1;
                plan.Add(e);
            }
            return plan;
        }

        internal static string DismantleKeepFive()
        {
            var role = GameController.CurrentRole;
            if (role == null) return null;
            var plan = BuildDismantlePlan(role);
            if (plan.Count <= 0) return "没有需要分解的多余装备";
            var trash = new EntityContainerList();
            foreach (var e in plan)
            {
                role.Bag.TakeOut(e);
                trash.Pick(new List<Entity> { e });
            }
            var outs = new EntityContainerList();
            trash.ResolveAllUnlcok(outs);
            try { role.Pick(outs, PickSourceEnum.Award); }
            catch (Exception ex) { Log.Write("fenjie pick fail: " + ex.Message); }
            var left = trash.ToList();
            if (left.Count > 0)
            {
                try { role.Pick(PickSourceEnum.GetBack, left.ToArray()); }
                catch { }
            }
            Log.Write("fenjie: moved=" + plan.Count + " outs=" + outs.Count);
            return "已分解 " + plan.Count + " 件装备，产物已进背包";
        }

        internal static bool Running
        {
            get { return _running; }
        }

        internal static void InvalidateDungeonCaches()
        {
            _tp.Clear();
            _sim.Clear();
        }

        private static BattleGroundPanel CreatePanel()
        {
            var p = new BattleGroundPanel();
            var w = new Window
            {
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                Left = -20000,
                Top = 0,
                Width = 400,
                Height = 300,
                Content = p
            };
            w.Show();
            w.Hide();
            _tw.Add(w);
            return p;
        }

        private static void EnsurePanel()
        {
            if (_panel != null) return;
            var w = new Window
            {
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                Left = -20000,
                Top = 0,
                Width = 400,
                Height = 300
            };
            _panel = new BattleGroundPanel();
            w.Content = _panel;
            w.Show();
            w.Hide();
            _tw.Add(w);
            _host = w;
        }

        private static void ChunkTick(object s, EventArgs e)
        {
            if (_stopReq || GameController.CurrentRole == null)
            {
                Finish();
                return;
            }
            if (_waiting)
            {
                var g0 = _batchMap != null
                    ? MapBooster.GetGroundFor(_batchMap)
                    : MapBooster.GetAnyGround();
                var timedOut = _sw.Elapsed.TotalSeconds > 90;
                bool go = timedOut;
                if (g0 == null) go = true;
                else if (g0.BattleState != BattleStateEnum.InBattle) go = true;
                else if (_endSeen) go = true;
                else if (_waitHandler == null && g0 != null)
                {
                    _waitGround = g0;
                    _waitHandler = (s2, e2) => { _endSeen = true; };
                    _waitGround.AddHandler(
                        BattleGroundPanel.OnBattleEndEvent, _waitHandler, true);
                    Log.Write("waiting for battle-end event");
                }
                if (go)
                {
                    DetachWait();
                    if (timedOut) Log.Write("wait timeout");
                    _batchMap = null;
                    _waiting = false;
                    MapBooster.PauseGrind();
                    MapBooster.HideLogs();
                    MapBooster.SetStatus("");
                    Log.Flush();
                }
                else
                {
                    MapBooster.SetStatus(
                        "\u7b49\u5f85\u5f53\u524d\u6218\u6597\u7ed3\u675f...");
                }
                return;
            }
            var ground = _panel;
            if (ground == null) { Finish(); return; }
            SkillDiag(GameController.CurrentRole);
            _sw.Restart();
            var total = MapBooster.GroupCount();
            var counts = new Dictionary<int, int>();
            while (_done < _target && _sw.Elapsed.TotalMilliseconds < 15)
            {
                var role = GameController.CurrentRole;
                int alive = 0;
                int gi = -1;
                for (int t = 0; t < total; t++)
                {
                    var cand = (_done + t) % total;
                    int[] sx;
                    if (_sim.TryGetValue(cand, out sx) && sx.Length > 2
                        && sx[2] == 1)
                        continue;
                    alive++;
                    if (gi < 0) gi = cand;
                }
                if (gi < 0)
                {
                    Log.Write("all teams excluded, stop at " + _done);
                    Finish();
                    return;
                }
                int[] st;
                if (!_sim.TryGetValue(gi, out st))
                {
                    st = new int[3];
                    _sim[gi] = st;
                }
                bool fast = st[0] >= 5 && st[1] == st[0];
                var enemies = MapBooster.BuildGroup(gi);
                if (enemies == null)
                {
                    st[2] = 1;
                    continue;
                }
                if (!fast && st[0] == 0)
                {
                    BattleUnit ru0; BattleUnit pu0;
                    role.Battle.GetBattleUnites(out ru0, out pu0);
                    if (ru0 != null && IsOverwhelming(ru0, pu0, enemies))
                    {
                        st[0] = 5;
                        st[1] = 5;
                        fast = true;
                    }
                }
                if (fast)
                {
                    BattleGroundPanel tp;
                    if (!_tp.TryGetValue(gi, out tp) || tp == null)
                    {
                        tp = CreatePanel();
                        tp.InitEnemyTeam(enemies);
                        _tp[gi] = tp;
                    }
                    Log.Write("team " + gi + " isBoss=" + tp.IsBossBattle);
                    int c;
                    counts.TryGetValue(gi, out c);
                    counts[gi] = c + 1;
                    _emptyList.Clear();
                    _swB.Restart();
                    MarkEnemiesDead(tp);
                    role.BattleEnd(true, tp.EnemyTeam, _emptyList, false);
                    _swB.Stop();
                    _beMs += _swB.Elapsed.TotalMilliseconds;
                    _beN++;
                    if (_beN == 200)
                    {
                        Log.Write(string.Format(
                            "bench: avg BattleEnd={0:F3}ms",
                            _beMs / _beN));
                        _beMs = 0;
                        _beN = 0;
                    }
                    _done++;
                    _castUses++;
                    if (_done % MapBooster.GroupCount() == 0)
                    {
                        try
                        {
                            if (_passActions != null && _passActions.Count > 0)
                            {
                                var rec = new GameActionExecuteRecord();
                                GameController.SP.DoGameAction(_passActions, rec, null);
                                Log.Write("granted entries=" + rec.EntityCount.Count);
                                foreach (var kv in rec.EntityCount)
                                {
                                    var name = kv.Key.RefName;
                                    if (_loot.ContainsKey(name))
                                        _loot[name] += (ulong)kv.Value;
                                    else _loot[name] = (ulong)kv.Value;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Write("pass grant fail: " + ex.Message);
                        }
                    }
                    continue;
                }
                if (_sw.Elapsed.TotalMilliseconds > 10)
                {
                    break;
                }
                BattleUnit ru; BattleUnit pu;
                role.Battle.GetBattleUnites(out ru, out pu);
                if (ru != null) ru.Renew(true);
                if (pu != null) pu.Renew(true);
                ground.InitRoleTeam(ru, pu);
                ground.InitEnemyTeam(enemies);
                ground.StartBattle(true);
                MapBooster.PumpBattle(ground);
                if (ground.BattleState != BattleStateEnum.Win)
                {
                    st[0]++;
                    st[2] = 1;
                    _losses++;
                    continue;
                }
                CollectLoot(ground, role, gi);
                _done++;
                _castUses++;
            }
            var role2 = GameController.CurrentRole;
            var param = new CreateFactoryParam();
            param.Level = _level;
            foreach (var kv in counts)
            {
                BattleGroundPanel tp;
                if (!_tp.TryGetValue(kv.Key, out tp) || tp == null) continue;
                try
                {
                    int samples = Math.Min(kv.Value, 20);
                    var sum = new Dictionary<GUID, double>();
                    for (int s2 = 0; s2 < samples; s2++)
                    {
                        _dict.Clear();
                        var dict = _dict;
                        tp.CalculateBaseLoot(dict);
                        var dpT = GetDP(role2);
                        tp.CalculateMonsterLoot(dict, dpT);
                        CalcMonsterLootAlive(tp, dict, dpT);
                        var edi = MapBooster.GetTeamDropInfos(kv.Key);
                        if (edi != null)
                            InvokeCalcDrops(edi, dict, tp, role2);
                        if (_areaDrops != null)
                            InvokeCalcDrops(_areaDrops, dict, tp, role2);
                        if (_globalDrops != null)
                            InvokeCalcDrops(_globalDrops, dict, tp, role2);
                        if (_gateCfgDrops != null)
                            InvokeCalcDrops(_gateCfgDrops, dict, tp, role2);
                        if (_patrolDrops != null)
                            InvokeCalcDrops(_patrolDrops, dict, tp, role2);
                        if (s2 == 0)
                            Log.Write("loot calc: dict=" + dict.Count
                                + " edi=" + (edi != null) + " area="
                                + (_areaDrops != null) + " gate="
                                + (_gateCfgDrops != null));
                        foreach (var key in dict.Keys)
                        {
                            double cur;
                            sum.TryGetValue(key, out cur);
                            sum[key] = cur + dict[key];
                        }
                    }
                    double expSum = 0;
                    if (sum.TryGetValue(_expId, out expSum))
                        sum.Remove(_expId);
                    var expPerBattle = samples > 0
                        ? Math.Round(expSum / samples) : 0;
                    _expPer[kv.Key] = expPerBattle;
                    if (expPerBattle > 0)
                    {
                        ulong est = (ulong)Math.Round(expPerBattle * kv.Value);
                        _accExp += est;
                        _fightBase += est;
                    }
                    var lootList = new List<Entity>();
                    foreach (var key in sum.Keys)
                    {
                        var amt = Math.Round(sum[key] * kv.Value / samples);
                        var list = CreateFactory.CreateEntitys(
                            key, amt.ToUlong(), param);
                        lootList.AddRange(list);
                    }
                    if (lootList.Count > 0)
                        role2.BattleEnd(true, tp.EnemyTeam, lootList, false);
                    try
                    {
                        if (tp.IsBossBattle)
                            MapBooster.FireKillBossTrigger(_batchMap);
                    }
                    catch { }
                    foreach (var e2 in lootList)
                    {
                        _acc.Add(e2);
                        if (_loot.ContainsKey(e2.Name))
                            _loot[e2.Name] += e2.StackNum;
                        else _loot[e2.Name] = e2.StackNum;
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("turbo loot fail: " + ex.Message);
                }
            }
            if (counts.Count > 0 && _batchMap != null)
            {
                var totalExp = 0.0;
                foreach (var kv in counts)
                {
                    double ePB;
                    if (_expPer.TryGetValue(kv.Key, out ePB))
                        totalExp += ePB * kv.Value;
                }
                var winsSum = 0;
                foreach (var c2 in counts.Values) winsSum += c2;
                MapBooster.AddGateStats(_batchMap, winsSum, totalExp);
            }
            CollectGateLoot(_batchMap);
            if (_accExp > 0 && role2 != null)
            {
                ulong expTick = _accExp;
                try { role2.Wallet.Pick(_expId, expTick); }
                catch (Exception ex) { Log.Write("exp fail: " + ex.Message); }
                try { GrantFightSkillExp(role2, _fightBase); }
                catch (Exception ex) { Log.Write("fightskill exp fail: " + ex.Message); }
                _fightBase = 0;
                _accExp = 0;
            }
            else if (role2 != null && _fightBase > 0)
            {
                GrantFightSkillExp(role2, _fightBase);
                _fightBase = 0;
            }
            ApplyCastSkillExp(role2, false);
            if (_acc.Count > 0 && role2 != null)
            {
                try
                {
                    var failed = role2.Pick(PickSourceEnum.Loot, _acc.ToArray());
                    if (failed != null && failed.Count > 0)
                    {
                        // 只有宠物绕过拾取过滤（等同手动拾取，仍受宠物栏容量限制）；
                        // 其余（品质/指定ID过滤）尊重用户过滤设置，不拾取
                        var pets = new List<Entity>();
                        foreach (var e3 in failed)
                        {
                            if (e3 is Pet) pets.Add(e3);
                        }
                        var failed2 = pets.Count > 0
                            ? role2.Pick(PickSourceEnum.Award, pets.ToArray())
                            : null;
                        foreach (var e4 in failed)
                        {
                            if (e4 is Pet && (failed2 == null
                                || !failed2.Contains(e4))) continue;
                            ulong st = e4.StackNum;
                            if (_lost.ContainsKey(e4.Name))
                                _lost[e4.Name] += st;
                            else _lost[e4.Name] = st;
                            if (_loot.ContainsKey(e4.Name))
                            {
                                var rest = (long)_loot[e4.Name] - (long)st;
                                _loot[e4.Name] = rest > 0 ? (ulong)rest : 0UL;
                            }
                            var key5 = e4.Name + "|"
                                + (e4 is Pet ? "pet" : "filter");
                            if (!_skipLogged.Contains(key5))
                            {
                                _skipLogged.Add(key5);
                                Log.Write("pick skip: " + e4.Name
                                    + " x" + st
                                    + (e4 is Pet ? " (petbag full)" : " (filtered)"));
                            }
                        }
                    }
                }
                catch (Exception ex) { Log.Write("pick fail: " + ex.Message); }
                _acc.Clear();
            }
            if (_done - _lastRebuild >= 2000)
            {
                _lastRebuild = _done;
                try
                {
                    foreach (var w in _tw)
                    {
                        try { w.Close(); } catch { }
                    }
                    _tw.Clear();
                    _tp.Clear();
                    _host = null;
                    _panel = null;
                    EnsurePanel();
                }
                catch { }
            }
            if (_done - _lastSpeedLog >= 500)
            {
                _lastSpeedLog = _done;
                Log.Write("turbo speed: done=" + _done);
            }
            MapBooster.ReportProgress(_done, _target);
            if (_done >= _target) Finish();
        }

        private static readonly List<Entity> _emptyList = new List<Entity>();
        private static readonly System.Diagnostics.Stopwatch _swB
            = new System.Diagnostics.Stopwatch();
        private static double _beMs;
        private static int _beN;
        private static int _losses;
        private static int _skDiag;
        private static List<GameActionConfigBase> _passActions;
        private static object _gateSave;
        private static object _areaDrops;
        private static object _globalDrops;
        private static object _gateCfgDrops;
        private static object _patrolDrops;
        private static System.Reflection.MethodInfo _calcDropsM;
        // 快速路径没有真实战斗流程，敌人不会进入 Dead 状态；
        // 任务的 KillMonster 计数（TaskComponent.OnBattleEnd）只认 IsDie 单位，
        // 这里用反射把缓存敌队标成 Dead，保证悬赏/任务击杀正常+1。
        private static System.Reflection.FieldInfo _liveField;
        private static object _deadValue;

        private static void MarkEnemiesDead(BattleGroundPanel tp)
        {
            try
            {
                if (_liveField == null)
                {
                    foreach (var f in typeof(BattleUnit).GetFields(
                        System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance))
                    {
                        if (f.FieldType.IsEnum
                            && f.FieldType.Name == "UnitLiveState")
                        {
                            _liveField = f;
                            break;
                        }
                    }
                    if (_liveField == null) return;
                    try { _deadValue = Enum.Parse(_liveField.FieldType, "Dead"); }
                    catch
                    {
                        foreach (var n in Enum.GetNames(_liveField.FieldType))
                        {
                            if (n.Contains("Dead"))
                            {
                                _deadValue = Enum.Parse(_liveField.FieldType, n);
                                break;
                            }
                        }
                    }
                }
                if (_liveField == null || _deadValue == null) return;
                var team = tp.EnemyTeam;
                if (team == null) return;
                foreach (var u in team)
                {
                    if (u == null) continue;
                    _liveField.SetValue(u, _deadValue);
                }
            }
            catch (Exception ex) { Log.Write("mark dead fail: " + ex.Message); }
        }

        private static double _savedHunger;

        internal static double HungerMax()
        {
            try
            {
                var m = Convert.ToDouble(
                    DataMgr.Config.HungerMax,
                    System.Globalization.CultureInfo.InvariantCulture);
                if (m > 0) return m;
            }
            catch { }
            return 9999;
        }

        // 角色绑定时的自愈：恢复上次批量未完成的饥饿还原（异常退出残留），
        // 或把超过游戏上限（DataMgr.Config.HungerMax）的饱腹度压回上限。
        internal static void RestoreOrClampHunger()
        {
            if (Running) return;
            var role = GameController.CurrentRole;
            if (role == null) return;
            try
            {
                double max = HungerMax();
                if (_hungerSaved)
                {
                    double v = Math.Min(_savedHunger, max);
                    role.Hunger.Hunger = v;
                    _hungerSaved = false;
                    Log.Write("hunger pending restore: " + v);
                    return;
                }
                if (role.Hunger.Hunger > max)
                {
                    role.Hunger.Hunger = max;
                    Log.Write("hunger clamp to max: " + max);
                }
            }
            catch (Exception ex) { Log.Write("hunger fix fail: " + ex.Message); }
        }
        private static readonly Dictionary<GUID, ulong> _bagSnapshot
            = new Dictionary<GUID, ulong>();
        private static bool _hungerSaved;
        private static bool _waiting;
        private static object _batchMap;
        private static bool _endSeen;
        private static BattleGroundPanel _waitGround;
        private static System.Windows.RoutedEventHandler _waitHandler;

        private static bool IsOverwhelming(BattleUnit ru, BattleUnit pu,
            BattleUnit[] enemies)
        {
            try
            {
                double ourAtk = ru.AttackNormalLow
                    + (pu != null ? pu.AttackNormalLow : 0);
                double ourHp = ru.HPMax + (pu != null ? pu.HPMax : 0);
                double eHp = 0;
                double eAtk = 0;
                foreach (var e in enemies)
                {
                    if (e == null) continue;
                    eHp += e.HPMax;
                    eAtk += e.AttackNormalHight;
                }
                return eHp > 0 && ourAtk * 2 >= eHp && eAtk * 10 <= ourHp;
            }
            catch { return false; }
        }

        private static readonly List<Entity> _acc = new List<Entity>();
        private static readonly Dictionary<int, double> _expPer
            = new Dictionary<int, double>();
        private static readonly Dictionary<int, int[]> _sim
            = new Dictionary<int, int[]>();
        private static ulong _accExp;
        private static readonly GUID _expId = (GUID)"#BaseExp";
        // #BaseExp 中尚未走真实 BattleEnd 结算的部分（快速路径估算）→ 折算给 FightExp 类技能
        private static ulong _fightBase;
        // 快速路径模拟的场次数 → 折算给主动战斗技能（Used 类，如符箓攻击/沉默符）
        private static long _castUses;
        private static readonly System.Diagnostics.Stopwatch _castSw
            = new System.Diagnostics.Stopwatch();
        private static bool _skillDiagDone;
        private static readonly HashSet<string> _skipLogged
            = new HashSet<string>();

        private static void SkillDiag(Role role)
        {
            if (_skillDiagDone || role == null) return;
            _skillDiagDone = true;
            try
            {
                var comp = role.Skill;
                if (comp == null) return;
                var ids = new List<GUID>(comp.SlotDict.Values);
                foreach (var id in ids)
                {
                    var sk = comp.FindSkill(id);
                    if (sk == null || sk.SrcData == null) continue;
                    var lu = sk.SrcData.LevelUp;
                    Log.Write("skill diag: " + id.IDStr
                        + " active=" + !sk.SrcData.BattleSkillID.IsNull()
                        + " way=" + (lu != null ? lu.GetWay.ToString() : "null")
                        + " lv=" + sk.Level + "/" + sk.LevelMax
                        + " exp=" + sk.AccumulateExp);
                }
                Log.Flush();
            }
            catch (Exception ex) { Log.Write("skill diag fail: " + ex.Message); }
        }

        private static void GrantFightSkillExp(Role role, ulong baseExpStack)
        {
            if (role == null || baseExpStack == 0) return;
            var comp = role.Skill;
            if (comp == null) return;
            double scale = 0.0;
            try
            {
                scale = role.GetAttribValue(
                    AttribEnum.LootFloat_BSkillExpConvertScale) / 100.0;
            }
            catch { }
            double exp = Math.Max(0.0,
                Math.Round((double)baseExpStack * 0.5 * (1.0 + scale)));
            if (exp <= 0.0) return;
            var ids = new List<GUID>(comp.SlotDict.Values);
            foreach (var id in ids)
            {
                var sk = comp.FindSkill(id);
                if (sk == null || sk.SrcData == null) continue;
                var lu = sk.SrcData.LevelUp;
                if (lu == null || lu.GetWay != UpExpGetWay.FightExp) continue;
                AddSkillExp(comp, sk, exp);
            }
        }

        private static void AddSkillExp(SkillComponent comp, Skill sk, double exp)
        {
            if (exp <= 0.0 || sk.Level >= sk.LevelMax) return;
            int lv0 = sk.Level;
            bool up = sk.GetExperience(exp);
            if (up) comp.DoSkillRelation(sk);
            int guard = 0;
            while (up && sk.Level < sk.LevelMax && guard++ < 64)
            {
                double cost = sk.GetLevelUpCost();
                if (cost <= 0.0 || sk.AccumulateExp < cost) break;
                bool up2 = sk.GetExperience(0);
                if (!up2) break;
                comp.DoSkillRelation(sk);
            }
            if (sk.Level != lv0)
                Log.Write("skill lv up: " + sk.TableID.IDStr
                    + " " + lv0 + "->" + sk.Level);
        }

        private static void ApplyCastSkillExp(Role role, bool force)
        {
            try
            {
                if (role == null) return;
                if (!force && _castSw.ElapsedMilliseconds < 250) return;
                if (_castUses <= 0) return;
                long uses = _castUses;
                _castUses = 0;
                _castSw.Restart();
                var comp = role.Skill;
                if (comp == null) return;
                double bonus = 0.0;
                try
                {
                    bonus = role.GetAttribValue(
                        AttribEnum.LootFloat_SkillUsedExpOffset);
                }
                catch { }
                double per = Math.Floor(1.0 + bonus);
                if (per < 1.0) per = 1.0;
                double add = per * (double)uses * MapBooster.SkillExpMult;
                if (add <= 0.0) return;
                var ids = new List<GUID>(comp.SlotDict.Values);
                foreach (var id in ids)
                {
                    var sk = comp.FindSkill(id);
                    if (sk == null || sk.SrcData == null) continue;
                    if (sk.SrcData.BattleSkillID.IsNull()) continue;
                    var lu = sk.SrcData.LevelUp;
                    if (lu == null || lu.GetWay != UpExpGetWay.Used) continue;
                    double e0 = sk.AccumulateExp;
                    AddSkillExp(comp, sk, add);
                    Log.Write("cast exp add: " + id.IDStr + " lv=" + sk.Level
                        + " exp " + e0 + "->" + sk.AccumulateExp
                        + " (uses=" + uses + " add=" + add + ")");
                }
            }
            catch (Exception ex) { Log.Write("cast exp fail: " + ex.Message); }
        }

        private static void CollectLoot(BattleGroundPanel g, Role role, int gi)
        {
            try
            {
                _dict.Clear();
                var dict = _dict;
                g.CalculateBaseLoot(dict);
                var dpG = GetDP(role);
                g.CalculateMonsterLoot(dict, dpG);
                var edi = MapBooster.GetTeamDropInfos(gi);
                if (edi != null)
                    InvokeCalcDrops(edi, dict, g, role);
                if (_areaDrops != null)
                    InvokeCalcDrops(_areaDrops, dict, g, role);
                if (_globalDrops != null)
                    InvokeCalcDrops(_globalDrops, dict, g, role);
                if (_gateCfgDrops != null)
                    InvokeCalcDrops(_gateCfgDrops, dict, g, role);
                if (_patrolDrops != null)
                    InvokeCalcDrops(_patrolDrops, dict, g, role);
                var bag = new EntityContainerList();
                var param = new CreateFactoryParam();
                param.Level = _level;
                foreach (var key in new List<GUID>(dict.Keys))
                {
                    var list = CreateFactory.CreateEntitys(
                        key, dict[key].ToUlong(), param);
                    bag.Pick(list);
                }
                var list2 = bag.ToList();
                role.BattleEnd(true, g.EnemyTeam, list2, false);
                foreach (var e2 in list2)
                {
                    if (e2.TableID == _expId)
                    {
                        _accExp += e2.StackNum;
                        continue;
                    }
                    _acc.Add(e2);
                    if (_loot.ContainsKey(e2.Name)) _loot[e2.Name] += e2.StackNum;
                    else _loot[e2.Name] = e2.StackNum;
                }
            }
            catch (Exception ex) { Log.Write("maploot fail: " + ex.Message); }
        }

        private static void DetachWait()
        {
            try
            {
                if (_waitGround != null && _waitHandler != null)
                    _waitGround.RemoveHandler(
                        BattleGroundPanel.OnBattleEndEvent, _waitHandler);
            }
            catch { }
            _waitGround = null;
            _waitHandler = null;
            _endSeen = false;
        }

        private static int _lootDiagDone;

        internal static DropParam GetDP(Role role)
        {
            var dp = role.GetDropParam();
            var r = MapBooster.DropRate;
            if (r > 0 && r != 1.0)
            {
                dp.OddsOffset *= r;
                dp.NumberMultiply *= r;
            }
            return dp;
        }

        internal static void CalcMonsterLootAlive(BattleGroundPanel tp,
            Dictionary<GUID, double> dict, DropParam dp)
        {
            var diag = _lootDiagDone < 2;
            foreach (BattleUnit item in tp.EnemyTeam)
            {
                if (!(item.RelateObj is Monster monster)) continue;
                if (diag)
                {
                    try
                    {
                        var nD = -1;
                        var srcM = monster.GetType().GetProperty("SrcData");
                        var sv = srcM != null ? srcM.GetValue(monster) : null;
                        if (sv != null)
                        {
                            var pDI = sv.GetType().GetProperty("DropInfos");
                            var diV = pDI != null
                                ? pDI.GetValue(sv) as System.Collections.ICollection
                                : null;
                            nD = diV != null ? diV.Count : -1;
                        }
                        Log.Write("mob diag: " + nD
                            + " tags=" + monster.Tags.Count
                            + " prefix=" + (monster.PrefixTableData != null));
                    }
                    catch { }
                }
                var param2 = dp.Overlay(monster.GetDropParam());
                GameUtils.CalculateDrop(monster.SrcData.DropInfos, dict, param2, tp, item);
                foreach (var tag in monster.Tags)
                    GameUtils.CalculateDrop(tag.DropInfos, dict, param2, tp, item);
                if (monster.PrefixTableData != null)
                    GameUtils.CalculateDrop(monster.PrefixTableData.DropInfos,
                        dict, param2, tp, item);
            }
            if (diag) _lootDiagDone++;
        }

        private static void InvokeCalcDrops(object dropInfos,
            Dictionary<GUID, double> dict, BattleGroundPanel tp, Role role)
        {
            var dp = GetDP(role);
            try
            {
                if (_calcDropsM == null)
                {
                    foreach (var m in typeof(GameUtils).GetMethods(
                        System.Reflection.BindingFlags.Public
                        | System.Reflection.BindingFlags.Static))
                    {
                        if (m.Name != "CalculateDropOnBattleEnd") continue;
                        var ps = m.GetParameters();
                        if (ps.Length == 5) { _calcDropsM = m; break; }
                    }
                }
                if (_calcDropsM == null) return;
                _calcDropsM.Invoke(null, new[]
                    { dropInfos, dict, _gateSave, tp.EnemyTeam, dp });
            }
            catch (Exception ex)
            {
                Log.Write("calc drops fail: " + ex.Message);
            }
        }

        private static bool _gateLootBroken;

        private static void CollectGateLoot(object map, bool diag = false)
        {
            if (_gateLootBroken) return;
            try
            {
                var m = map.GetType().GetMethod("Pb6GxQajZy",
                    System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance);
                var inv = m != null ? m.Invoke(map, null) : null;
                if (inv == null) return;
                EntityContainerList cl = FindContainer(inv);
                if (cl == null)
                {
                    _gateLootBroken = true;
                    Log.Write("gate container NOT FOUND in "
                        + inv.GetType().Name);
                    Log.Flush();
                    return;
                }
                var list = cl.ToList();
                if (list.Count == 0) return;
                var role = GameController.CurrentRole;
                if (role != null)
                    role.Pick(PickSourceEnum.Loot, list.ToArray());
                foreach (var e2 in list)
                {
                    if (e2.TableID == _expId)
                    {
                        _accExp += e2.StackNum;
                        continue;
                    }
                    if (_loot.ContainsKey(e2.Name))
                        _loot[e2.Name] += e2.StackNum;
                    else _loot[e2.Name] = e2.StackNum;
                    if (diag)
                        Log.Write("real drop: " + e2.Name + " x"
                            + e2.StackNum);
                }
                cl.Clear();
                if (diag) Log.Write("gate loot swept: " + list.Count);
            }
            catch (Exception ex)
            {
                _gateLootBroken = true;
                Log.Write("gate loot disabled: " + ex.Message);
                Log.Flush();
            }
        }

        private static EntityContainerList FindContainer(object obj)
        {
            for (var t = obj.GetType(); t != null; t = t.BaseType)
            {
                foreach (var f in t.GetFields(
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance))
                {
                    if (f.FieldType == typeof(EntityContainerList))
                    {
                        try { return f.GetValue(obj) as EntityContainerList; }
                        catch { }
                    }
                }
                foreach (var pr in t.GetProperties(
                    BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance))
                {
                    if (pr.GetIndexParameters().Length > 0) continue;
                    if (pr.PropertyType == typeof(EntityContainerList))
                    {
                        try { return pr.GetValue(obj) as EntityContainerList; }
                        catch { }
                    }
                }
            }
            return null;
        }

        private static void Finish()
        {
            DetachWait();
            MapBooster.ResumeGrind();
            MapBooster.ShowLogs();
            try
            {
                var r2 = GameController.CurrentRole;
                if (_hungerSaved && r2 != null)
                {
                    double max = HungerMax();
                    double v = Math.Min(_savedHunger, max);
                    r2.Hunger.Hunger = v;
                    _hungerSaved = false;
                    Log.Write("hunger restored: " + v);
                }
            }
            catch { }
            if (_bagSnapshot.Count > 0)
            {
                var r2 = GameController.CurrentRole;
                try
                {
                    var now = new Dictionary<GUID, ulong>();
                    foreach (var e in r2.Bag.EntitySlots.ToList())
                    {
                        if (e == null) continue;
                        ulong cur;
                        now.TryGetValue(e.TableID, out cur);
                        now[e.TableID] = cur + e.StackNum;
                    }
                    var sm2 = r2.StoreMaterial;
                    if (sm2 != null && sm2.IsEnable)
                    {
                        foreach (var er in sm2.Items)
                        {
                            if (er == null) continue;
                            ulong cur;
                            now.TryGetValue(er.TableID, out cur);
                            now[er.TableID] = cur + er.StackNum;
                        }
                    }
                    foreach (var kv in _bagSnapshot)
                    {
                        ulong cur;
                        now.TryGetValue(kv.Key, out cur);
                        var diff = (long)kv.Value - (long)cur;
                        if (diff <= 0) continue;
                        var deficit = (ulong)diff;
                        {
                            var param = new CreateFactoryParam();
                            param.Level = _level;
                            var list = CreateFactory.CreateEntitys(
                                kv.Key, deficit, param);
                            if (list.Count > 0)
                                r2.Pick(PickSourceEnum.Loot, list.ToArray());
                        }
                    }
                    _bagSnapshot.Clear();
                }
                catch (Exception ex) { Log.Write("bag restore fail: " + ex.Message); }
            }
            ApplyCastSkillExp(GameController.CurrentRole, true);
            Log.Flush();
            if (_chunk != null) { _chunk.Stop(); _chunk = null; }
            foreach (var w in _tw)
            {
                try { w.Close(); } catch { }
            }
            _tw.Clear();
            _tp.Clear();
            _running = false;
            var sb = new System.Text.StringBuilder();
            sb.Append("\u80dc\u573a: ").Append(_done);
            var skipped = 0;
            foreach (var stv in _sim.Values)
                if (stv.Length > 2 && stv[2] == 1) skipped++;
            sb.Append("  \u8d25\u573a: ").Append(_losses);
            if (skipped > 0)
                sb.Append("  \u8df3\u8fc7\u7ec4: ").Append(skipped);
            if (_loot.Count > 0)
            {
                sb.AppendLine().Append("\u6218\u5229\u54c1\u7edf\u8ba1:");
                int shown = 0;
                foreach (var kv in _loot)
                {
                    if (shown >= 25) { sb.AppendLine().Append("..."); break; }
                    sb.AppendLine().Append(kv.Key).Append(" x").Append(kv.Value);
                    shown++;
                }
            }
            if (_lost.Count > 0)
            {
                sb.AppendLine().Append("\u672a\u62fe\u53d6(\u8fc7\u6ee4/\u5ba0\u7269\u680f\u6ee1):");
                int shown2 = 0;
                foreach (var kv in _lost)
                {
                    if (shown2 >= 10) { sb.AppendLine().Append("..."); break; }
                    sb.AppendLine().Append(kv.Key).Append(" x").Append(kv.Value);
                    shown2++;
                }
            }
            MessageBox.Show(sb.ToString(), "EquipHighlight");
        }
    }
}
