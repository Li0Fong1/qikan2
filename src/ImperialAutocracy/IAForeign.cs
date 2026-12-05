using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.Core;

namespace ImperialAutocracy
{
    /// <summary>
    /// 鸿胪寺：对外邦的议和、宣战、索贡、和亲、通商。
    ///
    /// 为什么需要：此前外交只有引擎自己那套 AI 决策——玩家要么被动挨打，要么在
    /// 「王国」原生界面里点一个和谈，除此之外既不能派使节议和、也不能索贡、
    /// 更没有「通商」这种不打仗也能获利的路子。帝制玩法里鸿胪寺本就是九卿之一，
    /// 这里把它办成实体：每一个外邦占一行，点进去有五种手段，成败按国力与关系算。
    ///
    /// 自有的外交关系（-100..100）与引擎的「交战/和平」并存：引擎决定打不打，
    /// 本系统决定打得顺不顺（议和成算、索贡能否得手、通商岁入多少）。
    /// </summary>
    internal static class IAForeign
    {
        internal const string MenuId = "ia_foreign";
        internal const string TargetId = "ia_foreign_t";
        private const int Slots = 6;

        // 议和赠金 / 和亲聘礼 / 通商周入
        private const int PeaceGift = 5000;
        private const int MarryGift = 8000;
        private const int TradeWeekly = 400;

        private static readonly Random Rng = new Random();

        // ---------------------------------------------------------------
        // 候选外邦（交战者优先，其后按国力降序）
        // ---------------------------------------------------------------

        private static List<Kingdom> _cache = new List<Kingdom>();
        private static int _cacheDay = -99999;

        private static List<Kingdom> Candidates()
        {
            return IA.Safe("Foreign.Candidates", () =>
            {
                Kingdom mine = IA.PlayerKingdom;
                int today = IATick.Today;
                if (mine != null && _cacheDay == today && _cache.Count > 0) return _cache;

                var list = new List<Kingdom>();
                if (mine == null) { _cache = list; return list; }

                var war = new List<Kingdom>();
                var peace = new List<Kingdom>();
                foreach (Kingdom o in Kingdom.All)
                {
                    if (o == null || o == mine) continue;
                    if (o.RulingClan == null) continue;
                    // 已亡之国（无城无兵）不得入鸿胪寺：实测曾出现「兵力 0」的空壳国仍可遣使
                    int st = 0;
                    try { st = o.Settlements != null ? o.Settlements.Count : 0; } catch { }
                    if (st <= 0) continue;
                    bool atWar = false;
                    try { atWar = mine.IsAtWarWith(o); } catch { }
                    // 引擎自行开战时没有起始日，第一次看到交战就地补记，免得永远显示 0 日
                    if (atWar) { Hero hp = IA.Player; if (hp != null && IA.GetInt(hp, Key("fwar_", o)) <= 0) MarkWar(o); }
                    if (atWar) war.Add(o); else peace.Add(o);
                }
                war.Sort((a, b) => Power(b).CompareTo(Power(a)));
                peace.Sort((a, b) => Power(b).CompareTo(Power(a)));
                list.AddRange(war);
                foreach (Kingdom k in peace)
                {
                    if (list.Count >= Slots) break;
                    list.Add(k);
                }
                if (list.Count > Slots) list.RemoveRange(Slots, list.Count - Slots);

                _cache = list;
                _cacheDay = today;
                return list;
            }, new List<Kingdom>());
        }

        internal static void Invalidate()
        {
            _cache = new List<Kingdom>();
            _cacheDay = -99999;
        }

        private static Kingdom At(int idx)
        {
            var l = Candidates();
            return (idx >= 0 && idx < l.Count) ? l[idx] : null;
        }

        private static Kingdom Selected()
        {
            Hero p = IA.Player;
            int i = p != null ? IA.GetInt(p, "fsel") : 0;
            Kingdom k = At(i);
            if (k == null) k = At(0);
            return k;
        }

        private static void Select(int idx)
        {
            Hero p = IA.Player;
            if (p != null) IA.SetInt(p, "fsel", idx);
        }

        // ---------------------------------------------------------------
        // 国力与关系
        // ---------------------------------------------------------------

