using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace ImperialAutocracy
{
    /// <summary>
    /// 大地图米白部队旗标（队伍名板）的根治闸门。
    ///
    /// 引擎链路（PartyNameplatesVM，125802 反编译实证）：
    ///   Initialize()：进图瞬间遍历 MobileParty.All，凡 IsVisible && CurrentSettlement==null
    ///                 → CreateNameplateFor() 建一面米白盾牌+领主名标签。
    ///   UpdateMobilePartyVisibility()：靠 CampaignEvents.PartyVisibilityChangedEvent 维护，
    ///                 只有 IsVisible 真变化时才移除已建名板。
    ///
    /// 为什么 IsVisible=false 补丁治不住满屏旗标：
    ///   名板在 Init 那一刻按字段建好；此后引擎多处直接写回 IsVisible=true，
    ///   模型补丁/setter 补丁只能拦部分路径，且写回发生在 Init 之后——
    ///   名板一旦建出，除非触发 VisibilityChangedEvent 否则永不消失。
    ///   实测 2026-12-10：session 时 visibleNotHidden=1（字段层全隐），
    ///   但进图截图仍是上百面米白旗——铁证：问题在名板层，不在字段层。
    ///
    /// 对策：直接拦名板创建（唯一入口 CreateNameplateFor），ShouldHide 的队伍
    /// 一律不建旗标；再在 Initialize 后清一遍已经建出的（读档尾段时序兜底）。
    /// 玩家主队与真正的原版王国领主照常显示——只滤 mod 造的队伍。
    /// 全部反射访问，不硬引用 SandBox.ViewModelCollection 程序集。
    /// </summary>
    internal static class IANameplateGate
    {
        private static bool _applied;
        private static Type _vmType;
        private static MethodInfo _create;
        private static MethodInfo _remove;
        private static PropertyInfo _platesProp;
        private static PropertyInfo _partyProp;
        private static bool _markerPatched;
        private static bool _enteredPatched;
        private static PropertyInfo _markerListProp;
        private static bool _updatePatched;
        private static int _updateTick;
        private static int _totalCleaned;
        private static int _statLogged;

        internal static void Apply()
        {
            if (_applied) return;
            try
            {
                // 反射定位：不硬引用程序集，模块加载早期也能安全失败、稍后重试。
                _vmType = Type.GetType(
                    "SandBox.ViewModelCollection.Nameplate.PartyNameplatesVM, SandBox.ViewModelCollection", false);
                if (_vmType == null)
                {
                    // 备用：遍历已载入程序集找同名类型（程序集名可能随版本变）。
                    foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type t = a.GetType("SandBox.ViewModelCollection.Nameplate.PartyNameplatesVM", false);
                        if (t != null) { _vmType = t; break; }
                    }
                }
                if (_vmType == null) return; // UI 类尚未载入，下次再试

                _create = _vmType.GetMethod("CreateNameplateFor", BindingFlags.Instance | BindingFlags.NonPublic);
                _remove = _vmType.GetMethod("RemoveNameplate", BindingFlags.Instance | BindingFlags.NonPublic);
                _platesProp = _vmType.GetProperty("Nameplates", BindingFlags.Instance | BindingFlags.Public);
                Type plateType = Type.GetType(
                    "SandBox.ViewModelCollection.Nameplate.PartyNameplateVM, SandBox.ViewModelCollection", false);
                if (plateType == null)
                    foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type t = a.GetType("SandBox.ViewModelCollection.Nameplate.PartyNameplateVM", false);
                        if (t != null) { plateType = t; break; }
                    }
                _partyProp = plateType != null ? plateType.GetProperty("Party", BindingFlags.Instance | BindingFlags.Public) : null;
                if (_create == null) return;

                var h = new Harmony("ImperialAutocracy.NameplateGate");
                h.Patch(_create, prefix: new HarmonyMethod(
                    AccessTools.Method(typeof(IANameplateGate), "CreatePrefix")));
                bool canClean = _remove != null && _platesProp != null && _partyProp != null;
                MethodInfo init = _vmType.GetMethod("Initialize", BindingFlags.Instance | BindingFlags.Public);
                if (init != null && canClean)
                    h.Patch(init, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(IANameplateGate), "InitPostfix")));
                // 2026-12-10 决定性补丁：名板在 IsVisible 变 false 之前就已建好，
                // 而 VisibilityChangedEvent 在 VM 注册监听前发生 → 名板永不移除。
                // 挂到每帧调用的 Update（public 大方法不会被内联），主动清理漏网名板。
                MethodInfo update = _vmType.GetMethod("Update", BindingFlags.Instance | BindingFlags.Public);
                if (update != null && canClean)
                {
                    h.Patch(update, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(IANameplateGate), "UpdatePostfix")));
                    _updatePatched = true;
                }

                // 2026-12-10 第二真凶：城镇名板上的驻军/队伍标记（SettlementNameplatePartyMarkersVM）。
                // 截图里贴满城镇的米白盾牌就是它——IsMobilePartyValid 对非驻军/非民兵/非军团
                // 领主队一律 return true，完全不看 IsVisible，故字段层与 PartyNameplatesVM
                // 两层补丁都罩不住。这里把这个唯一入口也加上闸门：应隐队伍不显示标记。
                Type markerType = Type.GetType(
                    "SandBox.ViewModelCollection.Nameplate.SettlementNameplatePartyMarkersVM, SandBox.ViewModelCollection", false);
                if (markerType == null)
                    foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type t = a.GetType("SandBox.ViewModelCollection.Nameplate.SettlementNameplatePartyMarkersVM", false);
                        if (t != null) { markerType = t; break; }
                    }
                MethodInfo valid = markerType != null
                    ? markerType.GetMethod("IsMobilePartyValid", BindingFlags.Instance | BindingFlags.NonPublic)
                    : null;
                if (valid != null)
                {
                    h.Patch(valid, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(IANameplateGate), "MarkerValidPostfix")));
                    _markerPatched = true;
                }
                // 已经建出的标记不会因 IsMobilePartyValid 补丁自动消失——
                // PopulatePartyList 每次重建后，把漏进来的领主队标记就地摘掉。
                MethodInfo populate = markerType != null
                    ? markerType.GetMethod("PopulatePartyList", BindingFlags.Instance | BindingFlags.NonPublic)
                    : null;
                if (populate != null)
                {
                    _markerListProp = markerType.GetProperty("PartiesInSettlement",
                        BindingFlags.Instance | BindingFlags.Public);
                    h.Patch(populate, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(IANameplateGate), "MarkerPopulatePostfix")));
                }
                // 2026-12-13 IL 实锤漏网路径：OnSettlementEntered 直接 new 一个 marker 塞进列表，
                // 不经 PopulatePartyList。前面只在 valid/populate 上动刀全被方法组绕过。
                // 这里在「入城回调」入口挡一道：应隐队伍直接不给建标记。
                MethodInfo entered = markerType != null
                    ? markerType.GetMethod("OnSettlementEntered", BindingFlags.Instance | BindingFlags.NonPublic)
                    : null;
                if (entered != null)
                {
                    h.Patch(entered, prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(IANameplateGate), "MarkerEnteredPrefix")));
                    _enteredPatched = true;
                }

                _applied = true;
                IA.Log("nameplate gate: applied create=" + (_create != null) + " initCleanup="
                    + (init != null && _remove != null && _platesProp != null && _partyProp != null)
                    + " updateClean=" + _updatePatched + " markerValid=" + _markerPatched
                    + " markerEntered=" + _enteredPatched);
            }
            catch (Exception ex) { IA.Log("nameplate gate failed - " + ex.Message); }
        }

        /// <summary>城镇名板驻军标记闸门：贴在城镇旁的米白盾牌的根治点。
        ///
        /// 引擎 IsMobilePartyValid 对「非驻军/非民兵/非军团」的领主队一律 return true，
        /// 完全不看 IsVisible——存档 130 支领主队停在城镇旁就叠成满屏盾牌。
        /// 这里只滤城镇名板上的领主队标记；驻军/民兵/商队照常，玩家主队照常。
        /// 大地图上行军领主的旗号由 PartyNameplatesVM 管，不受影响——
        /// 用户要的「保留原版领主旗号」仍然成立，只是城里不再堆一串小盾牌。</summary>
        /// <summary>PopulatePartyList 后清理：把已建出的领主队标记就地摘掉。
        /// IsMobilePartyValid 是引擎的小方法会被 JIT 内联，patch 它无效——
        /// 必须在不会被内联的调用方 PopulatePartyList 上动刀。
        /// 2026-12-10 实测：补丁挂上但零标记被滤，证明就是内联导致。</summary>
        private static int _populateLogs;
        private static int _populateDumps;
        private static void MarkerPopulatePostfix(object __instance)
        {
            try
            {
                if (_markerListProp == null) return;
                object list = _markerListProp.GetValue(__instance, null);
                if (list == null) return;
                var toRemove = new System.Collections.Generic.List<object>();
                int dumped = 0;
                foreach (object item in (IEnumerable)list)
                {
                    try
                    {
                        PropertyInfo pp = item.GetType().GetProperty("Party", BindingFlags.Instance | BindingFlags.Public);
                        MobileParty mp = pp != null ? pp.GetValue(item, null) as MobileParty : null;
                        if (mp == null || mp.IsMainParty) continue;
                        // 2026-12-13 重写：按身份清。家族(血亲姻亲)/伙伴(酒馆亲招)保留，
                        // 其余如臣子、mod 造的 CharacterObject_*/ia_* 队伍一律不显示驻队标记。
                        Hero h = mp.LeaderHero;
                        if (h == null) continue;
                        // 诊断 dump：每标记打全量身份信息（限量），定位 lordToRemove=0 真因。
                        if (_populateDumps < 40 && dumped < 4)
                        {
                            _populateDumps++; dumped++;
                            IAClan.MemberClass dc = IAClan.MemberClass.Outsider;
                            string dfac = "?"; bool dmine = false;
                            try { dc = IAClan.Classify(h); } catch { }
                            try { dfac = mp.MapFaction != null ? (mp.MapFaction.StringId ?? "?") : "null"; } catch { }
                            try
                            {
                                IFaction mf = mp.MapFaction; Hero p = IA.Player;
                                dmine = mf != null && p != null && (mf == p.Clan || mf == p.MapFaction
                                    || (p.Clan != null && mf == p.Clan.Kingdom));
                            }
                            catch { }
                            IA.Log("marker dump: set=" + (mp.CurrentSettlement != null ? (mp.CurrentSettlement.StringId ?? "?") : "?")
                                + " party=" + (mp.StringId ?? "?") + " hero=" + (h.StringId ?? "?")
                                + " cls=" + dc + " mf=" + dfac + " mine=" + dmine
                                + " inClan=" + (h.Clan == IA.Player?.Clan) + " hide=" + ShouldHideMarker(mp, h));
                        }
                        if (ShouldHideMarker(mp, h)) toRemove.Add(item);
                    }
                    catch { }
                }
                if (_populateLogs < 10)
                {
                    _populateLogs++;
                    int cnt = 0;
                    foreach (object _ in (IEnumerable)list) cnt++;
                    string setName = "-";
                    try
                    {
                        PropertyInfo sp = __instance.GetType().GetProperty("Settlement", BindingFlags.Instance | BindingFlags.Public);
                        var s = sp != null ? sp.GetValue(__instance, null) : null;
                        if (s != null) setName = s.GetType().GetProperty("StringId") != null ? (string)s.GetType().GetProperty("StringId").GetValue(s, null) : "?";
                    }
                    catch { }
                    IA.Log("nameplate populate: set=" + setName + " total=" + cnt + " lordToRemove=" + toRemove.Count);
                }
                if (toRemove.Count == 0) return;
                // MBBindingList<T>.Remove(T) 走 IList 非泛型接口，反射要 cast 而非 GetMethod。
                var il = list as System.Collections.IList;
                if (il == null) return;
                foreach (object item in toRemove)
                    try { il.Remove(item); } catch { }
            }
            catch (Exception ex) { IA.Log("nameplate populate cleanup - " + ex.Message); }
        }

        private static int _markerSampleLogged;

        /// <summary>驻队标记统一判据：家族(血亲姻亲)/伙伴(酒馆亲招)保留旗号；
        /// 臣子、mod 造的 CharacterObject_*/ia_* 队伍、以及无身份标记的自己人一律不建驻队标记。
        /// 用户定则 2026-12-13：家族与伙伴可挂帅且留旗，其余"自己人"旗号不显示。</summary>
        private static bool ShouldHideMarker(MobileParty mp, Hero h)
        {
            if (mp == null || h == null) return false;
            if (mp.IsMainParty) return false;
            // 明确保留的两类：血亲姻亲、酒馆亲招伙伴。
            try
            {
                IAClan.MemberClass cls = IAClan.ClassifyCached(h);   // 工单E：缓存版
                if (cls == IAClan.MemberClass.Partner) return false;   // 伙伴留旗
                if (cls == IAClan.MemberClass.Family) return !IAClan.IsNearKinOfPlayer(h);   // 2026-12-13 只留近亲
                // 2026-12-13 二次裁决：本国外臣/封臣队伍名板/驻队标记一律不建（与 ShouldHide 同口径）。
                if (cls == IAClan.MemberClass.Outsider)
                {
                    try
                    {
                        Kingdom hk = h.Clan != null ? h.Clan.Kingdom : null;
                        Kingdom pk = Clan.PlayerClan != null ? Clan.PlayerClan.Kingdom : null;
                        if (pk == null || hk == null || hk == pk) return true;
                    }
                    catch { return true; }
                }
            }
            catch { }
            // 其余自己人（臣子/无标记的 mod 队伍）一律隐藏。外部敌国领主照常显示。
            try
            {
                IFaction mf = mp.MapFaction;
                Hero p = IA.Player;
                Kingdom pk = Clan.PlayerClan != null ? Clan.PlayerClan.Kingdom : null;
                bool mine = mf != null && p != null && (mf == p.Clan || mf == p.MapFaction
                    || (p.Clan != null && mf == p.Clan.Kingdom));
                // 2026-12-13 实测修复：满屏贴城中文本家旗的真身是分封家族（ia_vassal_*）领主队——
                // 它们的 MapFaction 是家族自身 clan（不是玩家 clan/kingdom 对象），旧判据 mine=false
                // 直接 return false 留旗。凡家族所属王国==玩家王国，或是 mod 分封附庸家族，一律本国隐藏。
                if (!mine && mf is Clan mfClan && pk != null && mfClan.Kingdom == pk) mine = true;
                if (!mine && h.Clan != null && pk != null && h.Clan.Kingdom == pk) mine = true;
                if (!mine && IAClan.IsVassalClan(h.Clan)) mine = true;
                if (!mine) return false;   // 敌国/中立队伍保持引擎原样
            }
            catch { }
            return true;
        }

        private static void MarkerValidPostfix(MobileParty party, ref bool __result)
        {
            if (!__result) return;                 // 引擎本来就判不显示的，不动
            try
            {
                if (party == null || party.IsMainParty) return;
                Hero h = party.LeaderHero;
                if (h == null) return;
                if (!ShouldHideMarker(party, h)) return;
                if (_markerSampleLogged < 12)
                {
                    _markerSampleLogged++;
                    IAClan.MemberClass cls = IAClan.Classify(h);
                    IA.Log("nameplate marker hidden: " + (party.StringId ?? "?")
                        + " hero=" + (h.StringId ?? "?") + " name=" + (h.Name != null ? h.Name.ToString() : "?")
                        + " cls=" + cls);
                }
                __result = false;
            }
            catch { }
        }

        /// <summary>OnSettlementEntered prefix：入城队伍若应隐，直接跳过原方法（不建标记）。</summary>
        private static bool MarkerEnteredPrefix(MobileParty partyEnteredSettlement)
        {
            try
            {
                if (partyEnteredSettlement == null || partyEnteredSettlement.IsMainParty) return true;
                Hero h = partyEnteredSettlement.LeaderHero;
                if (h != null && ShouldHideMarker(partyEnteredSettlement, h))
                {
                    if (_markerSampleLogged < 20)
                    {
                        _markerSampleLogged++;
                        IA.Log("nameplate entered-blocked: " + (partyEnteredSettlement.StringId ?? "?")
                            + " hero=" + (h.StringId ?? "?") + " cls=" + IAClan.Classify(h));
                    }
                    return false;
                }
            }
            catch { }
            return true;
        }

        /// <summary>拦名板创建：应隐队伍直接跳过，米白旗根本不会生成。</summary>
        /// <summary>名板层专用判据（与字段层 ShouldHide 分开）：
        /// ① mod 造的队伍照旧隐藏；
        /// ② 停在城镇/城堡里的领主队伍隐藏——这是引擎 OnSettlementEntered 本该做的，
        ///    但读档时队伍已在城中、事件不重放，名板残留成满屏米白盾牌。
        /// ③ 行军中的原版领主队保留旗号（用户要求），玩家主队/军团恒显。</summary>
        private static bool ShouldHideNameplate(MobileParty mp)
        {
            if (mp == null) return false;
            if (mp == MobileParty.MainParty) return false;
            // 2026-12-13：近亲与伙伴（酒馆亲招）旗号恒显，任何兜底规则都不得误伤；
            // 批量宗室（Family 非近亲）按用户决策隐藏。
            try
            {
                Hero h = mp.LeaderHero;
                if (h != null)
                {
                    IAClan.MemberClass cls = IAClan.ClassifyCached(h);
                    if (cls == IAClan.MemberClass.Partner) return false;
                    if (cls == IAClan.MemberClass.Family && IAClan.IsNearKinOfPlayer(h)) return false;
                }
            }
            catch { }
            try { if (IAPatches.ShouldHide(mp)) return true; } catch { }
            try
            {
                bool lord = false, garrison = false, militia = false;
                try { lord = mp.IsLordParty; } catch { }
                try { garrison = mp.IsGarrison; } catch { }
                try { militia = mp.IsMilitia; } catch { }
                if (lord && !garrison && !militia && mp.CurrentSettlement != null) return true;
            }
            catch { }
            return false;
        }

        private static bool CreatePrefix(object __instance, MobileParty party)
        {
            try
            {
                if (party != null && ShouldHideNameplate(party)) return false;
            }
            catch { }
            return true;
        }

        /// <summary>清理初始化时已建出的名板（读档尾段 IsVisible 时序兜底）。</summary>
        private static void InitPostfix(object __instance)
        {
            CleanHidden(__instance, "init");
        }

        private static void UpdatePostfix(object __instance)
        {
            // 每 15 帧清一次：名板数通常几十~几百，15 帧一次开销可忽略。
            // 前 200 帧高频清理（读档初期名板陆续建出），之后转常规节流。
            if ((++_updateTick % 15) != 0) return;
            CleanHidden(__instance, _updateTick < 200 ? "early" : "tick");
        }

        private static int _cleanDumps;
        private static void CleanHidden(object vm, string why)
        {
            try
            {
                object plates = _platesProp.GetValue(vm, null);
                if (plates == null) return;
                var list = new System.Collections.Generic.List<object>();
                foreach (object p in (IEnumerable)plates) list.Add(p);
                int removed = 0, inTown = 0, onMap = 0;
                foreach (object p in list)
                {
                    try
                    {
                        MobileParty mp = _partyProp.GetValue(p, null) as MobileParty;
                        if (mp == null) continue;
                        bool sett = mp.CurrentSettlement != null;
                        if (sett) inTown++; else onMap++;
                        // 2026-12-13 运行时诊断：dump 每个名板身份与判据，定位满屏旗真身。
                        if (_cleanDumps < 80)
                        {
                            _cleanDumps++;
                            Hero dh = mp.LeaderHero;
                            IAClan.MemberClass dc = IAClan.MemberClass.Outsider;
                            try { if (dh != null) dc = IAClan.Classify(dh); } catch { }
                            IA.Log("plate dump: party=" + (mp.StringId ?? "?")
                                + " name=" + (dh != null && dh.Name != null ? dh.Name.ToString() : "?")
                                + " hero=" + (dh != null ? dh.StringId : "null")
                                + " cls=" + dc + " set=" + (sett ? (mp.CurrentSettlement.StringId ?? "?") : "-")
                                + " vis=" + mp.IsVisible + " hide=" + ShouldHideNameplate(mp));
                        }
                        if (ShouldHideNameplate(mp))
                        {
                            _remove.Invoke(vm, new object[] { p });
                            removed++;
                        }
                    }
                    catch { }
                }
                if (removed > 0)
                {
                    _totalCleaned += removed;
                    IA.Log("nameplate gate: removed " + removed + " (" + why + ") total=" + _totalCleaned
                        + " plates=" + list.Count + " inTown=" + inTown + " onMap=" + onMap);
                }
                else if (why == "tick" && _statLogged < 10)
                {
                    // 2026-12-13 诊断放宽到 10 次：确认是否多个 VM 实例、名板数是否动态变化。
                    _statLogged++;
                    IA.Log("nameplate gate: stat#" + _statLogged + " vm=" + vm.GetHashCode()
                        + " plates=" + list.Count + " inTown=" + inTown + " onMap=" + onMap);
                }
            }
            catch (Exception ex) { IA.Log("nameplate gate cleanup - " + ex.Message); }
        }
    }
}
