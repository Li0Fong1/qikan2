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

        internal static bool InFamily(Hero h)
        {
            Hero p = IA.Player;
            return h != null && p != null && p.Clan != null && h.Clan == p.Clan;
        }

        /// <summary>
        /// 此人能否归入本家宗籍：本家子弟、在野之人、或只剩一丁可夺宗的小族之长。
        /// 族中尚有多人的别家领主夺不过来，界面就不该把他列进候选。
        /// </summary>
        internal static bool CanJoinFamily(Hero h, Hero p = null)
        {
            if (p == null) p = IA.Player;
            if (h == null || p == null || p.Clan == null) return false;
            if (h.Clan == p.Clan) return true;
            if (h.Clan == null || h.IsWanderer) return true;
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
                    if (h == null || h == p || !IA.IsAliveAndActive(h)) continue;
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
                    if (h != null && IA.IsAliveAndActive(h) && h.Age >= 18f && !h.IsDisabled) n++;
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
        private static readonly object DeathMarkNone = DeathMarkPi != null && DeathMarkPi.PropertyType != null
            ? Enum.ToObject(DeathMarkPi.PropertyType, 0) : null;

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
                    h.Clan = p.Clan;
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
            if (h.Age < 18f) { reason = "未成年"; return false; }
            if (h == p) { reason = "朕躬不封"; return false; }

            Clan fam = p.Clan;

            // 1) 归宗：伙伴/在野/外臣一并收入本家；外臣须<b>全族归宗</b>，
            //    不拆散别人家，也不留任何人在旧族（引擎销族会杀人）。
            if (h.Clan != fam)
            {
                Clan old = h.Clan;
                try
                {
                    DetachFromPlayer(h);
                    if (h.Occupation != Occupation.Lord) h.SetNewOccupation(Occupation.Lord);
                    h.Clan = fam;                      // setter 会走 OnLordRemoved / OnLordAdded
                    if (old != null && old != fam) AbsorbClan(old, p);
                }
                catch (Exception ex)
                {
                    IA.LogException("IAClan.KinEnfeoff.join", ex);
                    reason = "归宗失败：" + ex.GetType().Name;
                    return false;
                }
            }
            else
            {
                // 本家子弟：从御营名册里移出，才能出镇。
                DetachFromPlayer(h);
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
            try { h.Clan = c; }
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
                const int Target = 36;
                int have = party.MemberRoster.TotalManCount;
                if (have >= Target) return;

                CultureObject cult = c != null ? c.Culture : null;
                CharacterObject basic = cult != null ? cult.BasicTroop : null;
                if (basic == null && c != null) basic = c.BasicTroop;
                CharacterObject elite = cult != null ? cult.EliteBasicTroop : null;

                int need = Target - have;
                int eliteCount = elite != null ? need / 3 : 0;
                int basicCount = need - eliteCount;

                if (basic != null && basicCount > 0)
                    party.MemberRoster.AddToCounts(basic, basicCount, false, 0, 0, true, -1);
                if (elite != null && eliteCount > 0)
                    party.MemberRoster.AddToCounts(elite, eliteCount, false, 0, 0, true, -1);
            }
            catch (Exception ex) { IA.LogException("IAClan.FillTroops", ex); }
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
        /// 读档自愈：
        ///   0) 本家亡者复活归宗——旧版销族误杀的儿女孙辈，一律复活送回本家；
        ///   1) 旧制下误建的独立藩国一律<b>全族归宗</b>——人回本家、地回本家、空族销毁；
        ///   2) 藩王补藩地标记、Occupation、出镇之兵，并确保不在御营名册里；
        ///   3) 漏旗的旧族补旗补名（仅对少数无法归宗的残族）。
        /// </summary>
        internal static void RepairAll()
        {
            if (_repairDone) return;
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return;
            _repairDone = true;

            int revived = ResurrectFamily(p);
            int rosterFixed = FixRoyalRoster(p);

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

            // 无队家人落位：在世成年、无队伍、不在牢、不作总督的族人，
            // 一律配一支家族队伍落到地图上，杜绝「名存实亡」的失踪状态。
            // 扫描面双保险：引擎的 AllAliveHeroes 漏掉「未生成/流亡」状态的族人，
            // 故再扫一遍 Clan.Heroes（族谱名单），两处并集才是完整的家人。
            int placed = 0;
            try
            {
                var scanned = new HashSet<Hero>();
                var candidates = new List<Hero>();
                try
                {
                    foreach (Hero h in Hero.AllAliveHeroes)
                        if (h != null && h != p && h.Clan == p.Clan && scanned.Add(h)) candidates.Add(h);
                }
                catch (Exception ex) { IA.LogException("IAClan.RepairAll.place.all", ex); }
                try
                {
                    foreach (Hero h in p.Clan.Heroes)
                        if (h != null && h != p && h.Clan == p.Clan && scanned.Add(h)) candidates.Add(h);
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
                            h.ChangeState(Hero.CharacterStates.Active);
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

                    if (GiveVassalParty(h, p.Clan, home) != null)
                    {
                        placed++;
                        IA.Log("IAClan: placed idle family lord " + CleanName(h) + " with a party at " + (home != null ? home.Name.ToString() : "?"));
                    }
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.RepairAll.place", ex); }

            if (revived > 0 || absorbed > 0 || fixedClans > 0 || restored > 0 || lapsed > 0 || placed > 0 || rosterFixed > 0)
                IA.Log("IAClan repair: " + revived + " family members resurrected, " +
                       absorbed + " old clans absorbed into family, " +
                       fixedClans + " clans normalized, " + restored + " feoff lords restored, " +
                       lapsed + " lapsed, " + placed + " idle lords placed, " +
                       rosterFixed + " roster refs fixed.");
        }

        /// <summary>
        /// 召回子嗣随驾：把所有在世成年儿女收回御营——削其藩镇、解散其队伍、
        /// 结伙伴之契、收入玩家队伍名册，从此随驾同行。返回召回人数。
        /// </summary>
        internal static int RecallChildren()
        {
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return 0;

            var kids = new List<Hero>();
            try { foreach (Hero k in p.Children) if (k != null && k.IsAlive) kids.Add(k); }
            catch (Exception ex) { IA.LogException("IAClan.Recall.scan", ex); }
            try
            {
                foreach (Hero h in p.Clan.Heroes)
                    if (h != null && h.IsAlive && h.Clan == p.Clan && !kids.Contains(h)) kids.Add(h);
            }
            catch (Exception ex) { IA.LogException("IAClan.Recall.scanclan", ex); }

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

                    // 3) 结伙伴之契；随后走引擎标准入队动作——它会把
                    //    PartyBelongedTo、御营名册、事件一并同步好。绝不手动硬塞名册。
                    try { AddCompanionAction.Apply(p.Clan, h); }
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

                    try { h.ChangeState(Hero.CharacterStates.Active); }
                    catch (Exception ex) { IA.LogException("IAClan.Resurrect.state " + CleanName(h), ex); continue; }
                    ClearDeathMark(h);

                    if (h.Clan != p.Clan)
                    {
                        try { h.Clan = p.Clan; }
                        catch (Exception ex) { IA.LogException("IAClan.Resurrect.clan " + CleanName(h), ex); }
                    }
                    try { if (h.Occupation != Occupation.Lord) h.SetNewOccupation(Occupation.Lord); }
                    catch { }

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
