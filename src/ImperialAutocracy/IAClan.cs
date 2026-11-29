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
        // 建藩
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
                    party = LordPartyComponent.CreateLordParty(
                        h.CharacterObject.StringId, h, main.Position, 3f, fief, h);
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
            }
            catch (Exception ex) { IA.LogException("IAClan.ActualClan", ex); }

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

        /// <summary>
        /// 读档时把历史上建坏的藩国补齐：族名、文化、旗帜、首府、等级、王国，
        /// 并把「既是藩王又还是玩家伙伴 / 还躺在玩家队伍里」的领主摘干净。
        /// </summary>
        internal static void RepairAll()
        {
            Hero p = IA.Player;
            if (p == null) return;

            int fixedClans = 0;
            try
            {
                foreach (Clan c in Clan.All)
                {
                    if (!IsVassalClan(c)) continue;
                    try { if (RepairOne(c, p)) fixedClans++; }
                    catch (Exception ex) { IA.LogException("IAClan.RepairOne " + (c.StringId ?? "?"), ex); }
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.RepairAll.clans", ex); }

            int movedLords = 0;
            try
            {
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || h == p) continue;
                    if (!IA.HasFlag(h, FlagVassal)) continue;
                    Clan c = h.Clan;
                    if (c == null || c == p.Clan || !IsVassalClan(c)) continue;

                    try
                    {
                        if (h.PartyBelongedTo == MobileParty.MainParty)
                        {
                            DetachFromPlayer(h);
                            movedLords++;
                        }
                        if (h.Occupation != Occupation.Lord) h.SetNewOccupation(Occupation.Lord);
                        if (h.PartyBelongedTo == null)
                        {
                            Settlement f = FirstFief(c) ?? p.HomeSettlement;
                            if (GiveVassalParty(h, c, f) != null) movedLords++;
                        }
                    }
                    catch (Exception ex) { IA.LogException("IAClan.RepairLord " + CleanName(h), ex); }
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.RepairAll.lords", ex); }

            if (fixedClans > 0 || movedLords > 0)
                IA.Log("IAClan repair: " + fixedClans + " clans normalized, " + movedLords + " lords restored.");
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

        /// <summary>一行体检：几个藩国、几个缺族名/旗帜/族长。</summary>
        internal static string StatusLine()
        {
            int total = 0, badName = 0, badBanner = 0, badLeader = 0, badParty = 0, badBond = 0;
            try
            {
                foreach (Clan c in Clan.All)
                {
                    if (!IsVassalClan(c)) continue;
                    total++;
                    if (c.Name == null || string.IsNullOrEmpty(c.Name.ToString())) badName++;
                    if (c.Banner == null) badBanner++;
                    if (c.Leader == null) badLeader++;
                    if (c.Leader != null && c.Leader.PartyBelongedTo == null) badParty++;
                    if (c.Leader != null && c.Leader.CompanionOf != null) badBond++;
                }
            }
            catch (Exception ex) { IA.LogException("IAClan.StatusLine", ex); }
            return "藩国 " + total + "（缺名 " + badName + " · 缺旗 " + badBanner +
                   " · 缺长 " + badLeader + " · 无兵 " + badParty + " · 残伴 " + badBond + "）";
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
