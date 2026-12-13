using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace ImperialAutocracy
{
    /// <summary>
    /// 引擎噪音屏蔽。
    /// 探针实证（125802）：引擎所有快讯统一走 TaleWorlds.Library.InformationManager.DisplayMessage(InformationMessage)；
    /// 并不存在 ShowQuickInformation / AddQuickInformation，旧补丁挂的是空方法，故一直无效。
    /// 地图名板已恢复原版显示（用户要求），名板闸门补丁整体拆除。
    /// 全部补丁 try 包裹，任一目标改名也只是少拦一类，绝不影响 mod 主体。
    /// </summary>
    internal static class IAPatches
    {
        private const string HarmonyId = "ImperialAutocracy.NoiseGate";
        private static Harmony _harmony;
        private static bool _applied;
        private static int _logged;
        private static int _muted;

        private static PropertyInfo _msgInfoProp;

        internal static void Apply()
        {
            if (_applied) return;
            IA.Safe("Patches.Apply", () =>
            {
                _harmonyTemp = new Harmony(HarmonyId);
                int n = 0;
                n += PatchDisplayMessage();
                n += PatchRelation();
                n += PatchVisibilityModel();
                // 2026-12-06 平反：12-05 曾因「读档卡死」摘除 setter 补丁，但日志实锤卡死
                // 真凶是 IAExpandLoad 的 NRE（8/8 卡死运行均先抛 ExpandLoad EX，与补丁开关
                // 无关；且 21:23 带本补丁的成功读档存在）。setter 是唯一能覆盖引擎
                // 入城/出城/战斗直接写回 true 的闸门，必须挂上。
                n += PatchVisibilitySetter();
                n += PatchSkillTravelGuards();
                n += PatchPregnancyCap();   // 2026-12-13 存档瘦身：宗室总闸时停玩家侧自然怀孕
                IATeleportGuard.Apply();   // 引擎传送队列护栏：防重复投递导致 HourlyTick 越界卡退
                _harmony = _harmonyTemp;   // 成功后再发布强引用，防 GC 反挂载
                _applied = true;
                IA.Log("noise gate patches=" + n + " (DisplayMessage/Relation/VisibilityModel/VisibilitySetter) + teleport guard");
            });
        }

        // ---------------- 快讯：InformationManager.DisplayMessage ----------------

        private static int PatchDisplayMessage()
        {
            int n = 0;
            try
            {
                Type t = Type.GetType("TaleWorlds.Library.InformationManager, TaleWorlds.Library", false);
                if (t == null) { IA.Log("noise gate: InformationManager not found"); return 0; }
                MethodInfo m = t.GetMethod("DisplayMessage", BindingFlags.Public | BindingFlags.Static,
                    null, new Type[] { Type.GetType("TaleWorlds.Library.InformationMessage, TaleWorlds.Library", false) ?? typeof(object) }, null);
                if (m == null)
                    foreach (MethodInfo mm in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                        if (mm.Name == "DisplayMessage" && mm.GetParameters().Length == 1) { m = mm; break; }
                if (m == null) { IA.Log("noise gate: DisplayMessage not found"); return 0; }

                Type msgType = m.GetParameters()[0].ParameterType;
                _msgInfoProp = msgType.GetProperty("Information", BindingFlags.Public | BindingFlags.Instance);
                if (_msgInfoProp == null) _msgInfoProp = msgType.GetProperty("Detail", BindingFlags.Public | BindingFlags.Instance);

                MethodInfo prefix = typeof(IAPatches).GetMethod("DisplayMessagePrefix", BindingFlags.Static | BindingFlags.NonPublic);
                _harmonyTemp.Patch(m, prefix: new HarmonyMethod(prefix));
                n++;
                IA.Log("noise gate: hooked " + t.Name + ".DisplayMessage(" + msgType.Name + ")");
            }
            catch (Exception ex) { IA.Log("noise gate: DisplayMessage patch failed - " + ex.Message); }
            return n;
        }

        // Apply 内先用临时 Harmony 完成所有补丁，全部成功后再赋给 _harmony。
        private static Harmony _harmonyTemp = new Harmony(HarmonyId);

        // ---------------- 帝党家臣部队：大地图不显示旗号 ----------------
        // 走过的弯路（两次被用户退回）：拦 MobileParty.IsVisible 的 getter。
        // 它只是 `return _isVisible;`，JIT 会把这种平凡 getter 内联进调用方，
        // 渲染路径（PartyBase.IsVisible→MobilePartyVisual.Tick）编译后压根不执行补丁，
        // 所以名单方案、id 前缀方案都"部署成功但毫无效果"。
        //
        // 正确入口是可见性模型：引擎每帧在 CampaignTickCacheDataStore.UpdateVisibilitiesBasedOnPoint
        // 里调 MapVisibilityModel.IsVisibilityPersistent / GetMobilePartyVisibilityAndInspectedState
        // 决定每支队伍的 IsVisible，然后才写回字段。这两个是虚方法，不会内联。
        //   · IsVisibilityPersistent → true：引擎从此跳过该队，不再每帧把字段置回可见；
        //   · GetMobilePartyVisibilityAndInspectedState → 强制 false：双保险（若有别的调用点）。
        // 再配合读档/建队/每小时三个时点直接落 IsVisible=false，字段与渲染就都稳了。
        // 只影响地图呈现，不影响队伍存在、编制、参战与调兵菜单。
        private static readonly HashSet<string> HiddenPartyHeroes = new HashSet<string>(StringComparer.Ordinal);
        private static int _lastHidden = -1;
        private static int _diagLeakLogged;
        private static int _frameHidden = -1;

        internal static void MarkHiddenParty(Hero h)
        {
            if (h == null) return;
            string id = h.StringId ?? "";
            if (id.Length > 0) HiddenPartyHeroes.Add(id);
        }

        internal static void ClearHiddenParties() { HiddenPartyHeroes.Clear(); _lastHidden = -1; }

        /// <summary>该队是否应在大地图上隐藏。
        /// 两类恒隐：① ia_cmd_* 御令部队；② CharacterObject_*_party_* 门客/进士/擢升将部曲。
        /// 只有亲自挂帅的军团主帅保留旗号；家臣名单作为其他路径建队的兜底。
        /// 注：② 是截图里剩下的百面米白旗真身——HeroCreator.CreateBasicHero 造出的英雄，
        /// StringId 落在 CharacterObject_* 上，引擎为其自动建队，旧规则只扫家族名册永远扫不到。</summary>
        internal static bool ShouldHide(MobileParty mp)
        {
            if (mp == null) return false;
            try
            {
                if (mp == MobileParty.MainParty) return false;   // 玩家自己恒显
                Hero h = mp.LeaderHero;

                // 2026-12-13 用户定则：按成员身份三分决定旗号——
                //   · 家族（血亲/姻亲）与伙伴（酒馆亲招）→ 显示旗帜；
                //   · 臣子（官员/进士/辅臣/门客及一切非亲非亲招者）→ 隐藏旗帜；
                //   敌国部队照常显示，找人打仗不受影响；三类均可挂帅，身份只影响旗号。
                if (h != null)
                {
                    IAClan.MemberClass cls = IAClan.ClassifyCached(h);   // 工单E：缓存版
                    // 2026-12-13 用户决策「只留近亲」：家族旗号只给引擎原生亲属，
                    // 批量生成的宗室（CharacterObject_*）按臣子隐藏。
                    if (cls == IAClan.MemberClass.Partner) return false;   // 酒馆亲招伙伴留旗
                    if (cls == IAClan.MemberClass.Family)
                        return !IAClan.IsNearKinOfPlayer(h);   // 近亲留旗，远宗隐藏
                    if (cls == IAClan.MemberClass.Minister) return true;   // 臣子旗号隐藏
                    // 2026-12-13 二次裁决（用户再报「满屏旗帜」）：本国领主（外臣/封臣）
                    // 一律藏旗——1950 队里 hidden 仅 279，余下 ~1600 面名板全是大夏本国
                    // 原生领主队。敌国/无国领主留旗，找人打仗不受影响。
                    if (cls == IAClan.MemberClass.Outsider)
                    {
                        try
                        {
                            Kingdom hk = h.Clan != null ? h.Clan.Kingdom : null;
                            Kingdom pk = Clan.PlayerClan != null ? Clan.PlayerClan.Kingdom : null;
                            // 本国或无国（被灭国/独立家族）领主一律藏旗；仅外国领主留旗。
                            if (pk == null || hk == null || hk == pk) return true;
                        }
                        catch { return true; }
                    }
                }

                // 2026-12-12 破案：满屏金旗真身是 mod 分封家族（ia_vassal_*）的领主队。
                // 无封地家族的旗帜在 IAClan.BuildBanner 里回退沿用玩家王国旗配色，
                // 视觉上与玩家同旗；但分封家族不在玩家王国编制内，MapFaction=家族自身，
                // 上一轮阵营判据（== PlayerClan/Kingdom）打不中。按家族身份一票否决。
                try
                {
                    Clan mfClan = mp.MapFaction as Clan;
                    if (mfClan != null && IAClan.IsVassalClan(mfClan)) return true;
                    if (h != null && h.Clan != null && IAClan.IsVassalClan(h.Clan)) return true;
                }
                catch { }

                string hid = h != null ? h.StringId : null;
                bool modHero = !string.IsNullOrEmpty(hid) &&
                    (hid.StartsWith("ia_", StringComparison.Ordinal) ||
                     hid.StartsWith("CharacterObject_", StringComparison.Ordinal));

                string sid = mp.StringId;
                // 队伍 id 可能被引擎 FindNextUniqueStringId 改写，所以不能只靠前缀；
                // 双判据：队伍 id 前缀 OR 首领英雄身份。覆盖 ia_cmd_/CharacterObject_
                // 家臣部曲、四裔 ia_lordp_*、以及任何 id 被改写但英雄仍是 mod 造的队伍。
                bool byId = !string.IsNullOrEmpty(sid) &&
                    (sid.StartsWith("ia_cmd_", StringComparison.Ordinal) ||
                     sid.StartsWith("ia_lordp_", StringComparison.Ordinal) ||
                     sid.StartsWith("CharacterObject_", StringComparison.Ordinal));
                bool byNameList = h != null && !string.IsNullOrEmpty(hid) && HiddenPartyHeroes.Contains(hid);
                if (byId || modHero || byNameList)
                {
                    // 只有玩家亲自挂帅的军团主帅保留旗号；其余（含军团成员）一律隐藏。
                    Army army = mp.Army;
                    if (army != null && army.LeaderParty == mp && h == Hero.MainHero) return false;
                    return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>把应隐队伍的实际 IsVisible 字段落成 false。
        /// 必须直接赋字段：getter 已被引擎内联语义干扰，不能拿来判断当前状态。</summary>
        internal static void EnforceHiddenParties(string why)
        {
            try
            {
                int total = 0, hidden = 0, visibleNotHidden = 0;
                var samples = new List<string>();
                foreach (MobileParty mp in MobileParty.All)
                {
                    total++;
                    // 2026-12-13 工单E：ShouldHide 每队只算一次（原版在187/202算两次，
                    // 每次都走 Classify→IsKinOfPlayer 亲属链遍历，1700+队×2 是纯浪费）。
                    bool hide = ShouldHide(mp);
                    // 2026-12-10 运行时诊断：满屏米白旗真身的唯一可靠证据。
                    // 记录「当前可见、但 ShouldHide 判为不需隐藏」的队伍样本——
                    // 名板 VM.Initialize 就是照 IsVisible 建旗的，这批就是屏幕上的旗。
                    bool vis = false;
                    try { vis = mp.IsVisible; } catch { }
                    if (vis && !hide && mp != MobileParty.MainParty)
                    {
                        visibleNotHidden++;
                        if (samples.Count < 20)
                        {
                            Hero h = mp.LeaderHero;
                            string clan = "-";
                            try { clan = h != null && h.Clan != null ? h.Clan.StringId : "-"; } catch { }
                            string mfid = "-";
                            try { mfid = mp.MapFaction != null ? mp.MapFaction.StringId : "null"; } catch { }
                            samples.Add((mp.StringId ?? "?") + "|hero=" + (h != null ? (h.StringId ?? "?") : "null")
                                + "|clan=" + clan + "|mf=" + mfid
                                + "|set=" + (mp.CurrentSettlement != null ? mp.CurrentSettlement.StringId : "-"));
                        }
                    }
                    if (!hide) continue;
                    hidden++;
                    try { mp.IsVisible = false; } catch { }
                }
                // frame 阶段若发现漏网（可见但不该可见）也记 2 次样本，防证据丢失。
                if ((why == "session" || why == "load" || why == "frame1")
                    || (visibleNotHidden > 0 && _diagLeakLogged < 2))
                {
                    if (why == "frame" && visibleNotHidden > 0) _diagLeakLogged++;
                    IA.Log("visibility diag: visibleNotHidden=" + visibleNotHidden + " samples=" + string.Join(" ; ", samples));
                }
                // 2026-12-12 铁证 dump：地图上 ~80 面金旗在每一层判据里都"看不见"，
                // 说明它们的数据源不在已罩住的路径里。进图第一帧把字段层真实可见的
                // 队伍全量列出（含首领中文名），与截图名字对账，一次定位真身。
                if (why == "frame1")
                {
                    int visTotal = 0;
                    var visSample = new List<string>();
                    foreach (MobileParty mp2 in MobileParty.All)
                    {
                        bool v = false; try { v = mp2.IsVisible; } catch { }
                        if (!v) continue;
                        visTotal++;
                        if (visSample.Count >= 40) continue;
                        Hero h2 = mp2.LeaderHero;
                        Clan cl = null; try { cl = h2 != null ? h2.Clan : mp2.ActualClan; } catch { }
                        IFaction mf = null; try { mf = mp2.MapFaction; } catch { }
                        visSample.Add((mp2.StringId ?? "?")
                            + "|" + (h2 != null && h2.Name != null ? h2.Name.ToString() : "-")
                            + "|hero=" + (h2 != null ? (h2.StringId ?? "?") : "null")
                            + "|clan=" + (cl != null ? (cl.StringId ?? "?") : "null")
                            + "|clanK=" + (cl != null && cl.Kingdom != null ? cl.Kingdom.StringId : "null")
                            + "|mf=" + (mf != null ? (mf.StringId ?? "?") : "null")
                            + "|lord=" + (mp2.IsLordParty ? "1" : "0")
                            + "|inSet=" + (mp2.CurrentSettlement != null ? "1" : "0"));
                    }
                    // 每行最多 8 条，避免单行过长被截断。
                    for (int i = 0; i < visSample.Count; i += 8)
                        IA.Log("frame1 vis[" + i + "/" + visTotal + "]: " + string.Join(" ; ",
                            visSample.GetRange(i, Math.Min(8, visSample.Count - i))));
                }
                if (why == "hourly" || why == "session" || why == "load")
                {
                    if (hidden != _lastHidden || why != "hourly")
                    {
                        IA.Log("visibility enforce(" + why + "): total=" + total + " hidden=" + hidden);
                        _lastHidden = hidden;
                    }
                }
                else
                {
                    // frame 兜底：只在隐蔽数变化时记一行，避免 32 帧一次刷屏。
                    if (hidden != _frameHidden)
                    {
                        IA.Log("visibility enforce(frame): hidden=" + hidden);
                        _frameHidden = hidden;
                    }
                }
            }
            catch (Exception ex) { IA.Log("visibility enforce failed - " + ex.Message); }
        }

        private static int PatchVisibilityModel()
        {
            int n = 0;
            try
            {
                // 必须打具体实现类（DefaultMapVisibilityModel），打抽象基类槽位会被 override 绕过。
                object model = Campaign.Current != null ? Campaign.Current.Models.MapVisibilityModel : null;
                Type t = model != null ? model.GetType() : typeof(TaleWorlds.CampaignSystem.GameComponents.DefaultMapVisibilityModel);
                MethodInfo persist = t.GetMethod("IsVisibilityPersistent", BindingFlags.Public | BindingFlags.Instance);
                MethodInfo state = t.GetMethod("GetMobilePartyVisibilityAndInspectedState", BindingFlags.Public | BindingFlags.Instance);
                MethodInfo persistPost = typeof(IAPatches).GetMethod("PersistPostfix", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo statePost = typeof(IAPatches).GetMethod("StatePostfix", BindingFlags.Static | BindingFlags.NonPublic);
                if (persist != null) { _harmonyTemp.Patch(persist, postfix: new HarmonyMethod(persistPost)); n++; }
                if (state != null) { _harmonyTemp.Patch(state, postfix: new HarmonyMethod(statePost)); n++; }
                IA.Log("visibility model: " + t.FullName + " persistent=" + (persist != null) + " state=" + (state != null));
            }
            catch (Exception ex) { IA.Log("visibility model patch failed - " + ex.Message); }
            return n;
        }

        /// <summary>可见性模型只负责「不让引擎每帧重算」，并不能挡住所有写回路径
        /// （入城/出城、战斗结束、军队编组都会直接写 IsVisible=true）。
        /// setter 有方法体、不会被 JIT 内联，是唯一能覆盖全部写回的闸门。</summary>
        private static int PatchVisibilitySetter()
        {
            int n = 0;
            try
            {
                PropertyInfo prop = typeof(MobileParty).GetProperty("IsVisible",
                    BindingFlags.Public | BindingFlags.Instance);
                MethodInfo setter = prop != null ? prop.GetSetMethod(true) : null;
                MethodInfo prefix = typeof(IAPatches).GetMethod("VisibilitySetPrefix",
                    BindingFlags.Static | BindingFlags.NonPublic);
                if (setter == null || prefix == null)
                {
                    IA.Log("visibility setter patch: target missing");
                    return 0;
                }
                _harmonyTemp.Patch(setter, prefix: new HarmonyMethod(prefix));
                n++;
                IA.Log("visibility setter: hooked MobileParty.IsVisible setter");
            }
            catch (Exception ex) { IA.Log("visibility setter patch failed - " + ex.Message); }
            return n;
        }

        private static void VisibilitySetPrefix(MobileParty __instance, object[] __args)
        {
            try
            {
                if (__args == null || __args.Length == 0) return;
                if (!(__args[0] is bool) || !(bool)__args[0]) return;
                if (ShouldHide(__instance)) __args[0] = false;
            }
            catch { }
        }

        private static void PersistPostfix(MobileParty mobileParty, ref bool __result)
        {
            if (__result) return;
            if (ShouldHide(mobileParty)) __result = true;
        }

        private static void StatePostfix(MobileParty mobileParty, ref bool isVisible, ref bool isInspected)
        {
            if (!isVisible) return;
            if (ShouldHide(mobileParty)) { isVisible = false; isInspected = false; }
        }

        // ---------------- 技能旅行加成护栏（2026-12-13 工单C 连带 P0 修复） ----------------
        // 引擎 OnTravelOnHorse/OnTravelOnFoot 直接解引用 hero.PartyBelongedTo.Speed，
        // 只在调用方守卫 LeaderHero!=null，不守卫 LeaderHero.PartyBelongedTo。
        // 解散闲置部队后英雄可能出现"有队无属"的孤儿窗口（主党名册/军团残留同理），
        // 首个 HourlyTickParty 就 NRE terminating（03:52:18 实锤）。prefix 守卫兜住。
        private static int PatchSkillTravelGuards()
        {
            int n = 0;
            try
            {
                Type t = Type.GetType(
                    "TaleWorlds.CampaignSystem.CharacterDevelopment.DefaultSkillLevelingManager, TaleWorlds.CampaignSystem", false);
                if (t == null) { IA.Log("skill guard: manager type not found"); return 0; }                MethodInfo prefix = typeof(IAPatches).GetMethod("SkillTravelPrefix",
                    BindingFlags.Static | BindingFlags.NonPublic);
                foreach (string name in new[] { "OnTravelOnHorse", "OnTravelOnFoot" })
                {
                    MethodInfo m = t.GetMethod(name, BindingFlags.Public | BindingFlags.Instance);
                    if (m == null) { IA.Log("skill guard: " + name + " not found"); continue; }
                    _harmonyTemp.Patch(m, prefix: new HarmonyMethod(prefix));
                    n++;
                    IA.Log("skill guard: hooked " + name);
                }
            }
            catch (Exception ex) { IA.Log("skill guard patch failed - " + ex.Message); }
            return n;
        }

        private static bool SkillTravelPrefix(Hero hero)
        {
            try { if (hero == null || hero.PartyBelongedTo == null) return false; }
            catch { return false; }
            return true;
        }

        // ---------------- 怀孕总闸（2026-12-13 存档瘦身裁决） ----------------
        // 后宫妃嫔是真实 Spouse（HaremSpouseFix），引擎 PregnancyCampaignBehavior 的
        // RefreshSpouseVisit 会按模型概率让她们自然受孕，绕过 mod 侧造人总闸。
        // patch 点：DefaultPregnancyModel.GetDailyChanceOfPregnancyForHero —— 仅当
        // ModHeroesCapped 且 hero 属玩家配偶/直系子女/玩家家族时返回 0，其他家族生育不受影响。
        private static int PatchPregnancyCap()
        {
            try
            {
                Type t = Type.GetType(
                    "TaleWorlds.CampaignSystem.GameComponents.DefaultPregnancyModel, TaleWorlds.CampaignSystem", false);
                if (t == null) { IA.Log("pregnancy cap: model type not found"); return 0; }
                MethodInfo m = t.GetMethod("GetDailyChanceOfPregnancyForHero", BindingFlags.Public | BindingFlags.Instance);
                if (m == null) { IA.Log("pregnancy cap: method not found"); return 0; }
                MethodInfo prefix = typeof(IAPatches).GetMethod("PregnancyCapPrefix", BindingFlags.Static | BindingFlags.NonPublic);
                _harmonyTemp.Patch(m, prefix: new HarmonyMethod(prefix));
                IA.Log("pregnancy cap: hooked GetDailyChanceOfPregnancyForHero");
                return 1;
            }
            catch (Exception ex) { IA.Log("pregnancy cap patch failed - " + ex.Message); return 0; }
        }

        private static bool PregnancyCapPrefix(Hero hero, ref float __result)
        {
            try
            {
                Hero p = IA.Player;
                if (p == null || hero == null) return true;
                if (!IAInstitutionBehavior.ModHeroesCapped("PregnancyModel")) return true;
                bool ours = hero.Spouse == p || hero.Father == p || hero.Mother == p ||
                            (hero.Clan != null && hero.Clan == p.Clan);
                if (!ours) return true;
                __result = 0f;
                return false;
            }
            catch { return true; }
        }

        /// <summary>返回 false 即吞掉这条快讯（关系增减、技能提升、进账等）。</summary>
        private static bool DisplayMessagePrefix(object message)
        {
            try
            {
                if (message == null) return true;
                string text = null;
                if (_msgInfoProp != null) text = _msgInfoProp.GetValue(message, null) as string;
                if (string.IsNullOrEmpty(text)) text = message.ToString();
                if (string.IsNullOrEmpty(text)) return true;

                if (_logged < 60)
                {
                    _logged++;
                    IA.Log("quickinfo#" + _logged + ": " + text);
                }
                // 旧版每吞一条快讯就写一行日志：一次读档可刷 300 行，几分钟滚坏一遍日志。
                // 只计数，每 200 条汇总一次。
                if (IsNoise(text)) { if (++_muted % 200 == 0) IA.Log("quickinfo muted: 累计 " + _muted + " 条已静默"); return false; }
            }
            catch { }
            return true;
        }

        /// <summary>只屏蔽与朝堂政事无关的引擎噪音；mod 自身的政务通知一律放行。</summary>
        internal static bool IsNoise(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;

            // 关系增减：「你与纳元直的关系+5，现为100。」
            if (s.IndexOf("的关系", StringComparison.Ordinal) >= 0 &&
                (s.IndexOf("现为", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("关系+", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("关系-", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("关系增加", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("关系下降", StringComparison.Ordinal) >= 0)) return true;
            if (s.IndexOf("relation", StringComparison.OrdinalIgnoreCase) >= 0 &&
                (s.IndexOf("now", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 s.IndexOf("increased", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 s.IndexOf("decreased", StringComparison.OrdinalIgnoreCase) >= 0)) return true;

            // 技能提升：「金吾营的治理技能+1，现为26。」
            if ((s.IndexOf("技能", StringComparison.Ordinal) >= 0 || s.IndexOf("熟练度", StringComparison.Ordinal) >= 0) &&
                (s.IndexOf("现为", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("+1", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("提升", StringComparison.Ordinal) >= 0 ||
                 s.IndexOf("增加", StringComparison.Ordinal) >= 0)) return true;
            if (s.IndexOf("skill", StringComparison.OrdinalIgnoreCase) >= 0 &&
                (s.IndexOf("now", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 s.IndexOf("increased", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 s.IndexOf("leveled up", StringComparison.OrdinalIgnoreCase) >= 0)) return true;

            // 进账：「你获得了4050第纳尔」
            if ((s.IndexOf("获得", StringComparison.Ordinal) >= 0 &&
                 (s.IndexOf("第纳尔", StringComparison.Ordinal) >= 0 || s.IndexOf("金币", StringComparison.Ordinal) >= 0)) ||
                (s.IndexOf("gained", StringComparison.OrdinalIgnoreCase) >= 0 &&
                 s.IndexOf("denar", StringComparison.OrdinalIgnoreCase) >= 0)) return true;

            // 部队遇袭：「吴利的部队被定西城附近的陈希哲的部队攻击了」
            if (s.IndexOf("的部队被", StringComparison.Ordinal) >= 0 && s.IndexOf("攻", StringComparison.Ordinal) >= 0) return true;
            if (s.IndexOf("部队遭到", StringComparison.Ordinal) >= 0 && s.IndexOf("攻", StringComparison.Ordinal) >= 0) return true;
            if (s.IndexOf("was attacked", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // ---------------- 关系变更（ChangeRelationAction） ----------------

        private static int PatchRelation()
        {
            int n = 0;
            Type t = null;
            try { t = Type.GetType("TaleWorlds.CampaignSystem.Actions.ChangeRelationAction, TaleWorlds.CampaignSystem", false); }
            catch { }
            if (t == null) return 0;
            MethodInfo prefix = typeof(IAPatches).GetMethod("RelationPrefix", BindingFlags.Static | BindingFlags.NonPublic);
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                // 引擎 125802 实签：(Hero, int, bool affectRelatives, bool showQuickNotification)
                if (m.Name != "ApplyPlayerRelation" || m.GetParameters().Length != 4) continue;
                try
                {
                    _harmonyTemp.Patch(m, prefix: new HarmonyMethod(prefix));
                    n++;
                    IA.Log("noise gate: hooked ChangeRelationAction.ApplyPlayerRelation(4 args)");
                }
                catch (Exception ex) { IA.Log("noise gate: relation patch failed - " + ex.Message); }
            }
            return n;
        }

        /// <summary>只关 showQuickNotification；affectRelatives 是引擎语义，不能动。</summary>
        private static void RelationPrefix(MethodBase __originalMethod, object[] __args)
        {
            try
            {
                if (__originalMethod == null || __args == null) return;
                ParameterInfo[] ps = __originalMethod.GetParameters();
                for (int i = 0; i < ps.Length && i < __args.Length; i++)
                {
                    if (ps[i].ParameterType != typeof(bool)) continue;
                    string nm = ps[i].Name ?? "";
                    if (nm.IndexOf("show", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        nm.IndexOf("notification", StringComparison.OrdinalIgnoreCase) >= 0)
                    { __args[i] = false; return; }
                }
                if (ps.Length >= 4) __args[3] = false;   // 末位即 showQuickNotification
            }
            catch { }
        }
    }
}
