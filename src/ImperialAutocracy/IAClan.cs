using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace ImperialAutocracy
{
    /// <summary>
    /// 藩国（自建家族）的创建与自愈。
    ///
    /// 这一段是本 Mod 最容易崩的地方，原因全部来自引擎内部约定，逐条记录如下：
    /// 1) <c>Clan.CreateClan</c> 只做了 StringId + AddClan，<b>族名 / 文化 / 旗帜 / 首府 / 等级全是空的</b>。
    ///    空族名会让任何界面在 <c>TextObject.ToString()</c> 上直接空引用；空旗帜会让
    ///    地图与家族界面绘制纹章时崩在原生层。
    /// 2) <c>Hero.Clan</c> 的 getter 是 <c>CompanionOf ?? _clan</c>。伙伴身份没解除时，
    ///    即使把 <c>h.Clan = 新族</c>，外面读到的仍然是玩家家族，于是「赐封」等于把地
    ///    赏给了自己，藩王本人也变成「玩家家族的族长」，家族界面一打开就崩。
    ///    所以必须先 <c>RemoveCompanionAction.ApplyByByTurningToLord</c>，再改家族。
    /// 3) 伙伴转领主还必须把 <c>Occupation</c> 改成 <c>Lord</c>，否则引擎把它当流浪者，
    ///    家族/队伍界面取占领信息时会空引用。
    /// 4) 封王之后本人要从玩家队伍的名册里移出，再由 <c>LordPartyComponent.CreateLordParty</c>
    ///    给他一支自己的部队——藩王无队，攻城与军令都无从谈起。
    /// 原版做这件事的完整流程在 <c>CompanionRolesCampaignBehavior.ClanNameSelectionIsDone</c>，
    /// 下面的实现就是照着它的 IL 一步步抄的。
    /// </summary>
    internal static class IAClan
    {
        internal const string VassalPrefix = "ia_vassal_";
        internal const string FlagVassal = "vassal";
        internal const string MetaClan = "vassalclan";

        /// <summary>藩王 → 藩地（Settlement.StringId）。藩王仍是本家族的人，藩地仍是本家族的封疆。</summary>
        internal const string MetaFief = "feoff";

        private static MethodInfo _tierSetter;

        // ------------------------------------------------------------------
        // 判定
        // ------------------------------------------------------------------

        internal static bool IsVassalClan(Clan c)
        {
            return c != null && c.StringId != null &&
                   c.StringId.StartsWith(VassalPrefix, StringComparison.Ordinal);
        }

        internal static Settlement FirstFief(Clan c)
        {
            if (c == null) return null;
            try
            {
                foreach (Settlement s in c.Settlements)
                    if (s != null && s.IsFortification) return s;
            }
            catch { }
            return null;
        }

        /// <summary>把「『学者』法里姆」这类名字收拾成可做族名的样子。</summary>
        internal static string CleanName(Hero h)
        {
            string n = "";
            try { n = h != null && h.Name != null ? h.Name.ToString() : ""; }
            catch { n = ""; }
            if (string.IsNullOrEmpty(n)) return "无名";
            n = n.Replace("「", "").Replace("」", "")
                 .Replace("“", "").Replace("”", "")
                 .Replace("\"", "").Replace("'", "")
                 .Trim();
            return n.Length == 0 ? "无名" : n;
        }

        internal static string DefaultClanName(Hero h)
        {
            return CleanName(h) + "家族";
        }

        // ------------------------------------------------------------------
        // 解除与玩家的绑定
        // ------------------------------------------------------------------

        /// <summary>
        /// 安全改族：先摘玩家伙伴契（若有），再赋值 Clan。
        /// Hero.Clan 的 getter 是 CompanionOf ?? _clan，
        /// 如果此人仍挂伙伴契，直接赋值 Clan 外部读到的族属不会变。
        /// 本方法在赋值前自动调用 DetachFromPlayer 兜底。
        ///
        /// 注：新建英雄/新生儿/刚死亡复活者通常没有伙伴契，直接赋值也是安全的，
        /// 但统一走此方法可以避免"未来某人加了 AddCompanionAction 之后 Clan getter 突然读错"。
        /// </summary>
        internal static void SafeChangeClan(Hero h, Clan target)
        {
            if (h == null || target == null) return;
            // 伙伴不入宗籍：家族只收家人亲戚。目标是玩家本家且此人仍是伙伴时，
            // 拒绝并入（不摘契、不改族），伙伴继续留在伙伴名册。
            if (IsCompanion(h) && IA.Player != null && target == IA.Player.Clan)
            {
                IA.Log("IAClan.SafeChangeClan: refuse companion " + CleanName(h) + " into player family");
                return;
            }
            try
            {
                // 若此人仍挂玩家伙伴契，先摘掉（防止 Clan getter 读到旧伙伴族）
                if (h.CompanionOf != null) DetachFromPlayer(h);
                // 再赋 Clan —— 引擎 setter 会更新 Clan.Heroes/Clan.Companions 集合
                MoveClan(h, target);
            }
            catch (Exception ex) { IA.LogException("IAClan.SafeChangeClan", ex); }
        }

        /// <summary>
        /// 成婚入宗：配偶虽是伙伴，也先解契再正式入族。
        /// 这是「伙伴不入宗」规则唯一的例外——成婚即算亲戚。
        /// </summary>
        internal static void JoinFamilyByMarriage(Hero h)
        {
            Hero p = IA.Player;
            if (h == null || p == null || p.Clan == null) return;
            try { if (h.CompanionOf != null) DetachFromPlayer(h); } catch { }
            MoveClan(h, p.Clan);
            // 2026-12-13：成婚即姻亲，从臣子/伙伴身份升为家族，旗帜随之显示。
            IA.SetFlag(h, MetaChenzi, false);
            IA.SetFlag(h, MetaRecruited, false);
            InvalidateClassify();
        }

        /// <summary>
        /// 把某人彻底从玩家身边摘出去：解伙伴身份、退玩家队伍、卸领地总管。
        /// 必须在改 <c>Hero.Clan</c> 之前调用（见类注释第 2 条）。
        /// </summary>
        internal static void DetachFromPlayer(Hero h)
        {
            if (h == null) return;

            try
            {
                if (h.CompanionOf != null)
                {
                    // detail = 3：只解伙伴身份、不动队伍；队伍由下面我们自己清。
                    RemoveCompanionAction.ApplyByByTurningToLord(h.CompanionOf, h);
                    IA.Log("IAClan: companion bond cleared for " + CleanName(h));
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.Detach.companion", ex); }

            try
            {
                if (h.CompanionOf != null) h.CompanionOf = null;   // 兜底
            }
            catch (Exception ex) { IA.LogException("IAClan.Detach.companionForce", ex); }

            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main != null && main.MemberRoster != null && h.PartyBelongedTo == main)
                {
                    main.MemberRoster.AddToCounts(h.CharacterObject, -1, false, 0, 0, true, -1);
                    SetPartyOf(h, null);   // 名册与英雄引用必须同清，否则引擎结算踩空
                    IA.Log("IAClan: " + CleanName(h) + " removed from player's roster");
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.Detach.roster", ex); }

            try
            {
                if (h.GovernorOf != null) ChangeGovernorAction.RemoveGovernorOf(h);
            }
            catch (Exception ex) { IA.LogException("IAClan.Detach.governor", ex); }

            try
            {
                if (h.PartyBelongedToAsPrisoner != null) EndCaptivityAction.ApplyByEscape(h, null, true);
            }
            catch (Exception ex) { IA.LogException("IAClan.Detach.prison", ex); }
        }

        // ------------------------------------------------------------------
        // 宗藩：同族封藩（藩王不离宗，封疆仍隶本家）
        // ------------------------------------------------------------------

        /// <summary>
        /// 安全改宗族。引擎的 Clan.Heroes 是缓存表（_heroesCache 等），
        /// 直接 h.Clan = c 不会同步新旧两家的缓存，旧族仍枚举到此人、新族查不到，
        /// 于是日结把同一人算两遍。这里改完宗族后调用引擎自己的增删回调刷新缓存。
        /// </summary>
        internal static void MoveClan(Hero h, Clan c)
        {
            if (h == null || c == null || h.Clan == c) return;
            Clan from = h.Clan;
            try { h.Clan = c; }
            catch (Exception ex) { IA.LogException("IAClan.MoveClan.set", ex); return; }
            try { CallClanCache(from, "OnHeroRemoved", h); } catch { }
            try { CallClanCache(c, "OnHeroAdded", h); } catch { }
        }

        private static void CallClanCache(Clan c, string method, Hero h)
        {
            if (c == null || h == null) return;
            MethodInfo m = typeof(Clan).GetMethod(method,
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (m != null) m.Invoke(c, new object[] { h });
        }

        /// <summary>
        /// 是否为伙伴（含游荡伙伴）。引擎 Hero.Clan 的 getter 是 CompanionOf ?? _clan，
        /// 伙伴会被「看起来」属于本家，所以宗籍判断必须先排除伙伴：
        /// 家族只装家人亲戚，伙伴是伙伴。
        /// </summary>
        internal static bool IsCompanion(Hero h)
        {
            if (h == null) return false;
            try { return h.CompanionOf != null; } catch { return false; }
        }

        internal static bool InFamily(Hero h)
        {
            Hero p = IA.Player;
            return h != null && p != null && p.Clan != null && !IsCompanion(h) && h.Clan == p.Clan;
        }

        // ==================================================================
        // 2026-12-13 成员三分：家族（血亲/姻亲）/ 伙伴（酒馆亲招）/ 臣子（其余全部）
        // 用户规则：
        //   · 家族 = 与玩家有血缘或姻亲关系的成员 —— 显示旗帜；
        //   · 伙伴 = 玩家亲自去酒馆招募的人 —— 显示旗帜；
        //   · 臣子 = 其余一切成员（含后续招的官员/进士/辅臣/门客）—— 隐藏旗帜；
        //   三类都可挂帅出征（身份不影响领兵，只影响旗号显示与界面归类）。
        // 元数据键：chenzi=1（臣子）；recruited=1（酒馆亲招的伙伴）。
        // ==================================================================
        internal const string MetaChenzi = "chenzi";
        internal const string MetaRecruited = "recruited";

        /// <summary>与玩家有血缘或姻亲关系（含玩家本人不计）。血亲向上追两代、向下追两代，
        /// 配偶及配偶的血亲算姻亲。只按 Hero 关系链，不看族属，故过继/改族也算亲。</summary>
        internal static bool IsKinOfPlayer(Hero h)
        {
            Hero p = IA.Player;
            if (h == null || p == null || h == p) return false;
            try
            {
                if (h.Spouse == p || p.Spouse == h) return true;
                // 直系与旁系血亲：父母、子女、兄弟姐妹、祖父母、孙辈
                if (h.Father == p || h.Mother == p) return true;
                if (p.Father == h || p.Mother == h) return true;
                foreach (Hero c in p.Children) if (c != null && (c == h || c.Father == h || c.Mother == h)) return true;
                foreach (Hero c in h.Children) if (c != null && (c == p || c.Father == p || c.Mother == p)) return true;
                Hero pf = p.Father, pm = p.Mother, hf = h.Father, hm = h.Mother;
                if (pf != null && (pf == hf || pf == hm)) return true;
                if (pm != null && (pm == hf || pm == hm)) return true;
                // 姻亲：配偶的父母/兄弟姐妹
                Hero sp = p.Spouse;
                if (sp != null)
                {
                    if (sp.Father == h || sp.Mother == h) return true;
                    foreach (Hero c in sp.Children) if (c != null && c != p && (c == h || c.Father == h || c.Mother == h)) return true;
                }
                Hero hs = h.Spouse;
                if (hs != null && (hs.Father == p || hs.Mother == p)) return true;
            }
            catch { }
            return false;
        }

        /// <summary>成员身份三分判定。</summary>
        internal enum MemberClass { Family, Partner, Minister, Outsider }

        /// <summary>
        /// 2026-12-13 用户决策「只留近亲」：家族旗号只保留引擎原生亲属
        /// （父母/兄弟姐妹/配偶/自然生育子女，id 为 lord_*），mod 批量生成的
        /// 子女/宗室（CharacterObject_*，ForceChild/后宫批量造人，家族 408 人的来源）
        /// 一律按臣子处理——旗号隐藏，可挂帅、可任职、可入族籍不变。
        /// </summary>
        internal static bool IsNearKinOfPlayer(Hero h)
        {
            try
            {
                string id = h != null ? h.StringId : null;
                if (string.IsNullOrEmpty(id) || id.StartsWith("CharacterObject_", StringComparison.Ordinal))
                    return false;   // 批量生成的宗室不算近亲
            }
            catch { return false; }
            return IsKinOfPlayer(h);
        }
        internal static MemberClass Classify(Hero h)
        {
            Hero p = IA.Player;
            if (h == null || p == null || h == p) return MemberClass.Outsider;
            if (IsKinOfPlayer(h)) return MemberClass.Family;
            // 只看玩家名册内的人（家族成员或伙伴），其余外部领主不参与三分。
            bool inClan = false;
            try { inClan = h.Clan == p.Clan; } catch { }
            bool companion = IsCompanion(h);
            if (!inClan && !companion) return MemberClass.Outsider;
            // 显式臣子标记优先（后续招的官员已打标）。
            if (IA.HasFlag(h, MetaChenzi)) return MemberClass.Minister;
            // 酒馆亲招的伙伴：显式标记；或对存量无标记者，按「非血亲的流浪者伙伴」兜底。
            if (IA.HasFlag(h, MetaRecruited)) return MemberClass.Partner;
            return MemberClass.Minister;
        }

        internal static bool IsChenzi(Hero h) { return Classify(h) == MemberClass.Minister; }

        // ---------------- 工单E：Classify 结果缓存 ----------------
        // 热路径（每30tick全表扫描、名板populate）每英雄要跑多次 Classify，
        // 每次都遍历亲属链。身份只在打标/联姻/迁族时变，用「版本号+键校验」缓存：
        // 任何打标/婚姻操作 bump 版本；族属或伙伴状态变化由键校验自动失效。
        private sealed class ClsEntry { public long Ver; public string Key; public MemberClass Cls; }
        private static long _clsVer;
        private static readonly Dictionary<Hero, ClsEntry> _clsCache = new Dictionary<Hero, ClsEntry>();
        /// <summary>身份标记/婚姻变动后调用，使全部缓存失效。</summary>
        internal static void InvalidateClassify() { _clsVer++; _clsCache.Clear(); }
        private static string ClsKey(Hero h)
        {
            string c = null; bool comp = false;
            try { c = h.Clan != null ? h.Clan.StringId : null; } catch { }
            try { comp = IsCompanion(h); } catch { }
            return (c ?? "-") + "|" + (comp ? "1" : "0");
        }
        /// <summary>Classify 的缓存版，供每帧/高频路径使用（结果与 Classify 完全一致）。</summary>
        internal static MemberClass ClassifyCached(Hero h)
        {
            if (h == null) return MemberClass.Outsider;
            try
            {
                string ck = ClsKey(h);
                if (_clsCache.TryGetValue(h, out var e) && e.Ver == _clsVer && e.Key == ck)
                    return e.Cls;
                MemberClass cls = Classify(h);
                _clsCache[h] = new ClsEntry { Ver = _clsVer, Key = ck, Cls = cls };
                return cls;
            }
            catch { return Classify(h); }
        }

        /// <summary>存量迁移：把玩家名册里非血亲、非酒馆亲招的成员一律打成臣子。
        /// 幂等，每次读档/每日自愈都可跑。返回新划入臣子的人数。</summary>
        internal static int MigrateToChenzi()
        {
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return 0;
            int n = 0;
            var seen = new System.Collections.Generic.HashSet<Hero>();
            try
            {
                foreach (Hero h in p.Clan.Heroes)
                    if (h != null && h != p && seen.Add(h) && Classify(h) == MemberClass.Minister
                        && !IA.HasFlag(h, MetaChenzi)) { IA.SetFlag(h, MetaChenzi, true); n++; }
            }
            catch { }
            try
            {
                foreach (Hero h in p.Clan.Companions)
                    if (h != null && h != p && seen.Add(h) && Classify(h) == MemberClass.Minister
                        && !IA.HasFlag(h, MetaChenzi)) { IA.SetFlag(h, MetaChenzi, true); n++; }
            }
            catch { }
            if (n > 0) { InvalidateClassify(); IA.Log("IAClan: migrated " + n + " members to chenzi (minister) class"); }
            return n;
        }

        /// <summary>标记为酒馆亲自招募的伙伴（仅 RecruitWanderer 调用）。会清掉臣子标记。</summary>
        internal static void MarkRecruitedPartner(Hero h)
        {
            if (h == null) return;
            IA.SetFlag(h, MetaRecruited, true);
            IA.SetFlag(h, MetaChenzi, false);
            InvalidateClassify();
        }

        /// <summary>标记为臣子（官员/进士/辅臣/门客招募处调用）。</summary>
        internal static void MarkChenzi(Hero h)
        {
            if (h == null) return;
            IA.SetFlag(h, MetaChenzi, true);
            IA.SetFlag(h, MetaRecruited, false);
            InvalidateClassify();
        }

        /// <summary>
        /// 此人能否归入本家宗籍：本家子弟、在野之人、或只剩一丁可夺宗的小族之长。
        /// 族中尚有多人的别家领主夺不过来，界面就不该把他列进候选。
        /// </summary>
        internal static bool CanJoinFamily(Hero h, Hero p = null)
        {
            if (p == null) p = IA.Player;
            if (h == null || p == null || p.Clan == null) return false;
            // 伙伴不入宗籍：家族只收家人亲戚，伙伴另有伙伴名册。
            if (IsCompanion(h)) return false;
            if (h.Clan == p.Clan) return true;
            if (h.Clan == null) return true;
            // 外臣一律可封：册封时其全族归宗，不拆家、不弃人。
            return h.Clan.Kingdom == null || h.Clan.Kingdom == p.Clan.Kingdom;
        }

        internal static Settlement FindSettlement(string sid)
        {
            if (string.IsNullOrEmpty(sid)) return null;
            try
            {
                foreach (Settlement s in Settlement.All)
                    if (s != null && s.StringId == sid) return s;
            }
            catch { }
            return null;
        }

        /// <summary>此人所镇之藩地。</summary>
        internal static Settlement FeoffOf(Hero h)
        {
            if (h == null) return null;
            return FindSettlement(IA.GetMeta(h, MetaFief));
        }

        /// <summary>某地是谁的藩镇（无则 null）。</summary>
        internal static Hero LordOfFief(Settlement s)
        {
            if (s == null) return null;
            foreach (Hero h in FeoffLords())
                if (IA.GetMeta(h, MetaFief) == s.StringId) return h;
            return null;
        }

        /// <summary>本家所有出镇在外的藩王（仍有藩地、仍在世）。</summary>
        internal static List<Hero> FeoffLords()
        {
            var list = new List<Hero>();
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return list;
            try
            {
                foreach (Hero h in p.Clan.Heroes)
                {
                    if (h == null || h == p || IsCompanion(h) || !IA.IsAliveAndActive(h)) continue;
                    if (string.IsNullOrEmpty(IA.GetMeta(h, MetaFief))) continue;
                    list.Add(h);
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.FeoffLords", ex); }
            list.Sort((a, b) =>
            {
                int c = string.CompareOrdinal(IA.GetMeta(a, MetaFief), IA.GetMeta(b, MetaFief));
                return c != 0 ? c : string.CompareOrdinal(a.StringId ?? "", b.StringId ?? "");
            });
            return list;
        }

        /// <summary>一族之中仍在世的成年成员数（用于判断能否夺其宗）。</summary>
        internal static int AdultCount(Clan c)
        {
            int n = 0;
            if (c == null) return 0;
            try
            {
                foreach (Hero h in c.Heroes)
                    if (h != null && !IsCompanion(h) && IA.IsAliveAndActive(h) && h.Age >= 18f && !h.IsDisabled) n++;
            }
            catch { }
            return n;
        }

        // 引擎死亡标记的反射句柄（DeathMark 为 private setter 自动属性）
        private static readonly System.Reflection.PropertyInfo DeathMarkPi = typeof(Hero).GetProperty("DeathMark",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        private static readonly System.Reflection.PropertyInfo DeathMarkKillerPi = typeof(Hero).GetProperty("DeathMarkKillerHero",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        /// <summary>PartyBelongedTo 的 setter 在 C# 层是 private，反射取之；内部簿记齐全，名册需另同步。</summary>
        private static readonly MethodInfo _partySetter = typeof(Hero).GetProperty("PartyBelongedTo",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)?.GetSetMethod(true);

        private static void SetPartyOf(Hero h, MobileParty mp)
        {
            if (h == null || _partySetter == null) return;
            try { _partySetter.Invoke(h, new object[] { mp }); }
            catch (Exception ex) { IA.LogException("IAClan.SetPartyOf " + CleanName(h), ex); }
        }

        // ------------------------------------------------------------------
        // 亡者复活后的字段自愈（OnDeath 置空的全部六项）。
        //
        // 引擎 Hero.OnDeath 会把以下字段全部置 null（经 IL 逐条核实）：
        //   _heroSkills            PropertyOwner<SkillObject>
        //   _heroPerks             PropertyOwner<PerkObject>
        //   _heroTraits            PropertyOwner<TraitObject>
        //   _characterAttributes   PropertyOwner<CharacterAttribute>
        //   _heroDeveloper         HeroDeveloper（构造函数非公开）
        //   VolunteerTypes         CharacterObject[6]（公开字段）
        //
        // 读取侧的 GetSkillValue/GetPerkValue/GetTraitLevel 有 null 保护（返回 0），
        // 但写入侧没有：
        //   - HeroDeveloper 升技能 → Hero.SetSkillValue → _heroSkills.SetPropertyValue（无保护）；
        //   - 复活者带队进城募兵 → DefaultSkillLevelingManager.OnTroopRecruited
        //     → hero.HeroDeveloper.AddSkillXp（无保护）。
        // 因此复活（ChangeState(Active)）后必须按 Hero..ctor 的原样全部重建，缺一即崩。
        // ------------------------------------------------------------------
        private static readonly FieldInfo _heroSkillsFi = typeof(Hero).GetField("_heroSkills",
            BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo _heroPerksFi = typeof(Hero).GetField("_heroPerks",
            BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo _heroTraitsFi = typeof(Hero).GetField("_heroTraits",
            BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo _characterAttributesFi = typeof(Hero).GetField("_characterAttributes",
            BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo _heroDeveloperFi = typeof(Hero).GetField("_heroDeveloper",
            BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo _volunteerTypesFi = typeof(Hero).GetField("VolunteerTypes",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly Type _heroDeveloperType =
            Type.GetType("TaleWorlds.CampaignSystem.CharacterDevelopment.HeroDeveloper, TaleWorlds.CampaignSystem");
        private static readonly ConstructorInfo _heroDeveloperCtor = _heroDeveloperType?
            .GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                null, new[] { typeof(Hero) }, null);
        // 注意（2026-11-30 实测纠正）：OnDeath 确实把三套装备 backing field 置 null，
        // 但 get_BattleEquipment/CivilianEquipment/StealthEquipment 均有引擎 fallback
        // （DeadBattleEquipment / DeadCivilianEquipment / DefaultStealthEquipment），不会 NRE。
        // 且 normal storage 里绝大多数英雄的装备 backing field 本就是 null（由 template 动态取），
        // 10:30 实测对 1532 人调 ResetEquipments 造成大量 NRE 且丢失定制装备——已撤销，不再碰装备。

        /// <summary>按 Hero..ctor 原样重建 OnDeath 置空的字段；只补缺的，不动健在的。返回是否补过。</summary>
        private static bool RestoreDeathFields(Hero h)
        {
            if (h == null || _heroDeveloperCtor == null) return false;
            bool fixedAny = false;
            try
            {
                void Ensure(FieldInfo fi, Func<object> make, string label)
                {
                    if (fi == null) return;
                    try
                    {
                        if (fi.GetValue(h) != null) return;
                        object v = make();
                        if (v == null) return;
                        fi.SetValue(h, v);
                        IA.Log("IAClan: restored Hero." + label + " for " + CleanName(h));
                        fixedAny = true;
                    }
                    catch (Exception ex) { IA.LogException("IAClan.RestoreDeathFields." + label + " " + CleanName(h), ex); }
                }
                Ensure(_heroSkillsFi, () => Activator.CreateInstance(typeof(PropertyOwner<SkillObject>)), "skills");
                Ensure(_heroPerksFi, () => Activator.CreateInstance(typeof(PropertyOwner<TaleWorlds.CampaignSystem.CharacterDevelopment.PerkObject>)), "perks");
                Ensure(_heroTraitsFi, () => Activator.CreateInstance(typeof(PropertyOwner<TaleWorlds.CampaignSystem.CharacterDevelopment.TraitObject>)), "traits");
                Ensure(_characterAttributesFi, () => Activator.CreateInstance(typeof(PropertyOwner<CharacterAttribute>)), "attributes");
                Ensure(_heroDeveloperFi, () => _heroDeveloperCtor.Invoke(new object[] { h }), "developer");
                Ensure(_volunteerTypesFi, () => new CharacterObject[6], "volunteers");
            }
            catch (Exception ex) { IA.LogException("IAClan.RestoreDeathFields " + CleanName(h), ex); }
            return fixedAny;
        }

        /// <summary>全图扫描：带队主将（含生死状态不明者）+ 全体在世领主，缺亡者字段的逐一重建。</summary>
        internal static int HealHeroDevelopers()
        {
            int n = 0;
            try
            {
                var seen = new HashSet<Hero>();
                foreach (MobileParty mp in MobileParty.All)
                {
                    Hero lead = null;
                    try { lead = mp == null ? null : mp.LeaderHero; } catch { }
                    if (lead == null || !seen.Add(lead)) continue;
                    if (RestoreDeathFields(lead)) n++;
                }
                // 家族在世成员也扫一遍：复活者暂未带队同样要补，防其后受兵立军。
                try
                {
                    foreach (Hero h in Hero.AllAliveHeroes)
                        if (h != null && seen.Add(h) && RestoreDeathFields(h)) n++;
                }
                catch (Exception ex) { IA.LogException("IAClan.HealDev.alive", ex); }
            }
            catch (Exception ex) { IA.LogException("IAClan.HealHeroDevelopers", ex); }
            return n;
        }

        // ------------------------------------------------------------------
        // 伙伴契约（CompanionOf）静默清理。
        //
        // 引擎的 AddCompanionAction/RemoveCompanionAction 会派发 OnCompanionRemoved，
        // 其中 SandBox.CompanionDismissCampaignBehavior 在读取过期会话 Agent 时有原生 NRE：
        // 一旦它抛出，派发中断，排在它后面的 Clan.OnCompanionRemoved
        // （负责 _companionsCache.Remove + OnHeroRemoved）就被跳过——
        // 英雄从此残留在家族的 _companionsCache 脏缓存里，「家族」界面一开就崩。
        // 因此本 Mod 一律不走这两个动作，改用反射静默清引用，不派发任何事件。
        // ------------------------------------------------------------------
        private static readonly System.Reflection.FieldInfo _companionsCacheFi = typeof(Clan).GetField("_companionsCache",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        private static readonly System.Reflection.MethodInfo _companionOfSetter =
            typeof(Hero).GetProperty("CompanionOf",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)?.GetSetMethod(true);

        /// <summary>静默摘除伙伴契约：清 Hero.CompanionOf 并同步从族缓存移除，不触发引擎事件。</summary>
        private static void ClearCompanionOf(Hero h)
        {
            if (h == null) return;
            try
            {
                Clan co = h.CompanionOf;
                if (co == null) return;
                if (_companionOfSetter != null) _companionOfSetter.Invoke(h, new object[] { null });
                if (_companionsCacheFi != null && co != null)
                {
                    var cache = _companionsCacheFi.GetValue(co) as System.Collections.IList;
                    if (cache != null) cache.Remove(h);
                }
                IA.Log("IAClan: companion bond of " + CleanName(h) + " silently cleared (no engine events).");
            }
            catch (Exception ex) { IA.LogException("IAClan.ClearCompanionOf " + CleanName(h), ex); }
        }

        /// <summary>
        /// 伙伴缓存自愈：
        ///   a) 全图各族 _companionsCache 里 CompanionOf 不指向本族的残留项清除
        ///      （旧版召回打断引擎簿记留下的脏条目，会让「家族」界面崩溃）；
        ///   b) 皇族成员（玩家儿女）一律摘除伙伴契约——宗室亲王不当游荡伙伴。
        /// 返回清理条数。
        /// </summary>
        private static int HealCompanionCaches(Hero p)
        {
            int fixedC = 0;
            try
            {
                if (_companionsCacheFi == null) return 0;
                foreach (Clan c in Clan.All)
                {
                    if (c == null) continue;
                    var cache = _companionsCacheFi.GetValue(c) as System.Collections.IEnumerable;
                    if (cache == null) continue;
                    var snapshot = new List<Hero>();
                    foreach (Hero h in cache) if (h != null) snapshot.Add(h);
                    foreach (Hero h in snapshot)
                    {
                        Clan co = null;
                        try { co = h.CompanionOf; } catch { }
                        if (co != c)
                        {
                            var cacheList = _companionsCacheFi.GetValue(c) as System.Collections.IList;
                            if (cacheList != null && cacheList.Contains(h))
                            {
                                cacheList.Remove(h);
                                fixedC++;
                                IA.Log("IAClan: stale companion cache entry removed — " + CleanName(h) + " not a companion of " + (c.Name != null ? c.Name.ToString() : c.StringId));
                            }
                        }
                    }
                }
                // 皇族成员摘契（宗室不是游荡伙伴）。正常招募的流浪者（Occupation.Wanderer）
                // 是玩家的正经伙伴，保留契约不动。
                if (p != null && p.Clan != null)
                {
                    var seen = new HashSet<Hero>();
                    var members = new List<Hero>();
                    try { foreach (Hero k in p.Children) if (k != null && seen.Add(k)) members.Add(k); } catch { }
                    try { foreach (Hero h in p.Clan.Heroes) if (h != null && seen.Add(h)) members.Add(h); } catch { }
                    foreach (Hero h in members)
                    {
                        try
                        {
                            if (h == p || h.CompanionOf == null) continue;
                            // 只给真正的血亲/配偶摘契（防止皇族被当成游荡伙伴）。
                            // 伙伴与门客的契约必须保留：旧版这里按 Clan.Heroes 全量摘契，
                            // 等于把伙伴、进士、门客统统并进了家族。
                            bool blood = false;
                            try { blood = h.Father == p || h.Mother == p || h.Spouse == p; } catch { }
                            if (!blood) continue;
                            ClearCompanionOf(h);
                            fixedC++;
                        }
                        catch (Exception ex) { IA.LogException("IAClan.HealCompanion.family " + CleanName(h), ex); }
                    }
                }
                // 无族领主自愈：旧版册封把流浪者摘成无族之人（Clan=null 但挂着藩镇标记）。
                // 无族领主会让引擎传送/结算/界面一路空引用。凡有藩镇或藩王标记者，一律收回归宗。
                try
                {
                    foreach (Hero h in Hero.AllAliveHeroes)
                    {
                        if (h == null || !h.IsAlive) continue;
                        Clan hc = null;
                        try { hc = h.Clan; } catch { }
                        if (hc != null) continue;
                        bool wasVassal = false;
                        try { wasVassal = !string.IsNullOrEmpty(IA.GetMeta(h, MetaFief)) || IA.HasFlag(h, FlagVassal); } catch { }
                        if (!wasVassal) continue;
                        try
                        {
                            if (h.Occupation != Occupation.Lord) h.SetNewOccupation(Occupation.Lord);
                            MoveClan(h, p.Clan);
                            fixedC++;
                            IA.Log("IAClan: clanless lord " + CleanName(h) + " re-adopted into family.");
                        }
                        catch (Exception ex) { IA.LogException("IAClan.HealClanless " + CleanName(h), ex); }
                    }
                }
                catch (Exception ex) { IA.LogException("IAClan.HealClanless", ex); }
            }
            catch (Exception ex) { IA.LogException("IAClan.HealCompanionCaches", ex); }
            return fixedC;
        }

        // 静态初始化器里任何异常都会升级成 TypeInitializationException、令整个 IAClan 不可用，
        // 必须吞掉；拿不到零值只意味着清标记功能降级，不影响其它自愈。
        private static readonly object DeathMarkNone = MakeDeathMarkNone();
        private static object MakeDeathMarkNone()
        {
            try
            {
                if (DeathMarkPi != null && DeathMarkPi.PropertyType != null && DeathMarkPi.PropertyType.IsEnum)
                    return Enum.ToObject(DeathMarkPi.PropertyType, 0);
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 清除引擎死亡标记：死亡是「先 AddDeathMark、每日结算再处死」的两段式流程，
        /// 复活者若不清此标记，会被引擎反复判死（表现为「无疾而终」）。
        /// </summary>
        private static void ClearDeathMark(Hero h)
        {
            if (h == null) return;
            try
            {
                if (DeathMarkPi != null && DeathMarkNone != null)
                {
                    object cur = DeathMarkPi.GetValue(h, null);
                    if (cur != null && Convert.ToInt32(cur) != 0)
                    {
                        DeathMarkPi.SetValue(h, DeathMarkNone, null);
                        IA.Log("IAClan: death mark cleared for " + CleanName(h));
                    }
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.ClearDeathMark " + CleanName(h), ex); }
            try
            {
                if (DeathMarkKillerPi != null && DeathMarkKillerPi.GetValue(h, null) != null)
                    DeathMarkKillerPi.SetValue(h, null, null);
            }
            catch { }
        }

        /// <summary>
        /// 把旧族（多为历史上误建的独立藩国）<b>全族</b>并入本家：所有在世成员——
        /// 包括未成年子女、在押被俘者——一律归宗，绝不留人在旧族里；地归家，空族销毁。
        /// 引擎的 DestroyClanAction 会把族中在世成员全部杀死，故销毁前必须确认族中已无活口。
        /// </summary>
        private static void AbsorbClan(Clan old, Hero p)
        {
            if (old == null || p == null || p.Clan == null || old == p.Clan) return;

            var members = new List<Hero>();
            try { foreach (Hero h in old.Heroes) if (h != null && h.IsAlive) members.Add(h); }
            catch { }

            var fiefs = new List<Settlement>();
            try { foreach (Settlement s in old.Settlements) if (s != null) fiefs.Add(s); }
            catch { }

            foreach (Hero h in members)
            {
                try
                {
                    DetachFromPlayer(h);
                    if (h.Occupation != Occupation.Lord) h.SetNewOccupation(Occupation.Lord);
                    MoveClan(h, p.Clan);
                    // 他的队伍原来挂在旧藩国名下，旧族即将销毁：务必先改归属，
                    // 否则读档时这支队会指向一个已不存在的家族（领主 tick 取空族长即崩）。
                    try
                    {
                        MobileParty mp = h.PartyBelongedTo;
                        if (mp != null && mp.ActualClan != p.Clan) mp.ActualClan = p.Clan;
                    }
                    catch (Exception ex) { IA.LogException("IAClan.Absorb.party " + CleanName(h), ex); }
                    if (string.IsNullOrEmpty(IA.GetMeta(h, MetaFief)) && fiefs.Count > 0)
                        IA.SetMeta(h, MetaFief, fiefs[0].StringId);
                    IA.SetFlag(h, FlagVassal, true);
                    IA.SetMeta(h, MetaClan, p.Clan.StringId ?? "");
                }
                catch (Exception ex) { IA.LogException("IAClan.Absorb.member " + CleanName(h), ex); }
            }

            foreach (Settlement s in fiefs)
            {
                try { ChangeOwnerOfSettlementAction.ApplyByGift(s, p); }
                catch (Exception ex) { IA.LogException("IAClan.Absorb.fief " + (s.Name != null ? s.Name.ToString() : "?"), ex); }
            }

            try
            {
                bool alreadyGone = false;
                try { alreadyGone = old.IsEliminated; } catch { }
                if (!alreadyGone && old.StringId != null && _destroyedIds.Contains(old.StringId)) alreadyGone = true;
                if (alreadyGone) return;

                int aliveLeft = 0;
                try { foreach (Hero h in old.Heroes) if (h != null && h.IsAlive) aliveLeft++; }
                catch { }

                if (aliveLeft == 0 && (old.Settlements == null || old.Settlements.Count == 0))
                {
                    DestroyClanAction.Apply(old);
                    if (old.StringId != null) _destroyedIds.Add(old.StringId);
                    IA.Log("IAClan: absorbed and destroyed old vassal clan " + old.StringId);
                }
                else IA.Log("IAClan: old clan " + old.StringId + " kept (still has " + aliveLeft + " alive members or fiefs)");
            }
            catch (Exception ex) { IA.LogException("IAClan.Absorb.destroy", ex); }
        }

        /// <summary>
        /// 封藩（新制）：<b>不另立家族</b>，受封者归入本家宗籍，封地仍归本家所有，
        /// 只由他出镇；兵权、军令一律听朝廷调遣。返回是否成功。
        /// </summary>
        internal static bool KinEnfeoff(Hero h, Settlement s, out string reason)
        {
            reason = "";
            Hero p = IA.Player;
            if (p == null || p.Clan == null) { reason = "尚无宗籍"; return false; }
            if (h == null || !IA.IsAliveAndActive(h)) { reason = "此人已不在"; return false; }
            if (s == null || !s.IsFortification) { reason = "此地不可封"; return false; }
            // 一藩一主：同一座城不能同时封给两位藩王，否则食邑双领、总督互夺。
            Hero holder = LordOfFief(s);
            if (holder != null && holder != h)
            {
                reason = "此地已封 " + IARanks.Name(holder);
                return false;
            }
            if (h.Age < 18f) { reason = "未成年"; return false; }
            if (h == p) { reason = "朕躬不封"; return false; }

            // 0) 先罢旧职再封藩：一人一藩一职。旧版不摘中央/地方/职官志任命，
            //    实机出现「藩王 + 户部尚书 + 郡守」「藩王 + 县丞」双封，
            //    且守令的 Governor 同步会把他从藩镇调到任所，导致「未领州事」。
            //    这里用专门的藩王卸职出口：保留军阶/权望/队伍，只摘朝职与任所。
            StripVassalCivilConflicts(h);

            Clan fam = p.Clan;

            // 1) 归宗：先摘净旧绑定，再保证此人必有宗籍。
            //    关键坑：流浪者（游荡伙伴）的 Hero.Clan getter = CompanionOf ?? _clan，
            //    他挂着玩家家族的伙伴契时 getter 会「假装」本家子弟；摘契之后 _clan
            //    仍是 null——若不补归宗，他就成了无族领主，引擎传送/结算一路空引用。
            //    所以此处必须以「摘契之后」的族属为准判断，而不是摘契之前。
            Clan old = h.Clan;                     // 摘契前的「表面」族属（可能来自伙伴契）
            try
            {
                DetachFromPlayer(h);
                if (h.Clan != fam)                 // 摘契后的真实族属
                {
                    if (h.Occupation != Occupation.Lord) h.SetNewOccupation(Occupation.Lord);
                    MoveClan(h, fam);
                    if (old != null && old != fam && old != h.Clan) AbsorbClan(old, p);
                }
            }
            catch (Exception ex)
            {
                IA.LogException("IAClan.KinEnfeoff.join", ex);
                reason = "归宗失败：" + ex.GetType().Name;
                return false;
            }

            // 2) 地归本家：若地在外族手里（御笔夺封），直接夺入本家。
            try
            {
                if (s.OwnerClan != fam) ChangeOwnerOfSettlementAction.ApplyByGift(s, p);
            }
            catch (Exception ex) { IA.LogException("IAClan.KinEnfeoff.fief", ex); }

            // 3) 记藩：一人一藩，改镇则先卸旧城总督之任（一人不可遥领两城）。
            Settlement prev = FeoffOf(h);
            if (prev != null && prev != s && prev.Town != null)
            {
                try
                {
                    if (prev.Town.Governor == h) ChangeGovernorAction.RemoveGovernorOf(h);
                }
                catch (Exception ex) { IA.LogException("IAClan.KinEnfeoff.oldGovernor", ex); }
            }
            IA.SetMeta(h, MetaFief, s.StringId);
            IA.SetMeta(h, MetaClan, fam.StringId ?? "");
            IA.SetFlag(h, FlagVassal, true);
            // 出镇必掌兵：无节者按「假节」起（恩封自带，不另收费），否则统兵上限为 0，
            // 拨兵、增补、军令全都落不下来。
            if (IAMil.Jie(h) <= 0) IAMil.SetJie(h, 1);
            // 新封即解跋扈之态：受封是恩典，不是纵容。
            IAMil.ClearRestive(h);
            try { if (h.Occupation != Occupation.Lord) h.SetNewOccupation(Occupation.Lord); }
            catch { }

            // 4) 出镇之兵：藩王必须有自己的队伍，否则军令无从落地。
            GiveVassalParty(h, fam, s);

            // 5) 知州事：城镇则兼领总督；ApplyByGift 会清掉原总督，须在赠地之后再设。
            try
            {
                if (s.Town != null) ChangeGovernorAction.Apply(s.Town, h);
            }
            catch (Exception ex) { IA.LogException("IAClan.KinEnfeoff.governor", ex); }

            IA.Log("IAClan: enfeoffed " + CleanName(h) + " -> " + (s.Name != null ? s.Name.ToString() : s.StringId) +
                   " (kin clan=" + (fam.Name != null ? fam.Name.ToString() : fam.StringId) + ")");
            return true;
        }

        /// <summary>削藩：收回藩地与总督之任、裁其兵，人仍留宗籍。</summary>
        internal static bool RecallFeoff(Hero h, out string reason)
        {
            reason = "";
            if (h == null) { reason = "无人可削"; return false; }
            Settlement s = FeoffOf(h);
            if (s == null) { reason = "此人本无藩镇"; return false; }

            IA.SetMeta(h, MetaFief, "");
            IA.SetFlag(h, FlagVassal, false);      // 削藩之后不再是藩王，读档自愈不得再给他补兵
            IA.SetMeta(h, "cmdparty", "");
            IAMil.ClearRestive(h);
            try
            {
                if (s.Town != null && s.Town.Governor == h) ChangeGovernorAction.RemoveGovernorOf(h);
            }
            catch (Exception ex) { IA.LogException("IAClan.Recall.governor", ex); }

            // 裁兵四成归军府（入兵源池），余者留作护卫。
            try
            {
                int cut = IAMil.TrimTroops(h, 40);
                if (cut > 0) IA.Log("IAClan: recalled " + cut + " troops from " + CleanName(h) + " into the pool");
            }
            catch (Exception ex) { IA.LogException("IAClan.Recall.troops", ex); }

            IA.Log("IAClan: feoff recalled from " + CleanName(h) + " at " + (s.Name != null ? s.Name.ToString() : s.StringId));
            return true;
        }

        // ------------------------------------------------------------------
        // 建藩（旧制 · 仅用于兼容旧档，新封一律走 KinEnfeoff）
        // ------------------------------------------------------------------

        /// <summary>
        /// 为某人新建藩国并赐第一块封地。返回新家族，失败返回 null。
        /// 顺序完全照抄 <c>Clan.CreateCompanionToLordClan</c> 的 IL。
        /// </summary>
        internal static Clan CreateLordClan(Hero h, Settlement fief, string clanName)
        {
            if (h == null || fief == null) return null;

            // 先把旗帜、文化算出来；算不出旗帜就**不要建族**。
            // 原因：没有 Banner 的家族会让原生纹章渲染直接崩溃（不是托管异常，
            // 崩溃转储里查不到任何 NullReferenceException，只看到 GauntletClanScreen
            // 在 HandleResume 之后整个进程消失）。
            CultureObject cult = null;
            try
            {
                cult = fief.Culture;
                if (cult == null && IA.Player != null && IA.Player.MapFaction != null) cult = IA.Player.MapFaction.Culture;
            }
            catch (Exception ex) { IA.LogException("IAClan.Culture", ex); }

            Banner banner = BuildBanner(cult, fief);
            if (banner == null)
            {
                IA.Notify("封藩未成：无法为新家族生成纹章，已中止（避免家族界面崩溃）。");
                IA.Log("IAClan.CreateLordClan aborted: banner is null, fief=" + (fief.Name != null ? fief.Name.ToString() : "?"));
                return null;
            }

            DetachFromPlayer(h);
            try { h.SetNewOccupation(Occupation.Lord); }
            catch (Exception ex) { IA.LogException("IAClan.SetOccupation", ex); }

            string id = VassalPrefix + SafeId(h);
            Clan c = Clan.CreateClan(id);
            if (c == null) { IA.Notify("建藩失败：无法创建家族。"); return null; }

            try
            {
                string nm = string.IsNullOrEmpty(clanName) ? DefaultClanName(h) : clanName;
                var name = new TextObject(nm);
                c.ChangeClanName(name, name);
            }
            catch (Exception ex) { IA.LogException("IAClan.Name", ex); }

            try
            {
                if (cult != null) c.Culture = cult;
            }
            catch (Exception ex) { IA.LogException("IAClan.Culture", ex); }

            try { c.Banner = banner; }
            catch (Exception ex) { IA.LogException("IAClan.Banner", ex); }

            try
            {
                Kingdom k = IA.PlayerKingdom;
                if (k != null) c.Kingdom = k;
            }
            catch (Exception ex) { IA.LogException("IAClan.Kingdom", ex); }

            TrySetTier(c);

            try { c.SetInitialHomeSettlement(fief); }
            catch (Exception ex) { IA.LogException("IAClan.Home", ex); }

            // 先入族再立长：族长不属于本家族的话，引擎的领主 tick 会取到空族长。
            try { MoveClan(h, c); }
            catch (Exception ex) { IA.LogException("IAClan.SetClan", ex); }
            try { c.SetLeader(h); }
            catch (Exception ex) { IA.LogException("IAClan.SetLeader", ex); }
            try { c.IsNoble = true; }
            catch (Exception ex) { IA.LogException("IAClan.IsNoble", ex); }

            try { ChangeOwnerOfSettlementAction.ApplyByGift(fief, h); }
            catch (Exception ex) { IA.LogException("IAClan.Gift", ex); }

            try { CampaignEventDispatcher.Instance.OnClanCreated(c, true); }
            catch (Exception ex) { IA.LogException("IAClan.OnClanCreated", ex); }

            IA.SetFlag(h, FlagVassal, true);
            IA.SetMeta(h, MetaClan, c.StringId ?? "");
            IA.Log("IAClan: created " + id + " leader=" + CleanName(h) +
                   " name=" + (c.Name != null ? c.Name.ToString() : "?") +
                   " banner=" + (c.Banner != null) + " culture=" + (c.Culture != null) +
                   " home=" + (c.InitialHomeSettlement != null));
            return c;
        }

        /// <summary>给藩王一支直属部队（没有就建，有就补足兵额）。</summary>
        internal static MobileParty GiveVassalParty(Hero h, Clan c, Settlement fief)
        {
            if (h == null || c == null) return null;
            MobileParty party = null;
            try { party = h.PartyBelongedTo; }
            catch { party = null; }

            if (party == null)
            {
                try
                {
                    MobileParty main = MobileParty.MainParty;
                    if (main == null) return null;
                    // 队伍总量闸：旧档已有近 2000 支部队（加载慢/满屏徽章的体量根源）。
                    // 达到上限后不再新建家臣队——人照封、官照任，只是不额外配队，
                    // 避免存档继续膨胀。已有队伍一律不动。
                    const int PartyHardCap = 700;
                    if (MobileParty.All.Count >= PartyHardCap) return null;
                    // 队伍 id 统一带 ia_cmd_ 前缀，军府才认得出这是朝廷命将之兵，能下军令。
                    party = LordPartyComponent.CreateLordParty(
                        "ia_cmd_" + SafeId(h), h, main.Position, 3f, fief, h);
                }
                catch (Exception ex)
                {
                    IA.LogException("IAClan.CreateLordParty", ex);
                    return null;
                }
            }
            if (party == null) return null;

            try
            {
                if (party.ActualClan != c) party.ActualClan = c;
                // 已有队伍（旧档）也要带上 ia_cmd_ 语义：靠 cmdparty 元数据让军府纳管。
            }
            catch (Exception ex) { IA.LogException("IAClan.ActualClan", ex); }

            // 2026-12-06：建队即隐。ia_cmd_ 队伍按 ShouldHide 恒隐，但全局隐藏
            // 只在读档/每小时两个时点扫描——读档自愈刚建出的队伍要等下一个整点
            // 才会消失，正是「一进游戏满屏徽章」的窗口期。创建当下直接落 false；
            // IsVisible 的 setter 补丁会持续拦住引擎写回 true。
            // 2026-12-13：家族（血亲/姻亲）与伙伴（酒馆亲招）旗号保留，建队不隐；
            // 只有臣子/藩王家臣的队伍建队即隐。
            try
            {
                MemberClass cls = Classify(h);
                // 2026-12-13 用户决策「只留近亲」：批量宗室（Family 非近亲）建队即隐。
                bool keepFlag = cls == MemberClass.Partner
                    || (cls == MemberClass.Family && IsNearKinOfPlayer(h));
                if (!keepFlag)
                    party.IsVisible = false;
            }
            catch (Exception ex) { IA.LogException("IAClan.HideNewParty", ex); }

            // 家族可维持的部队数有上限（WarPartyLimit 很小），多出来的家族部队会在每日结算
            // 被引擎裁掉——表现为「封了藩王，读档后他的兵全没了」。标记为任务占用即可豁免。
            try { party.SetPartyUsedByQuest(true); }
            catch (Exception ex) { IA.LogException("IAClan.PartyQuest", ex); }

            FillTroops(party, c);

            try
            {
                party.Ai.SetDoNotMakeNewDecisions(false);
                party.Ai.RethinkAtNextHourlyTick = true;
                party.Party.SetVisualAsDirty();
            }
            catch (Exception ex) { IA.LogException("IAClan.PartyAi", ex); }

            IA.SetMeta(h, "cmdparty", party.StringId ?? "");
            return party;
        }

        private static void FillTroops(MobileParty party, Clan c)
        {
            try
            {
                if (party == null || party == MobileParty.MainParty) return;   // 玩家队伍绝不自动补兵
                // 兵额不再一刀切 36 人：按藩王爵位与食邑规模给养。
                // 大城藩王可养百余兵，小堡藩王数十兵，各镇实力有差，封藩才有意义。
                int target = 40;
                int rank = 0;
                Settlement fief = null;
                Hero lord = null;
                try
                {
                    lord = party.LeaderHero;
                    rank = lord != null ? IARanks.LevelOf(lord) : 0;
                    fief = lord != null ? FeoffOf(lord) : null;
                }
                catch { }
                // 藩王久任，统御/管理自当渐长；否则新建领主的队伍上限只有 36，
                // 封再大的城也只能带 36 人，封藩在军事上毫无意义。
                try
                {
                    if (lord != null)
                    {
                        int req = 80 + rank * 20;
                        if (lord.GetSkillValue(DefaultSkills.Steward) < req)
                            lord.SetSkillValue(DefaultSkills.Steward, req);
                        if (lord.GetSkillValue(DefaultSkills.Leadership) < req)
                            lord.SetSkillValue(DefaultSkills.Leadership, req);
                    }
                }
                catch { }
                float prosperity = 0f;
                try { if (fief != null && fief.Town != null) prosperity = fief.Town.Prosperity; } catch { }
                target += (int)(prosperity / 40f) + rank * 15;
                if (fief != null && fief.IsCastle) target = target * 70 / 100;
                if (target < 40) target = 40;
                int cap = target;
                try
                {
                    // 2026-12-13 工单C：非领主（臣子/伙伴）的引擎 PartySizeLimit 很小（实测约15），
                    // 把 target 钳到 15 导致"24军361人 均15人"的编制虚设。御令军（ia_cmd_）
                    // 与臣子统带的队伍按朝廷编制给足，不再受引擎小上限钳制；
                    // 家族/伙伴队伍保留原钳制（引擎会裁超额家族部队）。
                    bool imperial = false;
                    try
                    {
                        string pid = party.StringId;
                        MemberClass lc = party.LeaderHero != null ? ClassifyCached(party.LeaderHero) : MemberClass.Outsider;
                        imperial = (!string.IsNullOrEmpty(pid) && pid.StartsWith("ia_cmd_", StringComparison.Ordinal))
                            || lc == MemberClass.Minister;
                    }
                    catch { }
                    int lim = party.Party.PartySizeLimit;
                    if (!imperial && lim > 0) cap = Math.Min(cap, lim);
                }
                catch { }
                int have = party.MemberRoster.TotalManCount;
                if (have >= cap) return;

                CultureObject cult = c != null ? c.Culture : null;
                CharacterObject basic = cult != null ? cult.BasicTroop : null;
                if (basic == null && c != null) basic = c.BasicTroop;
                CharacterObject elite = cult != null ? cult.EliteBasicTroop : null;

                int need = cap - have;
                int eliteCount = elite != null ? need / 3 : 0;
                int basicCount = need - eliteCount;

                if (basic != null && basicCount > 0)
                    party.MemberRoster.AddToCounts(basic, basicCount, false, 0, 0, true, -1);
                if (elite != null && eliteCount > 0)
                    party.MemberRoster.AddToCounts(elite, eliteCount, false, 0, 0, true, -1);
            }
            catch (Exception ex) { IA.LogException("IAClan.FillTroops", ex); }
        }

        /// <summary>日结：本族各领主队伍按爵位与食邑补足战损，避免满门藩军永远只有 36 人。</summary>
        internal static int RefillClanParties()
        {
            return IA.Safe("IAClan.RefillClanParties", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return 0;
                int added = 0;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || h == p || h.Clan != p.Clan) continue;
                    MobileParty mp = null;
                    try { mp = h.PartyBelongedTo; } catch { }
                    if (mp == null || mp == MobileParty.MainParty) continue;
                    if (mp.LeaderHero != h) continue;   // 只补该领主自己统带的队伍
                    int before = mp.MemberRoster != null ? mp.MemberRoster.TotalManCount : 0;
                    FillTroops(mp, p.Clan);
                    int after = mp.MemberRoster != null ? mp.MemberRoster.TotalManCount : 0;
                    if (after > before) added += after - before;
                }
                return added;
            }, 0);
        }

        private static Banner BuildBanner(CultureObject cult, Settlement fief)
        {
            try
            {
                int iconId = 4;
                try
                {
                    if (cult != null && cult.PossibleClanBannerIconsIDs != null && cult.PossibleClanBannerIconsIDs.Count > 0)
                        iconId = cult.PossibleClanBannerIconsIDs[MBRandom.RandomInt(cult.PossibleClanBannerIconsIDs.Count)];
                }
                catch { }

                Banner src = null;
                try { if (fief != null && fief.MapFaction != null) src = fief.MapFaction.Banner; } catch { }
                if (src == null)
                {
                    try { if (IA.PlayerKingdom != null) src = IA.PlayerKingdom.Banner; } catch { }
                }
                if (src != null)
                {
                    try
                    {
                        Banner made = Banner.CreateOneColoredBannerWithOneIcon(
                            src.GetFirstIconColor(), src.GetPrimaryColor(), iconId);
                        if (made != null) return made;
                    }
                    catch { }
                }
                return Banner.CreateRandomClanBanner(MBRandom.RandomInt(1, 1000000));
            }
            catch (Exception ex)
            {
                IA.LogException("IAClan.BuildBanner", ex);
                return null;
            }
        }

        private static void TrySetTier(Clan c)
        {
            if (c == null) return;
            try
            {
                if (_tierSetter == null)
                {
                    PropertyInfo p = typeof(Clan).GetProperty("Tier",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    _tierSetter = p != null ? p.GetSetMethod(true) : null;
                }
                int tier = 1;
                try { tier = Campaign.Current.Models.ClanTierModel.CompanionToLordClanStartingTier; }
                catch { }
                if (tier < 1) tier = 1;
                if (_tierSetter != null && c.Tier < tier)
                    _tierSetter.Invoke(c, new object[] { tier });
            }
            catch (Exception ex) { IA.LogException("IAClan.Tier", ex); }
        }

        // ------------------------------------------------------------------
        // 存档自愈
        // ------------------------------------------------------------------

        /// <summary>本会话已吸收销毁的旧族 ID：绝不对同一个族调两次 DestroyClanAction。</summary>
        private static readonly HashSet<string> _destroyedIds = new HashSet<string>();

        /// <summary>本次读档已跑过自愈：两个触发点都调 RepairAll，这里保证只跑一遍。</summary>
        private static bool _repairDone;

        /// <summary>新档/重读档时由 SubModule 调用，重置自愈状态。</summary>
        internal static void InvalidateRepair()
        {
            _repairDone = false;
            _destroyedIds.Clear();
        }

        /// <summary>
        /// 旧档藩王多职清理：只摘朝职/地方任所，保留封地、藩籍、军阶与队伍。
        /// 与 StripAllOfficials 不同，后者会剥军阶，藩王靠军阶统兵，不能走那条路。
        /// </summary>
        private static void StripVassalCivilConflicts(Hero h)
        {
            IA.Safe("IAClan.StripVassalCivil", () =>
            {
                if (h == null) return;
                string[] keys = { "office2", "offcivil", "instpost", "bu", "buz", "dep", "jd",
                                  "jdfu", "jdpg", "jy", "kcf", "kcarr", "kcg", "xunfu",
                                  "xunfucarr", "xunfuday" };
                bool dirty = false;
                foreach (string k in keys)
                    if (!string.IsNullOrEmpty(IA.GetMeta(h, k))) { IA.SetMeta(h, k, ""); dirty = true; }
                if (!string.IsNullOrEmpty(IAOfficials.RoleOf(h)))
                {
                    IAOfficials.Dismiss(h, "封藩卸朝职");
                    dirty = true;
                }
                Hero p = IA.Player;
                string hid = h.StringId ?? "";
                if (p != null && hid.Length > 0)
                {
                    foreach (var kv in IA.ReadMeta(p))
                    {
                        if (string.IsNullOrEmpty(kv.Value) || kv.Value != hid) continue;
                        string k = kv.Key ?? "";
                        if (k.StartsWith("post_", StringComparison.Ordinal) ||
                            k.StartsWith("bu_", StringComparison.Ordinal) ||
                            k.StartsWith("buz_", StringComparison.Ordinal) ||
                            k.StartsWith("xunfu_", StringComparison.Ordinal) ||
                            k.StartsWith("jx_", StringComparison.Ordinal))
                        { IA.SetMeta(p, k, ""); dirty = true; }
                    }
                }
                if (dirty)
                {
                    try { if (h.GovernorOf != null) ChangeGovernorAction.RemoveGovernorOf(h); } catch { }
                    IAPick.Invalidate();
                    IA.Log("IAClan: 藩王 " + CleanName(h) + " 旧朝职已卸（保留藩镇与军阶）");
                }
            });
        }

        /// <summary>
        /// 读档自愈：
        ///   0) 本家亡者复活归宗——旧版销族误杀的儿女孙辈，一律复活送回本家；
        ///   1) 旧制下误建的独立藩国一律<b>全族归宗</b>——人回本家、地回本家、空族销毁；
        ///   2) 藩王补藩地标记、Occupation、出镇之兵，并确保不在御营名册里；
        ///   3) 漏旗的旧族补旗补名（仅对少数无法归宗的残族）。
        /// </summary>
        internal static void RepairAll()
        {
            var _sw = System.Diagnostics.Stopwatch.StartNew();   // 工单D：读档修复总耗时
            if (_repairDone) return;
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return;
            _repairDone = true;

            int revived = ResurrectFamily(p);
            int rosterFixed = FixRoyalRoster(p);
            int companionFixed = HealCompanionCaches(p);
            int chenziFixed = MigrateToChenzi();   // 2026-12-13：存量成员按血亲/伙伴/臣子三分
            int devsFixed = HealHeroDevelopers();

            int absorbed = 0;
            int fixedClans = 0;
            var olds = new List<Clan>();
            try
            {
                foreach (Clan c in Clan.All)
                {
                    if (c == null || c == p.Clan || !IsVassalClan(c)) continue;
                    bool gone = false;
                    try { gone = c.IsEliminated; } catch { }
                    if (gone || (c.StringId != null && _destroyedIds.Contains(c.StringId))) continue;
                    olds.Add(c);
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.RepairAll.scan", ex); }

            foreach (Clan c in olds)
            {
                try
                {
                    // 全族归宗：在世成员连同未成年子女一并回本家，绝不拆家、绝不留活口在旧族。
                    AbsorbClan(c, p);
                    absorbed++;
                }
                catch (Exception ex) { IA.LogException("IAClan.RepairAll.clan " + (c.StringId ?? "?"), ex); }
            }

            int restored = 0;
            int lapsed = 0;
            try
            {
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || h == p) continue;
                    if (h.Clan != p.Clan) continue;
                    bool hasFeoff = !string.IsNullOrEmpty(IA.GetMeta(h, MetaFief));
                    bool flagged = IA.HasFlag(h, FlagVassal);
                    if (!hasFeoff && !flagged) continue;

                    try
                    {
                        if (!hasFeoff)
                        {
                            // 只有旧标记、已无藩地（多为削藩后残留）：清标记，不再补兵。
                            IA.SetFlag(h, FlagVassal, false);
                            continue;
                        }

                        Settlement f = FeoffOf(h);
                        if (f == null || f.OwnerClan != p.Clan)
                        {
                            // 藩地已失（被攻取或地名变更）：除其封，人仍留宗籍。
                            IA.SetMeta(h, MetaFief, "");
                            IA.SetFlag(h, FlagVassal, false);
                            lapsed++;
                            IA.Log("IAClan: feoff of " + CleanName(h) + " lapsed (settlement lost)");
                            continue;
                        }

                        if (h.PartyBelongedTo == MobileParty.MainParty) DetachFromPlayer(h);
                        if (h.Occupation != Occupation.Lord) h.SetNewOccupation(Occupation.Lord);

                        // 旧档多职自愈：封藩前未摘朝职的存档里，藩王还兼着尚书/守令/佐贰。
                        // 这里只清朝职键，不动 feoff/vassal/军阶/队伍。
                        StripVassalCivilConflicts(h);

                        if (IAMil.Jie(h) <= 0) IAMil.SetJie(h, 1);   // 藩王必有假节，否则统兵上限为 0
                        if (h.PartyBelongedTo == null)
                        {
                            if (GiveVassalParty(h, p.Clan, f) != null) restored++;
                        }
                        else
                        {
                            // 已有队伍：确保归属本家，并豁免家族编制上限的裁撤。
                            try
                            {
                                MobileParty mp = h.PartyBelongedTo;
                                if (mp.ActualClan != p.Clan) mp.ActualClan = p.Clan;
                                mp.SetPartyUsedByQuest(true);
                            }
                            catch (Exception ex) { IA.LogException("IAClan.Repair.party " + CleanName(h), ex); }
                        }

                        if (f.Town != null && f.Town.Governor != h)
                        {
                            try { ChangeGovernorAction.Apply(f.Town, h); }
                            catch (Exception ex) { IA.LogException("IAClan.Repair.governor " + CleanName(h), ex); }
                        }
                    }
                    catch (Exception ex) { IA.LogException("IAClan.RepairLord " + CleanName(h), ex); }
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.RepairAll.lords", ex); }

            // 无队家人落位（2026-12-06 改为「扶正不建队」）：在世成年、无队伍、
            // 不在牢、不作总督的族人，复活/扶正后居家留守，不再配队上地图。
            // 扫描面双保险：引擎的 AllAliveHeroes 漏掉「未生成/流亡」状态的族人，
            // 故再扫一遍 Clan.Heroes（族谱名单），两处并集才是完整的家人。
            int settled = 0;
            try
            {
                var scanned = new HashSet<Hero>();
                var candidates = new List<Hero>();
                try
                {
                    foreach (Hero h in Hero.AllAliveHeroes)
                        if (h != null && h != p && !IsCompanion(h) && h.Clan == p.Clan && scanned.Add(h)) candidates.Add(h);
                }
                catch (Exception ex) { IA.LogException("IAClan.RepairAll.place.all", ex); }
                try
                {
                    foreach (Hero h in p.Clan.Heroes)
                        if (h != null && h != p && !IsCompanion(h) && h.Clan == p.Clan && scanned.Add(h)) candidates.Add(h);
                }
                catch (Exception ex) { IA.LogException("IAClan.RepairAll.place.clan", ex); }

                System.Reflection.FieldInfo stateFi = typeof(Hero).GetField("_heroState",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

                foreach (Hero h in candidates)
                {
                    ClearDeathMark(h);   // 先清残留死亡标记，防止引擎每日结算反复处死复活者
                    if (h.Age < 18f) continue;
                    try { if (h.PartyBelongedTo != null) continue; } catch { continue; }
                    try { if (h.IsPrisoner) continue; } catch { }
                    bool isGov = false;
                    try
                    {
                        foreach (Settlement s in p.Clan.Settlements)
                            if (s != null && s.Town != null && s.Town.Governor == h) { isGov = true; break; }
                    }
                    catch { }
                    if (isGov) continue;

                    // 未生成/流亡/旅行等非活跃状态先扶正为活跃，再落位。
                    try
                    {
                        object st = stateFi != null ? stateFi.GetValue(h) : null;
                        int stv = st is int ? (int)st : Convert.ToInt32(st);
                        if (stv != 1)   // 1 = CharacterStates.Active
                        {
                            // 关键顺序：先补 OnDeath 置空的字段，再 ChangeState。
                            // ChangeState 会同步派发 OnHeroActivated → Clan.OnHeroChangedState，
                            // 引擎监听器会读 HeroDeveloper/属性/技能；若此时仍为 null 就在此处 NRE。
                            RestoreDeathFields(h);
                            h.ChangeState(Hero.CharacterStates.Active);
                            RestoreDeathFields(h);   // 激活后可能再次置空，补一次兜底
                            IA.Log("IAClan: state of " + CleanName(h) + " was " + stv + ", set active.");
                        }
                    }
                    catch (Exception ex) { IA.LogException("IAClan.RepairAll.place.state " + CleanName(h), ex); }

                    Settlement home = FeoffOf(h);
                    if (home == null)
                    {
                        try
                        {
                            foreach (Settlement s in p.Clan.Settlements)
                                if (s != null && s.IsFortification) { home = s; break; }
                        }
                        catch { }
                    }
                    if (home == null) home = p.HomeSettlement;

                    // 2026-12-06 部队瘦身：闲置家人不再一律建队。
                    // 旧政策给每个无队族人配一支 ia_cmd_ 队伍，而「族人战死→读档复活」
                    // 的循环让每次读档都给复活的族人新配部队——威武军一处曾堆积 370 支，
                    // 全图部队总数膨胀到 1967，地图徽章密密麻麻，读档/AI/寻路全面变慢。
                    // 新政策：复活与扶正照旧（保证字段完整、状态活跃），但人无队居家
                    // （引擎原生行为，族人留在据点，百科可见）；只有藩王（有封地，走上方
                    // 藩地自愈路径）与有节军职者保有队伍。存量堆积由 DisbandIdleFamilyParties 收敛。
                    settled++;
                    _ = home;   // 保留居家归属计算供后续逻辑使用
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.RepairAll.place", ex); }

            // 2026-12-06 部队瘦身：收敛旧政策留下的闲置家人部队存量，
            // 把部队总数与地图徽章密度压回正常水平。
            int disbanded = 0;
            try { disbanded = DisbandIdleFamilyParties(); }
            catch (Exception ex) { IA.LogException("IAClan.RepairAll.disband", ex); }

            if (revived > 0 || absorbed > 0 || fixedClans > 0 || restored > 0 || lapsed > 0 || settled > 0 || disbanded > 0 || rosterFixed > 0 || companionFixed > 0 || chenziFixed > 0)
                IA.Log("IAClan repair: " + revived + " family members resurrected, " +
                       absorbed + " old clans absorbed into family, " +
                       fixedClans + " clans normalized, " + restored + " feoff lords restored, " +
                       lapsed + " lapsed, " + settled + " idle lords settled home, " +
                       disbanded + " idle parties disbanded, " +
                       rosterFixed + " roster refs fixed, " +
                       companionFixed + " companion bonds/caches healed."
                       + " cost=" + _sw.ElapsedMilliseconds + "ms");
        }

        /// <summary>
        /// 部队瘦身（2026-12-06）：解散本家闲置成员的家族队伍。
        /// 保留：御营（MainParty）、有藩镇封地者（藩王）、有节者（军职在身）、
        /// 编入军团者（Army != null）。无藩无节、不隶军团的族人一律解散队伍归家——
        /// 引擎对无队领主的原生处置就是留在据点，百科照样可见，不损失任何功能，
        /// 却能把地图部队数、徽章密度与全局 AI 负载一并压下来。返回解散数量。
        /// </summary>
        internal static int DisbandIdleFamilyParties()
        {
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return 0;
            int n = 0;
            try
            {
                var targets = new List<MobileParty>();
                try
                {
                    foreach (Hero h in p.Clan.Heroes)
                    {
                        try
                        {
                            if (h == null || h == p || !h.IsAlive) continue;
                            MobileParty mp = h.PartyBelongedTo;
                            if (mp == null || mp == MobileParty.MainParty) continue;
                            try { if (!mp.IsActive) continue; } catch { }
                            try { if (mp.Army != null) continue; } catch { }        // 军团成员不动
                            // 12-04 实机 NRE：DestroyPartyAction → MapEvent.RemoveInvolvedParty
                            // → FieldBattleEventComponent.OnRemoveInvolvedParty 解引用 null。
                            // 正在参战（或坐在遇袭/围城事件里）的队伍绝不能解散，
                            // 连 MapEventSide 一并跳过，避免半移除状态残留。
                            try { if (mp.MapEvent != null) continue; } catch { }
                            if (FeoffOf(h) != null) continue;                        // 藩王保队
                            if (IAMil.Jie(h) > 0) continue;                          // 有节军职保队
                            targets.Add(mp);
                        }
                        catch { }
                    }
                }
                catch (Exception ex) { IA.LogException("IAClan.Disband.scan", ex); }

                // 2026-12-13 工单C：旧逻辑只扫 p.Clan.Heroes，而存档里 277 支 ia_cmd_
                // 御令部队的领队多为 CharacterObject_* 臣子（或已死成员），从不在扫描范围
                // → 每次读档 "0 idle parties disbanded"。补扫全表：领队已死、或无藩无节
                // 无军团的 ia_cmd_ 队伍一并解散（与族人同标准：藩王/有节/军团/御营保留）。
                try
                {
                    foreach (MobileParty mp in MobileParty.All)
                    {
                        try
                        {
                            if (mp == null || mp == MobileParty.MainParty || !mp.IsActive) continue;
                            string pid = mp.StringId;
                            if (string.IsNullOrEmpty(pid) || !pid.StartsWith("ia_cmd_", StringComparison.Ordinal)) continue;
                            if (targets.Contains(mp)) continue;
                            if (mp.MapEvent != null) continue;
                            if (mp.Army != null) continue;
                            Hero lead = mp.LeaderHero;
                            if (lead == null || !lead.IsAlive) { targets.Add(mp); continue; }
                            if (FeoffOf(lead) != null) continue;      // 藩王保队
                            if (IAMil.Jie(lead) > 0) continue;        // 有节军职保队
                            try { if (IAMil.TaskOf(lead) > 0) continue; } catch { }  // 有军府任务保队
                            MemberClass lc = ClassifyCached(lead);
                            // 2026-12-13 只留近亲：批量宗室（Family 非近亲）的闲置队伍照解散。
                            bool keep = lc == MemberClass.Partner
                                || (lc == MemberClass.Family && IsNearKinOfPlayer(lead));
                            if (keep) continue;
                            targets.Add(mp);
                        }
                        catch { }
                    }
                }
                catch (Exception ex) { IA.LogException("IAClan.Disband.scanCmd", ex); }

                foreach (MobileParty mp in targets)
                {
                    try
                    {
                        Hero lead = null;
                        try { lead = mp.LeaderHero; } catch { }
                        if (lead != null) IA.SetMeta(lead, "cmdparty", "");
                        DestroyPartyAction.Apply(mp.Party, mp);
                        n++;
                    }
                    catch (Exception ex) { IA.LogException("IAClan.Disband.one", ex); }
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.DisbandIdleFamilyParties", ex); }
            if (n > 0) IA.Log("IAClan: disbanded " + n + " idle family parties (troop slimming).");
            return n;
        }

        /// <summary>
        /// 召回子嗣随驾：把所有在世成年儿女收回御营——削其藩镇、解散其队伍、
        /// 静默摘除游荡伙伴之契（不走引擎动作，避免 OnCompanionRemoved 原生 NRE
        /// 打断家族缓存簿记）、收入玩家队伍名册，从此随驾同行。返回召回人数。
        /// </summary>
        internal static int RecallChildren()
        {
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return 0;

            var kids = new List<Hero>();
            try { foreach (Hero k in p.Children) if (k != null && k.IsAlive) kids.Add(k); }
            catch (Exception ex) { IA.LogException("IAClan.Recall.scan", ex); }

            // 只召回子嗣：旧版曾错误地把全族所有人都召回（包括节度使、藩王、大臣），
            // 会解散其军团并摧毁军队，却不清官职键，形成「人已回御营、官位仍在、军队蒸发」。

            int n = 0;
            foreach (Hero h in kids)
            {
                try
                {
                    if (h == p || h.Age < 18f) continue;
                    try { if (h.IsPrisoner) continue; } catch { }
                    try { if (h.PartyBelongedTo == MobileParty.MainParty) continue; } catch { }   // 已随驾

                    // 1) 卸总督之任、清藩镇标记
                    try { if (h.GovernorOf != null) ChangeGovernorAction.RemoveGovernorOf(h); }
                    catch (Exception ex) { IA.LogException("IAClan.Recall.governor " + CleanName(h), ex); }
                    IA.SetMeta(h, MetaFief, "");
                    IA.SetFlag(h, FlagVassal, false);
                    IA.SetMeta(h, "cmdparty", "");

                    // 2) 解散其队伍
                    try
                    {
                        MobileParty mp = h.PartyBelongedTo;
                        if (mp != null && mp != MobileParty.MainParty && mp.IsActive)
                            DestroyPartyAction.Apply(mp.Party, mp);
                    }
                    catch (Exception ex) { IA.LogException("IAClan.Recall.party " + CleanName(h), ex); }

                    // 3) 摘除游荡伙伴之契（静默，不派发引擎事件）；随后走引擎标准
                    //    入队动作——它会把 PartyBelongedTo、御营名册、事件一并同步好。
                    //    绝不手动硬塞名册。
                    try { ClearCompanionOf(h); }
                    catch (Exception ex) { IA.LogException("IAClan.Recall.companion " + CleanName(h), ex); }
                    try { AddHeroToPartyAction.Apply(h, MobileParty.MainParty, false); }
                    catch (Exception ex) { IA.LogException("IAClan.Recall.join " + CleanName(h), ex); }

                    IA.Log("IAClan: recalled " + CleanName(h) + " into the royal guard.");
                    n++;
                }
                catch (Exception ex) { IA.LogException("IAClan.Recall.one " + (h != null ? h.StringId : "?"), ex); }
            }
            return n;
        }

        /// <summary>
        /// 复活本家亡者：从玩家与本家在世成员的儿女谱系里找出已死者，
        /// 逐个复活（ChangeState 恢复活跃态）并送回本家宗籍。
        /// 只动「父母在本家」或「宗籍在本家」之人，绝不会复活外姓。
        /// </summary>
        /// <summary>
        /// 御营名册自愈：名册与英雄的 PartyBelongedTo 必须双向一致。
        /// 旧版召回硬塞名册留下了断裂引用——引擎每日军饷结算会踩到空指针直接崩，
        /// 读档时在这里双向校正。
        /// </summary>
        private static int FixRoyalRoster(Hero p)
        {
            int fixedR = 0;
            try
            {
                MobileParty main = MobileParty.MainParty;
                if (main == null || main.MemberRoster == null || p == null || p.Clan == null) return 0;

                // 正向：名册里每个英雄元素，其 PartyBelongedTo 必须指向御营。
                try
                {
                    for (int i = 0; i < main.MemberRoster.Count; i++)
                    {
                        var el = main.MemberRoster.GetElementCopyAtIndex(i);
                        if (el.Character == null || !el.Character.IsHero || el.Number <= 0) continue;
                        Hero hero = el.Character.HeroObject;
                        if (hero == null || !hero.IsAlive) continue;
                        try { if (hero.PartyBelongedTo == main) continue; } catch { continue; }
                        SetPartyOf(hero, main);
                        fixedR++;
                        IA.Log("IAClan: roster fix — " + CleanName(hero) + " was on main roster without belonging; linked back.");
                    }
                }
                catch (Exception ex) { IA.LogException("IAClan.FixRoster.forward", ex); }

                // 反向：族人指着御营、名册却没有他 → 清掉引用，留待落位流程配队。
                try
                {
                    foreach (Hero hero in p.Clan.Heroes)
                    {
                        if (hero == null || hero == p || !IA.IsAliveAndActive(hero)) continue;
                        if (hero.PartyBelongedTo != main) continue;
                        if (main.MemberRoster.GetElementNumber(hero.CharacterObject) > 0) continue;
                        SetPartyOf(hero, null);
                        fixedR++;
                        IA.Log("IAClan: roster fix — " + CleanName(hero) + " pointed at main party but absent from roster; cleared.");
                    }
                }
                catch (Exception ex) { IA.LogException("IAClan.FixRoster.reverse", ex); }
            }
            catch (Exception ex) { IA.LogException("IAClan.FixRoster", ex); }
            return fixedR;
        }

        private static int ResurrectFamily(Hero p)
        {
            var seen = new HashSet<Hero>();
            var dead = new List<Hero>();

            void ScanKids(Hero parent)
            {
                try
                {
                    foreach (Hero k in parent.Children)
                    {
                        if (k == null || !seen.Add(k)) continue;
                        if (k.IsAlive)
                        {
                            if (k.Clan == p.Clan) ScanKids(k);   // 在世的本家子女，顺藤摸瓜找孙辈亡者
                        }
                        else dead.Add(k);
                    }
                }
                catch (Exception ex) { IA.LogException("IAClan.Resurrect.scan " + CleanName(parent), ex); }
            }

            ScanKids(p);
            try
            {
                foreach (Hero h in p.Clan.Heroes)
                    if (h != null && seen.Add(h) && !h.IsAlive) dead.Add(h);
            }
            catch (Exception ex) { IA.LogException("IAClan.Resurrect.scanclan", ex); }

            int n = 0;
            foreach (Hero h in dead)
            {
                try
                {
                    // 安全阀：只复活「父母在本家」或「宗籍在本家」之人
                    bool kin = h.Clan == p.Clan;
                    try { kin = kin || (h.Father != null && h.Father.Clan == p.Clan) || (h.Mother != null && h.Mother.Clan == p.Clan); }
                    catch { }
                    if (!kin) continue;

                    // 明正典刑者不得归宗：否则诏狱处斩的官员第二天又站起来，
                    // 刑狱形同虚设，还会让玩家以为处决无效。
                    if (IA.HasFlag(h, "executed"))
                    {
                        IA.Log("IAClan.Resurrect.skip " + CleanName(h) + " (executed by order)");
                        continue;
                    }

                    // 安全阀：挂着队伍的「亡者」多半是同名英雄或状态异常对象，
                    // 对其强激活会造成引擎双重簿记（OnHeroActivated 重复注册）——跳过。
                    try
                    {
                        if (h.PartyBelongedTo != null)
                        {
                            IA.Log("IAClan.Resurrect.skip " + CleanName(h) + " (has party, state untouched)");
                            continue;
                        }
                    }
                    catch { }

                    // 关键顺序（见 IL：ChangeState → OnHeroActivated → Clan.OnHeroChangedState）：
                    // 必须先把 OnDeath 置空的字段补齐、清死亡标记、归宗到本家，再激活，
                    // 否则引擎在 OnHeroActivated 里读 null 字段/向旧族派发事件而崩。
                    RestoreDeathFields(h);
                    ClearDeathMark(h);
                    if (h.Clan != p.Clan)
                    {
                        try { MoveClan(h, p.Clan); }
                        catch (Exception ex) { IA.LogException("IAClan.Resurrect.clan " + CleanName(h), ex); }
                    }
                    try { if (h.Occupation != Occupation.Lord) h.SetNewOccupation(Occupation.Lord); }
                    catch { }

                    try { h.ChangeState(Hero.CharacterStates.Active); }
                    catch (Exception ex) { IA.LogException("IAClan.Resurrect.state " + CleanName(h), ex); continue; }
                    RestoreDeathFields(h);   // 激活回调可能再次置空，补一次兜底

                    IA.Log("IAClan: resurrected " + CleanName(h) + " back into family.");
                    n++;
                }
                catch (Exception ex) { IA.LogException("IAClan.Resurrect.one " + (h != null ? h.StringId : "?"), ex); }
            }
            return n;
        }

        private static bool RepairOne(Clan c, Hero p)
        {
            bool changed = false;
            Hero leader = c.Leader;

            if (leader != null && leader.CompanionOf != null)
            {
                DetachFromPlayer(leader);
                changed = true;
            }

            try
            {
                if (c.Name == null || string.IsNullOrEmpty(c.Name.ToString()))
                {
                    string nm = DefaultClanName(leader);
                    var t = new TextObject(nm);
                    c.ChangeClanName(t, t);
                    changed = true;
                    IA.Log("IAClan repair: clan " + c.StringId + " renamed to " + nm);
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.Repair.name", ex); }

            try
            {
                if (c.Culture == null)
                {
                    CultureObject cult = null;
                    Settlement f = FirstFief(c);
                    if (f != null) cult = f.Culture;
                    if (cult == null && p != null && p.MapFaction != null) cult = p.MapFaction.Culture;
                    if (cult != null) { c.Culture = cult; changed = true; }
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.Repair.culture", ex); }

            try
            {
                if (c.Banner == null)
                {
                    Banner b = BuildBanner(c.Culture, FirstFief(c));
                    if (b != null) { c.Banner = b; changed = true; IA.Log("IAClan repair: banner rebuilt for " + c.StringId); }
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.Repair.banner", ex); }

            try
            {
                if (c.Kingdom == null && IA.PlayerKingdom != null) { c.Kingdom = IA.PlayerKingdom; changed = true; }
            }
            catch (Exception ex) { IA.LogException("IAClan.Repair.kingdom", ex); }

            try
            {
                if (c.InitialHomeSettlement == null)
                {
                    Settlement f = FirstFief(c) ?? (p != null ? p.HomeSettlement : null);
                    if (f != null) { c.SetInitialHomeSettlement(f); changed = true; }
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.Repair.home", ex); }

            TrySetTier(c);

            try
            {
                if (c.Leader == null)
                {
                    Hero cand = FindMember(c);
                    if (cand != null) { c.SetLeader(cand); changed = true; IA.Log("IAClan repair: leader restored for " + c.StringId); }
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.Repair.leader", ex); }

            return changed;
        }

        private static Hero FindMember(Clan c)
        {
            try
            {
                foreach (Hero h in c.Heroes)
                    if (h != null && IA.IsAliveAndActive(h) && h.Age >= 18f) return h;
            }
            catch { }
            try
            {
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || !IA.IsAliveAndActive(h)) continue;
                    if (IA.GetMeta(h, MetaClan) == c.StringId) return h;
                }
            }
            catch { }
            return null;
        }

        /// <summary>一行体检：几个藩王在镇、几个跋扈、几个无兵、几个缺总督。</summary>
        internal static string StatusLine()
        {
            int total = 0, restive = 0, noParty = 0, noGov = 0, lost = 0;
            try
            {
                Hero p = IA.Player;
                foreach (Hero h in FeoffLords())
                {
                    total++;
                    Settlement f = FeoffOf(h);
                    if (IAMil.IsRestive(h)) restive++;
                    if (h.PartyBelongedTo == null) noParty++;
                    if (f != null && f.Town != null && f.Town.Governor != h) noGov++;
                    if (f == null || (p != null && f.OwnerClan != p.Clan)) lost++;
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.StatusLine", ex); }
            return "藩镇 " + total + " 人（跋扈 " + restive + " · 无兵 " + noParty +
                   " · 未领州事 " + noGov + " · 失地 " + lost + "）";
        }

        internal static string SafeId(Hero h)
        {
            string id = "";
            try { id = h != null ? (h.StringId ?? "") : ""; } catch { }
            if (string.IsNullOrEmpty(id)) return "x";
            var sb = new System.Text.StringBuilder();
            foreach (char ch in id)
                if (char.IsLetterOrDigit(ch) || ch == '_') sb.Append(ch);
                else sb.Append('_');
            return sb.Length == 0 ? "x" : sb.ToString();
        }
    }
}