        private static float Power(Kingdom k)
        {
            if (k == null) return 0f;
            return IA.Safe("Foreign.Power", () =>
            {
                try { return (float)k.CurrentTotalStrength; } catch { }
                return 0f;
            }, 0f);
        }

        private static float MyPower() { return Power(IA.PlayerKingdom); }

        private static string PowerText(float f)
        {
            if (f >= 10000f) return (f / 10000f).ToString("0.0") + " 万";
            if (f >= 1000f) return (f / 1000f).ToString("0.0") + " 千";
            return ((int)f).ToString();
        }

        private static string Key(string prefix, Kingdom k)
        {
            return prefix + (k != null ? k.StringId : "none");
        }

        private static int Rel(Kingdom k)
        {
            Hero p = IA.Player;
            if (p == null || k == null) return 0;
            return IA.GetInt(p, Key("frel_", k));
        }

        private static void SetRel(Kingdom k, int v)
        {
            Hero p = IA.Player;
            if (p == null || k == null) return;
            IA.SetInt(p, Key("frel_", k), Math.Max(-100, Math.Min(100, v)));
        }

        private static void AddRel(Kingdom k, int d) { SetRel(k, Rel(k) + d); }

        private static bool HasTrade(Kingdom k)
        {
            Hero p = IA.Player;
            if (p == null || k == null) return false;
            return IA.GetInt(p, Key("ftrade_", k)) == 1;
        }

        private static bool IsKin(Kingdom k)
        {
            Hero p = IA.Player;
            if (p == null || k == null) return false;
            int day = IA.GetInt(p, Key("fkin_", k));
            return day > 0 && IATick.Today - day < 120;
        }

        /// <summary>
        /// 全部与玩家有契约（通商 / 和亲）的王国。鸿胪寺菜单只展示前 6 国，
        /// 但契约岁入与关系漂移必须覆盖所有签约国，不能受菜单截断影响。
        /// </summary>
        private static List<Kingdom> ContractedKingdoms()
        {
            var list = new List<Kingdom>();
            try
            {
                foreach (Kingdom k in Kingdom.All)
                {
                    if (k == null) continue;
                    if (HasTrade(k) || IsKin(k)) list.Add(k);
                }
            }
            catch (Exception ex) { IA.LogException("Foreign.Contracted", ex); }
            return list;
        }

        private static int WarDays(Kingdom k)
        {
            Hero p = IA.Player;
            if (p == null || k == null) return 0;
            int d = IA.GetInt(p, Key("fwar_", k));
            if (d <= 0) return 0;
            return Math.Max(0, IATick.Today - d);
        }

        private static void MarkWar(Kingdom k)
        {
            Hero p = IA.Player;
            if (p != null && k != null) IA.SetInt(p, Key("fwar_", k), IATick.Today);
        }

        private static void ClearWar(Kingdom k)
        {
            Hero p = IA.Player;
            if (p == null || k == null) return;
            IA.SetInt(p, Key("fwar_", k), 0);
        }

        private static string RelText(int rel)
        {
            if (rel >= 60) return "亲善";
            if (rel >= 20) return "和睦";
            if (rel > -20) return "平淡";
            if (rel > -60) return "冷淡";
            return "敌视";
        }

        private static string NameOf(Kingdom k)
        {
            if (k == null) return "—";
            try
            {
                var n = k.Name;
                if (n != null)
                {
                    string s = n.ToString();
                    if (!string.IsNullOrEmpty(s)) return s;
                }
                return k.StringId;
            }
            catch { return k.StringId; }
        }

        // ---------------------------------------------------------------
        // 菜单
        // ---------------------------------------------------------------

        internal static void Register(CampaignGameStarter starter)
        {
            IA.Safe("Foreign.Register", () =>
            {
                starter.AddGameMenu(MenuId, "鸿胪寺 · 四夷往来",
                    a => IAMenu.RefreshMenu(MenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                Line(starter, MenuId, "ia_for_status", 0, StatusLine);

                for (int i = 0; i < Slots; i++)
                {
                    int idx = i;
                    Line(starter, MenuId, "ia_for_slot" + i, 10 + i, () => SlotLine(idx), () =>
                    {
                        Kingdom k = At(idx);
                        if (k == null) return;
                        Select(idx);
                        IAMenu.Open(TargetId);
                    }, () => At(idx) != null);
                }

                starter.AddGameMenuOption(MenuId, "ia_for_back", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("Foreign.back", () => IAMenu.Open(IAEmpire.MenuId)),
                    true, 99, false, null);

                // ---------- 单国交涉 ----------
                starter.AddGameMenu(TargetId, "鸿胪寺 · 遣使",
                    a => IAMenu.RefreshMenu(TargetId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                Line(starter, TargetId, "ia_for_t_status", 0, TargetStatusLine);

                Line(starter, TargetId, "ia_for_peace", 10,
                    () => "遣使议和（赠金 " + PeaceGift + "，成算 " + PeaceChance() + "%）",
                    () => DoPeace(), () => AtWarWith(Selected()));

                Line(starter, TargetId, "ia_for_peacepay", 11,
                    () => "议和并索岁币（倚战胜之威，彼岁输于我）",
                    () => DoPeaceWithTribute(), () => AtWarWith(Selected()) && PowerRatio() >= 140);

                Line(starter, TargetId, "ia_for_war", 12,
                    () => "遣使绝交 · 宣战（民心 -2）",
                    () => DoDeclareWar(), () => Selected() != null && !AtWarWith(Selected()));

                Line(starter, TargetId, "ia_for_tribute", 13,
                    () => "索贡（岁币，成算 " + TributeChance() + "%）",
                    () => DoTribute(), () => Selected() != null && !AtWarWith(Selected()));

                Line(starter, TargetId, "ia_for_marry", 14,
                    () => "和亲（聘礼 " + MarryGift + " · 关系 +25 · 百日不侵）",
                    () => DoMarry(), () => Selected() != null && !AtWarWith(Selected()) && !IsKin(Selected()));

                Line(starter, TargetId, "ia_for_trade", 15,
                    () => "通商（岁入 +" + TradeWeekly + " 金/周 · 关系 +10）",
                    () => DoTrade(), () => Selected() != null && !AtWarWith(Selected()) && !HasTrade(Selected()));

                starter.AddGameMenuOption(TargetId, "ia_for_t_back", "返回鸿胪寺",
                    IAMenu.Cond(() => true), IAMenu.Act("Foreign.tback", () => IAMenu.Open(MenuId)),
                    true, 99, false, null);
            });
        }

        /// <summary>一行（可选是否可点）。</summary>
        private static void Line(CampaignGameStarter starter, string menuId, string optId, int order,
                                 Func<string> text, Action onClick = null, Func<bool> show = null)
        {
            IAMenu.Text(optId, text);
            starter.AddGameMenuOption(menuId, optId, " ",
                IAMenu.Cond(() => IA.Player != null && !string.IsNullOrEmpty(text()) && (show == null || show())),
                IAMenu.Act("Foreign.row." + optId, () => { if (onClick != null) onClick(); }),
                false, order, false, null);
        }

        // ---------------------------------------------------------------
        // 文本
        // ---------------------------------------------------------------

        internal static string StatusLine()
        {
            return IA.Safe("Foreign.Status", () =>
            {
                Kingdom mine = IA.PlayerKingdom;
                if (mine == null) return "尚未立国，鸿胪寺无使可遣。";
                var list = Candidates();
                if (list.Count == 0) return "四邻皆平，无邦可通。";
                int war = 0, trade = 0, kin = 0;
                foreach (Kingdom k in list)
                {
                    bool atWar = false;
                    try { atWar = mine.IsAtWarWith(k); } catch { }
                    if (atWar) war++;
                    if (HasTrade(k)) trade++;
                    if (IsKin(k)) kin++;
                }
                return "外邦 " + list.Count + " 国 ｜ 交战 " + war + " · 通商 " + trade + " · 姻亲 " + kin +
                       " ｜ 我国兵力 " + PowerText(MyPower());
            }, "");
        }

        private static string SlotLine(int idx)
        {
            return IA.Safe("Foreign.Slot", () =>
            {
                Kingdom k = At(idx);
                if (k == null) return "";
                Kingdom mine = IA.PlayerKingdom;
                bool atWar = false;
                try { atWar = mine != null && mine.IsAtWarWith(k); } catch { }
                int rel = Rel(k);
                var sb = new System.Text.StringBuilder();
                sb.Append(idx + 1).Append(". ").Append(NameOf(k));
                sb.Append(atWar ? " · 交战" : " · 和平");
                if (atWar && WarDays(k) > 0) sb.Append(WarDays(k)).Append(" 日");
                sb.Append(" · 兵力 ").Append(PowerText(Power(k)));
                sb.Append(" · 关系 ").Append(rel).Append('（').Append(RelText(rel)).Append('）');
                if (HasTrade(k)) sb.Append(" · 通商");
                if (IsKin(k)) sb.Append(" · 姻亲");
                return sb.ToString();
            }, "");
        }

        private static string TargetStatusLine()
        {
            return IA.Safe("Foreign.TStatus", () =>
            {
                Kingdom k = Selected();
                if (k == null) return "未择外邦。";
                Kingdom mine = IA.PlayerKingdom;
                bool atWar = false;
                try { atWar = mine != null && mine.IsAtWarWith(k); } catch { }
                int rel = Rel(k);
                var sb = new System.Text.StringBuilder();
                sb.Append(NameOf(k)).Append(" ｜ ").Append(atWar ? "交战" : "和平");
                if (atWar && WarDays(k) > 0) sb.Append("（").Append(WarDays(k)).Append(" 日）");
                sb.Append(" ｜ 关系 ").Append(rel).Append('（').Append(RelText(rel)).Append('）');
                float mp = MyPower(), ep = Power(k);
                sb.Append(" ｜ 兵力 我 ").Append(PowerText(mp)).Append(" : 彼 ").Append(PowerText(ep));
                if (ep > 0f) sb.Append("（").Append((mp / ep).ToString("0.0")).Append(" 倍）");
                return sb.ToString();
            }, "");
        }

        // ---------------------------------------------------------------
        // 成算
        // ---------------------------------------------------------------

        private static bool AtWarWith(Kingdom k)
        {
            Kingdom mine = IA.PlayerKingdom;
            if (mine == null || k == null) return false;
            bool w = false;
            try { w = mine.IsAtWarWith(k); } catch { }
            return w;
        }

        private static int PowerRatio()
        {
            Kingdom k = Selected();
            float ep = Power(k);
            if (ep <= 1f) return 300;
            return (int)(MyPower() * 100f / ep);
        }

        private static int PeaceChance()
        {
            return IA.Safe("Foreign.PeaceChance", () =>
            {
                Kingdom k = Selected();
                if (k == null) return 0;
                int c = 45 + Rel(k) / 4 + Math.Min(25, WarDays(k));
                int ratio = PowerRatio();
                if (ratio >= 200) c += 25;
                else if (ratio >= 130) c += 12;
                else if (ratio < 70) c -= 20;
                if (IsKin(k)) c += 10;
                return Math.Max(5, Math.Min(95, c));
            }, 0);
        }

        private static int TributeChance()
        {
            return IA.Safe("Foreign.TributeChance", () =>
            {
                Kingdom k = Selected();
                if (k == null) return 0;
                int c = 20 + (PowerRatio() - 100) / 3 - Rel(k) / 3;
                return Math.Max(3, Math.Min(90, c));
            }, 0);
        }

        // ---------------------------------------------------------------
        // 动作
        // ---------------------------------------------------------------

        private static bool TakeGold(int cost)
        {
            Hero p = IA.Player;
            if (p == null) return false;
            if (p.Gold < cost) { IA.Notify("国库不足 " + cost + " 金，使节不能空手而去。"); return false; }
            try { p.ChangeHeroGold(-cost); } catch (Exception ex) { IA.LogException("Foreign.TakeGold", ex); return false; }
            return true;
        }

        private static void DoPeace()
        {
            IA.Safe("Foreign.Peace", () =>
            {
                Kingdom k = Selected();
                if (k == null || !AtWarWith(k)) return;
                if (!TakeGold(PeaceGift)) return;
                int chance = PeaceChance();
                int roll = Rng.Next(100);
                if (roll < chance)
                {
                    try { MakePeaceAction.Apply(IA.PlayerKingdom, k); } catch (Exception ex) { IA.LogException("Foreign.MakePeace", ex); }
                    ClearWar(k);
                    AddRel(k, 25);
                    Invalidate();
                    ImperialCabinetBehavior.AdjustMinxin(+2);
                    IA.Notify("鸿胪寺奏：与大" + NameOf(k) + "议和已成，边境罢兵。");
                    ImperialDynastyBehavior.Annal("遣使议和，与" + NameOf(k) + "罢兵通好");
                    IA.Log("Foreign peace ok " + NameOf(k) + " roll=" + roll + "/" + chance);
                }
                else
                {
                    AddRel(k, -5);
                    IA.Notify("鸿胪寺奏：使者为大" + NameOf(k) + "所拒，和议不成（成算 " + chance + "%）。");
                    IA.Log("Foreign peace fail " + NameOf(k) + " roll=" + roll + "/" + chance);
                }
            });
        }

        /// <summary>战胜之国可逼和索岁币：由对方按日输金，九十日为期。</summary>
        private static void DoPeaceWithTribute()
        {
            IA.Safe("Foreign.PeacePay", () =>
            {
                Kingdom k = Selected();
                if (k == null || !AtWarWith(k)) return;
                Kingdom mine = IA.PlayerKingdom;
                if (mine == null) return;
                float ep = Power(k);
                int daily = Math.Max(50, Math.Min(3000, (int)(ep / 40f)));
                try { MakePeaceAction.ApplyByKingdomDecision(k, mine, daily, 90); }
                catch (Exception ex)
                {
                    IA.LogException("Foreign.PeacePay", ex);
                    IA.Notify("和议文书未能送达，使节无功而返。");
                    return;
                }
                ClearWar(k);
                AddRel(k, 10);
                Invalidate();
                ImperialCabinetBehavior.AdjustMinxin(+3);
                IA.Notify("鸿胪寺奏：" + NameOf(k) + "请和，岁输 " + daily + " 金，期九十日。");
                ImperialDynastyBehavior.Annal(NameOf(k) + "请和，岁输岁币 " + daily + " 金");
                IA.Log("Foreign peace+tribute " + NameOf(k) + " daily=" + daily);
            });
        }

        private static void DoDeclareWar()        {
            IA.Safe("Foreign.War", () =>
            {
                Kingdom k = Selected();
                if (k == null || AtWarWith(k)) return;
                if (IsKin(k))
                {
                    IA.Notify("姻亲之国，遽然加兵恐失天下人心；请先待姻期届满。");
                    return;
                }
                try { DeclareWarAction.ApplyByKingdomDecision(IA.PlayerKingdom, k); }
                catch (Exception ex)
                {
                    IA.LogException("Foreign.DeclareWar", ex);
                    IA.Notify("宣战失败：外交文书未能送达。");
                    return;
                }
                MarkWar(k);
                AddRel(k, -40);
                Invalidate();
                ImperialCabinetBehavior.AdjustMinxin(-2);
                IA.Notify("诏书下：与" + NameOf(k) + "绝交宣战。");
                ImperialDynastyBehavior.Annal("下诏与" + NameOf(k) + "绝交，兴兵问罪");
                IA.Log("Foreign war declared " + NameOf(k));
            });
        }

        private static void DoTribute()
        {
            IA.Safe("Foreign.Tribute", () =>
            {
                Kingdom k = Selected();
                if (k == null || AtWarWith(k)) return;
                int chance = TributeChance();
                int roll = Rng.Next(100);
                if (roll < chance)
                {
                    float ep = Power(k);
                    int gold = Math.Max(2000, Math.Min(300000, (int)(ep * 6f)));
                    Hero p = IA.Player;
                    if (p != null) { try { p.ChangeHeroGold(gold); } catch (Exception ex) { IA.LogException("Foreign.Tribute.gold", ex); } }
                    AddRel(k, -20);
                    ImperialCabinetBehavior.AdjustMinxin(+1);
                    IA.Notify("鸿胪寺奏：" + NameOf(k) + "畏威纳贡，得岁币 " + gold + " 金。");
                    ImperialDynastyBehavior.Annal(NameOf(k) + "纳贡，" + gold + " 金入国库");
                    IA.Log("Foreign tribute ok " + NameOf(k) + " gold=" + gold);
                }
                else
                {
                    // 索贡被拒只当外交失礼：关系 -10、民心 -1，不至于一开口就成死敌
                    AddRel(k, -10);
                    ImperialCabinetBehavior.AdjustMinxin(-1);
                    IA.Notify("鸿胪寺奏：" + NameOf(k) + "拒不纳贡，使者见辱而归。");
                    IA.Log("Foreign tribute fail " + NameOf(k));
                }
            });
        }

        private static void DoMarry()
        {
            IA.Safe("Foreign.Marry", () =>
            {
                Kingdom k = Selected();
                if (k == null || AtWarWith(k)) return;
                if (IsKin(k)) { IA.Notify("已结姻亲，不必再议。"); return; }
                if (!TakeGold(MarryGift)) return;
                Hero p = IA.Player;
                if (p != null) IA.SetInt(p, Key("fkin_", k), IATick.Today);
                AddRel(k, 25);
                IA.Notify("鸿胪寺奏：与" + NameOf(k) + "结为姻亲，互不侵犯。");
                ImperialDynastyBehavior.Annal("与" + NameOf(k) + "结姻亲之好");
                IA.Log("Foreign marry " + NameOf(k));
            });
        }

        private static void DoTrade()
        {
            IA.Safe("Foreign.Trade", () =>
            {
                Kingdom k = Selected();
                if (k == null || AtWarWith(k)) return;
                if (HasTrade(k)) { IA.Notify("已立通商之约。"); return; }
                Hero p = IA.Player;
                if (p != null) IA.SetInt(p, Key("ftrade_", k), 1);
                AddRel(k, 10);
                IA.Notify("鸿胪寺奏：与" + NameOf(k) + "立通商之约，每周得税 " + TradeWeekly + " 金。");
                ImperialDynastyBehavior.Annal("与" + NameOf(k) + "开边通商");
                IA.Log("Foreign trade " + NameOf(k));
            });
        }

        // ---------------------------------------------------------------
        // 日结：通商岁入、关系自然漂移
        // ---------------------------------------------------------------

        internal static void OnDaily()
        {
            IA.Safe("Foreign.OnDaily", () =>
            {
                Hero p = IA.Player;
                Kingdom mine = IA.PlayerKingdom;
                if (p == null || mine == null) return;

                // 通商：每七日一结（遍历全部签约国，不受菜单 6 国截断）
                if (IATick.OncePerDay("foreign.trade") && IATick.Today % 7 == 0)
                {
                    int income = 0, n = 0;
                    foreach (Kingdom k in ContractedKingdoms())
                    {
                        if (k == null || AtWarWith(k)) continue;
                        if (!HasTrade(k)) continue;
                        income += TradeWeekly;
                        n++;
                    }
                    if (income > 0)
                    {
                        try { p.ChangeHeroGold(income); } catch (Exception ex) { IA.LogException("Foreign.tradeIncome", ex); }
                        IABudget.Add("trade", income);   // 通商岁入须入度支 trade 项，否则账本该项永远为 0
                        IA.Log("Foreign trade income " + income + " from " + n + " 国");
                    }
                }

                // 关系自然漂移：每 15 日向 0 靠 2 点，免得一次和亲永久亲善（遍历全部签约国）
                if (IATick.OncePerDay("foreign.drift") && IATick.Today % 15 == 0)
                {
                    foreach (Kingdom k in ContractedKingdoms())
                    {
                        int rel = Rel(k);
                        if (rel > 0) AddRel(k, -2);
                        else if (rel < 0) AddRel(k, +2);
                    }
                }

                // 交战日计数：引擎自己开战时我们也要有个起始日
                foreach (Kingdom k in Candidates())
                {
                    if (k == null) continue;
                    bool atWar = AtWarWith(k);
                    int mark = IA.GetInt(p, Key("fwar_", k));
                    if (atWar && mark <= 0) MarkWar(k);
                    else if (!atWar && mark > 0) ClearWar(k);
                }
            });
        }
    }
}
