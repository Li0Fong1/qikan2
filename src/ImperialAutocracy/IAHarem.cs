using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace ImperialAutocracy
{
    /// <summary>
    /// 后宫：把「妃嫔」从一串数字变成会争宠、会怀孕、会流产、会拉外戚、会为儿子夺嫡的人。
    ///
    /// 原先只有「皇嗣生育」这一个被动流程（宗室子女自动生），后宫本身是空的：
    /// 既不能选秀，也没有恩宠、位号、争斗，更没有外戚与夺嫡。这里补成一条完整链：
    ///   选秀 → 临幸（有孕）→ 怀胎三十日 → 分娩（真生成 Hero 子女）→ 抚育
    ///   并在其中穿插：流产、早夭、外戚求官、两妃争宠、诸子夺嫡——每一件都要玩家裁决。
    ///
    /// 所有状态存玩家 meta（hrem 名册）与妃嫔本人 meta（hrank/hfav/hpreg）。
    /// </summary>
    internal static class IAHarem
    {
        internal const string MenuId = "ia_harem";
        internal const string OneId = "ia_harem_one";

        private const int MaxConcubines = 6;
        private const int SelectCost = 800;
        private const int GestationDays = 30;

        internal static readonly string[] RankNames = { "才人", "美人", "婕妤", "昭仪", "贵妃", "皇后" };

        // ==================================================================
        // 名册
        // ==================================================================

        internal static List<Hero> Roster()
        {
            return IA.Safe("Harem.Roster", () =>
            {
                var list = new List<Hero>();
                Hero p = IA.Player;
                if (p == null) return list;
                string raw = IA.GetMeta(p, "hrem") ?? "";
                foreach (string item in raw.Split('^'))
                {
                    if (string.IsNullOrEmpty(item)) continue;
                    string[] f = item.Split('~');
                    if (f.Length < 1) continue;
                    Hero h = Hero.Find(f[0]);
                    if (h == null || !h.IsAlive) continue;
                    list.Add(h);
                }
                return list;
            }, new List<Hero>());
        }

        private static void SaveRoster(List<Hero> list)
        {
            Hero p = IA.Player;
            if (p == null) return;
            var parts = new List<string>();
            foreach (Hero h in list)
            {
                if (h == null) continue;
                parts.Add((h.StringId ?? "") + "~" + IA.GetInt(h, "hrank") + "~" + IATick.Today);
            }
            IA.SetMeta(p, "hrem", string.Join("^", parts.ToArray()));
        }

        private static void AddToRoster(Hero h)
        {
            var list = Roster();
            if (list.Contains(h)) return;
            // 满员时不再静默挤掉末位（旧版 RemoveAt 会把仍有位号的妃嫔踢出名册，
            // 她却还留着 hrank/恩宠，成了「册上有位、后宫无此人」的幽灵）。
            if (list.Count >= MaxConcubines) return;
            list.Add(h);
            SaveRoster(list);
        }

        private static void RemoveFromRoster(Hero h)
        {
            var list = Roster();
            list.RemoveAll(x => x == h);
            SaveRoster(list);
        }

        /// <summary>人名（EncyclopediaText 是元数据载体，绝不能拿来显示）。</summary>
        private static string N(Hero h)
        {
            try { return h != null && h.Name != null ? h.Name.ToString() : ""; }
            catch { return ""; }
        }

        private static int RankOf(Hero h) { return Math.Max(0, Math.Min(5, IA.GetInt(h, "hrank"))); }
        private static int FavorOf(Hero h) { return Math.Max(0, Math.Min(100, IA.GetInt(h, "hfav", 50))); }
        private static void SetFavor(Hero h, int v) { IA.SetInt(h, "hfav", Math.Max(0, Math.Min(100, v))); }

        private static bool Pregnant(Hero h) { return IA.GetInt(h, "hpreg") > 0; }

        private static int MonthOf(Hero h)
        {
            int d = IA.GetInt(h, "hpreg");
            if (d <= 0) return 0;
            return Math.Max(1, (IATick.Today - d) / 3 + 1);
        }

        private static int ChildCountOf(Hero h)
        {
            return IA.Safe("Harem.ChildCount", () =>
            {
                if (h == null) return 0;
                int n = 0;
                try { foreach (Hero c in h.Children) if (c != null && c.IsAlive) n++; } catch { }
                return n;
            }, 0);
        }

        /// <summary>安全加技能：不越过 100，也不让异常冒出。</summary>
        private static void TryAddSkill(Hero h, SkillObject skill, int add)
        {
            IA.Safe("Harem.AddSkill", () =>
            {
                if (h == null || skill == null || add == 0) return;
                int v = h.GetSkillValue(skill) + add;
                h.SetSkillValue(skill, Math.Max(0, Math.Min(100, v)));
            });
        }

        // ==================================================================
        // 选秀
        // ==================================================================

        private static void SelectGirl()
        {
            IA.Safe("Harem.Select", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return;
                if (Roster().Count >= MaxConcubines) { IA.Notify("后宫已满六人，须先遣出。"); return; }
                if (p.Gold < SelectCost) { IA.Notify("选秀需 " + SelectCost + " 金。"); return; }

                CharacterObject template = null;
                try { template = CharacterObject.CreateFrom(p.Clan.BasicTroop, null); } catch { }
                if (template == null) { IA.Notify("选秀未成。"); return; }

                Hero hero = null;
                bool ok = false;
                try
                {
                    string id = "ia_fei_" + IATick.Today + "_" + MBRandom.RandomInt(999999);
                    ok = HeroCreator.CreateBasicHero(id, template, out hero, true);
                }
                catch (Exception ex) { IA.LogException("Harem.Create", ex); }
                if (!ok || hero == null) { IA.Notify("选秀未成：礼部失仪。"); return; }

                p.ChangeHeroGold(-SelectCost);
                try { hero.IsFemale = true; } catch { }
                string full = IA.RandomChineseName();
                IAHeroNames.Stamp(hero, full);
                try { IAClan.JoinFamilyByMarriage(hero); } catch { }
                try { hero.SetNewOccupation(Occupation.Lord); } catch { }
                try
                {
                    hero.SetSkillValue(DefaultSkills.Charm, 55 + MBRandom.RandomInt(40));
                    hero.SetSkillValue(DefaultSkills.Steward, 40 + MBRandom.RandomInt(40));
                }
                catch { }

                IA.SetInt(hero, "hrank", 0);
                IA.SetInt(hero, "hfav", 45 + MBRandom.RandomInt(20));
                AddToRoster(hero);

                IA.Notify("选秀得女 " + full + "，册为才人。");
                ImperialDynastyBehavior.Annal("选秀纳" + full + "为才人。");
                IA.Log("Harem select: " + full + " id=" + hero.StringId);
            });
        }

        // ==================================================================
        // 临幸 / 赏赐 / 晋位 / 遣出
        // ==================================================================

        private static void Sleep(Hero h)
        {
            IA.Safe("Harem.Sleep", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null) return;
                if (!IATick.OncePerDay("harem.sleep")) { IA.Notify("今日已过，宜养精蓄锐。"); return; }

                SetFavor(h, FavorOf(h) + 4);
                if (Pregnant(h)) { IA.Notify(RankNames[RankOf(h)] + "已有身孕，宜静养。"); return; }

                // 恩宠直接决定子嗣：位分越高、恩宠越隆，成孕概率越大；帝王年迈则递减。
                int chance = 18 + FavorOf(h) / 5 + RankOf(h) * 2;
                if (p.Age > 55) chance -= 15;
                if (MBRandom.RandomInt(100) < chance)
                {
                    IA.SetInt(h, "hpreg", IATick.Today);
                    IA.Notify(RankNames[RankOf(h)] + N(h) + "有孕，太医院请脉确认。");
                    ImperialDynastyBehavior.Annal(RankNames[RankOf(h)] + N(h) + "有孕。");
                    IA.Log("Harem pregnant: " + h.StringId + " fav=" + FavorOf(h) + " chance=" + chance);
                }
                else
                {
                    IA.Notify("临幸" + RankNames[RankOf(h)] + N(h) + "，未有喜讯。");
                }
            });
        }

        private static void Reward(Hero h)
        {
            IA.Safe("Harem.Reward", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null) return;
                if (p.Gold < 500) { IA.Notify("赏赐需 500 金。"); return; }
                p.ChangeHeroGold(-500);
                IABudget.Add("harem", 500);
                SetFavor(h, FavorOf(h) + 12);
                IA.Rel(h, 10);
                IA.Notify("赏" + RankNames[RankOf(h)] + N(h) + "金帛，恩宠渐隆（" + FavorOf(h) + "）。");
            });
        }

        private static void Promote(Hero h)
        {
            IA.Safe("Harem.Promote", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null) return;
                int r = RankOf(h);
                if (r >= 5) { IA.Notify("已居中宫，无可再加。"); return; }
                // 皇后独此一位：晋升前先查中宫是否已有人，或朕已有正妻；有则不许再册。
                if (r + 1 >= 5)
                {
                    bool hasQueen = false;
                    foreach (Hero w in Roster())
                    {
                        if (w != null && w != h && RankOf(w) >= 5) { hasQueen = true; break; }
                    }
                    if (hasQueen || p.Spouse != null)
                    {
                        IA.Notify("中宫已有所属（或朕已有正妻），不可再册皇后。");
                        return;
                    }
                }
                int cost = 1200 * (r + 1);
                if (FavorOf(h) < 40 + r * 8) { IA.Notify("恩宠未至（需 " + (40 + r * 8) + "），恐难服众。"); return; }
                if (p.Gold < cost) { IA.Notify("晋位需 " + cost + " 金。"); return; }
                p.ChangeHeroGold(-cost);
                IA.SetInt(h, "hrank", r + 1);
                IA.Rel(h, 15);
                IA.Notify(RankNames[r] + N(h) + "晋为" + RankNames[r + 1] + "。");
                ImperialDynastyBehavior.Annal("晋" + N(h) + "为" + RankNames[r + 1] + "。");
            });
        }

        private static void Expel(Hero h)
        {
            IA.Safe("Harem.Expel", () =>
            {
                Hero p = IA.Player;
                if (p == null || h == null) return;
                string rankName = RankNames[RankOf(h)];
                IA.Rel(h, -40);
                RemoveFromRoster(h);
                // 出宫后不再入后宫名册：清掉位号/恩宠/外戚标记，身份退回在野（仍留在玩家家族）。
                IA.DropMeta(h, "hrank");
                IA.DropMeta(h, "hfav");
                IA.DropMeta(h, "hkin");
                try { if (h.Occupation == Occupation.Lord) h.SetNewOccupation(Occupation.Wanderer); }
                catch (Exception ex) { IA.LogException("Harem.Expel.occupation", ex); }
                ImperialCabinetBehavior.AdjustMinxin(-1);
                IA.Notify(rankName + N(h) + "出宫归家，宫闱侧目。");
                ImperialDynastyBehavior.Annal("遣" + N(h) + "出宫。");
            });
        }

        // ==================================================================
        // 分娩
        // ==================================================================

        private static void DeliverAll()
        {
            Hero p = IA.Player;
            if (p == null) return;
            foreach (Hero h in Roster())
            {
                if (!Pregnant(h)) continue;
                int day = IA.GetInt(h, "hpreg");
                if (IATick.Today < day + GestationDays) continue;
                Deliver(h);
            }
        }

        private static void Deliver(Hero mother)
        {
            IA.Safe("Harem.Deliver", () =>
            {
                Hero p = IA.Player;
                if (p == null || mother == null) return;
                bool female = MBRandom.RandomFloat < 0.5f;
                Hero baby = null;
                try { baby = HeroCreator.DeliverOffSpring(mother, p, female); }
                catch (Exception ex) { IA.LogException("Harem.Deliver", ex); }
                IA.DropMeta(mother, "hpreg");
                if (baby == null) { IA.Notify("分娩不顺，母子未保。"); return; }

                try
                {
                    IAHeroNames.NameNewborn(baby);
                    if (baby.Clan != p.Clan) IAClan.SafeChangeClan(baby, p.Clan);
                    if (!mother.Children.Contains(baby)) mother.Children.Add(baby);
                    if (!p.Children.Contains(baby)) p.Children.Add(baby);
                    // 生母得宠则教养更厚：皇子皇女的资质随生母恩宠与位分提高。
                    int bonus = FavorOf(mother) / 20 + RankOf(mother);
                    if (bonus > 0)
                    {
                        TryAddSkill(baby, DefaultSkills.Charm, bonus);
                        TryAddSkill(baby, DefaultSkills.Steward, bonus);
                        if (!baby.IsFemale) TryAddSkill(baby, DefaultSkills.Leadership, bonus);
                    }
                }
                catch (Exception ex) { IA.LogException("Harem.Deliver.bind", ex); }

                SetFavor(mother, FavorOf(mother) + 10);
                IA.Notify(RankNames[RankOf(mother)] + N(mother) + "诞下" +
                          (baby.IsFemale ? "皇女" : "皇子") + " " + N(baby) + "。");
                ImperialDynastyBehavior.Annal(RankNames[RankOf(mother)] + N(mother) +
                                              "诞" + (baby.IsFemale ? "皇女" : "皇子") + N(baby) + "。");
                IA.Log("Harem birth: mother=" + mother.StringId + " baby=" + baby.StringId);
            });
        }

        // ==================================================================
        // 事件链
        // ==================================================================

        private static string PendingEvent()
        {
            Hero p = IA.Player;
            if (p == null) return null;
            string raw = IA.GetMeta(p, "hrev");
            return string.IsNullOrEmpty(raw) ? null : raw;
        }

        private static void SetEvent(string kind, Hero a, Hero b)
        {
            Hero p = IA.Player;
            if (p == null) return;
            IA.SetMeta(p, "hrev", kind + "|" + (a != null ? a.StringId : "") + "|" + (b != null ? b.StringId : ""));
        }

        private static void ClearEvent()
        {
            Hero p = IA.Player;
            if (p != null) IA.DropMeta(p, "hrev");
        }

        /// <summary>是否有待裁的宫闱事（帝国总览待办行用）。</summary>
        internal static bool HasPendingEvent()
        {
            return PendingEvent() != null;
        }

        /// <summary>每 20 日掷一次事件；有未决事件时不再新开。</summary>
        private static void RollEvent()
        {
            IA.Safe("Harem.Roll", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                if (PendingEvent() != null) return;
                if (IATick.Today % 20 != 0) return;

                var list = Roster();
                if (list.Count == 0) return;

                // 1) 早夭：三岁以下的皇子皇女
                var infants = new List<Hero>();
                foreach (Hero m in list)
                {
                    try
                    {
                        foreach (Hero c in m.Children)
                            if (c != null && c.IsAlive && c.Age < 3f) infants.Add(c);
                    }
                    catch { }
                }
                if (infants.Count > 0 && MBRandom.RandomFloat < 0.22f)
                {
                    Hero baby = infants[MBRandom.RandomInt(infants.Count)];
                    string nm = N(baby);
                    try { KillCharacterAction.ApplyByOldAge(baby, true); } catch (Exception ex) { IA.LogException("Harem.Infant", ex); }
                    ImperialCabinetBehavior.AdjustMinxin(-2);
                    IA.Notify("皇嗣" + nm + "夭折，宫中缟素，民心 -2。");
                    ImperialDynastyBehavior.Annal("皇嗣" + nm + "早夭。");
                    return;
                }

                // 2) 流产：有孕而恩宠薄者
                var preg = list.Where(Pregnant).ToList();
                if (preg.Count > 0)
                {
                    Hero m = preg[MBRandom.RandomInt(preg.Count)];
                    if (FavorOf(m) < 45 && MBRandom.RandomFloat < 0.35f)
                    {
                        IA.DropMeta(m, "hpreg");
                        SetFavor(m, FavorOf(m) - 15);
                        ImperialCabinetBehavior.AdjustMinxin(-1);
                        IA.Notify(RankNames[RankOf(m)] + N(m) + "小产，太医院请罪。");
                        ImperialDynastyBehavior.Annal(RankNames[RankOf(m)] + N(m) + "小产。");
                        return;
                    }
                }

                // 3) 外戚求官：恩宠隆者方有底气为父兄求官（无恩宠者不敢启齿）
                if (MBRandom.RandomFloat < 0.30f)
                {
                    Hero m = null;
                    int bestFav = -1;
                    foreach (Hero w in list)
                    {
                        int f = FavorOf(w);
                        if (IA.GetInt(w, "hkin") == 0 && f > bestFav) { bestFav = f; m = w; }
                    }
                    if (m != null && bestFav >= 40) { SetEvent("kin", m, null); return; }
                }

                // 4) 争宠：两人恩宠相近
                if (list.Count >= 2)
                {
                    Hero a = list[MBRandom.RandomInt(list.Count)];
                    Hero b = list.FirstOrDefault(x => x != a);
                    if (a != null && b != null && Math.Abs(FavorOf(a) - FavorOf(b)) < 25)
                    { SetEvent("feud", a, b); return; }
                }

                // 5) 夺嫡：已立储且有别的皇子
                string heirId = IA.GetMeta(p, "heir");
                if (!string.IsNullOrEmpty(heirId) && list.Count >= 2 && MBRandom.RandomFloat < 0.25f)
                {
                    Hero heir = null;
                    try { heir = Hero.Find(heirId); } catch { }
                    Hero other = null;
                    foreach (Hero m in list)
                    {
                        try
                        {
                            foreach (Hero c in m.Children)
                                if (c != null && c.IsAlive && !c.IsFemale && c != heir) { other = c; break; }
                        }
                        catch { }
                        if (other != null) break;
                    }
                    if (other != null) { SetEvent("heir", other, null); return; }
                }
            });
        }

        private static void ResolveKin(bool allow)
        {
            IA.Safe("Harem.ResolveKin", () =>
            {
                Hero p = IA.Player;
                string raw = PendingEvent();
                if (p == null || string.IsNullOrEmpty(raw)) return;
                string[] f = raw.Split('|');
                Hero m = f.Length > 1 ? Hero.Find(f[1]) : null;
                if (m == null) { ClearEvent(); return; }

                if (!allow)
                {
                    ClearEvent();
                    SetFavor(m, FavorOf(m) - 12);
                    IA.Notify("驳回外戚之请，" + RankNames[RankOf(m)] + N(m) + "怏怏。");
                    return;
                }
                // 金不足时【不清事件】：旧版进函数先 ClearEvent，玩家永失这次裁决、无法改日再选。
                if (p.Gold < 800) { IA.Notify("内库不足 800 金，外戚之请暂搁。"); SetFavor(m, FavorOf(m) - 5); return; }

                // 真造一个外戚：入宗籍、授县令之职（先造人、后扣款：造人失败不扣金、不记帐、不损皇权）
                Hero kin = null;
                try
                {
                    CharacterObject template = CharacterObject.CreateFrom(p.Clan.BasicTroop, null);
                    if (template != null)
                    {
                        string id = "ia_kin_" + IATick.Today + "_" + MBRandom.RandomInt(999999);
                        bool ok = HeroCreator.CreateBasicHero(id, template, out kin, true);
                        if (!ok) kin = null;
                    }
                }
                catch (Exception ex) { IA.LogException("Harem.Kin", ex); }

                if (kin == null) { ClearEvent(); IA.Notify("外戚入朝未谐，帑金未动。"); return; }
                ClearEvent();
                p.ChangeHeroGold(-800);
                IABudget.Add("harem", 800);

                try
                {
                    IAHeroNames.Stamp(kin, IA.RandomChineseName());
                    IAClan.SafeChangeClan(kin, p.Clan);
                    kin.SetNewOccupation(Occupation.Lord);
                    kin.Father = m.Father;
                    kin.Mother = m.Mother;
                }
                catch (Exception ex) { IA.LogException("Harem.Kin.bind", ex); }
                // 外戚授官品级由生母恩宠决定：得宠者其亲得郡守，寻常为县令，失宠仅得县丞。
                // 必须真的补进一处空缺任所，否则只是挂个职名，郡县图籍上查无此人。
                int fav = FavorOf(m);
                int wantGrade = fav >= 80 ? 2 : fav >= 50 ? 3 : 5;
                string postName = wantGrade == 2 ? "郡守" : wantGrade == 3 ? "县令" : "县丞";
                IA.SetInt(kin, "gov", 10 + fav / 10);
                Settlement seat = IAKaoCheng.AppointVacant(kin, wantGrade);
                if (seat == null)
                {
                    // 无缺可补时保留职名，俟有缺再补，但不占实际任所。
                    IA.SetMeta(kin, "office2", wantGrade >= 4 ? "" : wantGrade.ToString());
                    IA.SetMeta(kin, "dep", wantGrade == 5 ? "县丞" : "");
                }
                IA.Rel(kin, 30);

                IA.SetInt(m, "hkin", 1);
                SetFavor(m, FavorOf(m) + 15);
                IAPolitics.BumpAuthority(-1);
                string at = seat != null && seat.Name != null ? "·" + seat.Name : "";
                IA.Notify(N(kin) + "以外戚入朝为" + postName + at + "，皇权 -1。");
                ImperialDynastyBehavior.Annal("外戚" + N(kin) + "入朝为" + postName + at + "。");
            });
        }

        private static void ResolveFeud(int side)
        {
            IA.Safe("Harem.ResolveFeud", () =>
            {
                Hero p = IA.Player;
                string raw = PendingEvent();
                if (p == null || string.IsNullOrEmpty(raw)) return;
                string[] f = raw.Split('|');
                Hero a = f.Length > 1 ? Hero.Find(f[1]) : null;
                Hero b = f.Length > 2 ? Hero.Find(f[2]) : null;
                ClearEvent();
                if (a == null || b == null) return;

                if (side == 0)
                {
                    SetFavor(a, FavorOf(a) + 10); SetFavor(b, FavorOf(b) - 18);
                    IA.Rel(a, 10); IA.Rel(b, -20);
                    IA.Notify("偏袒" + RankNames[RankOf(a)] + N(a) + "，" + N(b) + "衔恨。");
                }
                else if (side == 1)
                {
                    SetFavor(b, FavorOf(b) + 10); SetFavor(a, FavorOf(a) - 18);
                    IA.Rel(b, 10); IA.Rel(a, -20);
                    IA.Notify("偏袒" + RankNames[RankOf(b)] + N(b) + "，" + N(a) + "衔恨。");
                }
                else
                {
                    SetFavor(a, FavorOf(a) - 6); SetFavor(b, FavorOf(b) - 6);
                    ImperialCabinetBehavior.AdjustMinxin(1);
                    IA.Notify("各罚一月俸，两妃皆敛，宫闱稍安，民心 +1。");
                }
            });
        }

        private static void ResolveHeir(int mode)
        {
            IA.Safe("Harem.ResolveHeir", () =>
            {
                Hero p = IA.Player;
                string raw = PendingEvent();
                if (p == null || string.IsNullOrEmpty(raw)) return;
                string[] f = raw.Split('|');
                Hero son = f.Length > 1 ? Hero.Find(f[1]) : null;
                if (son == null) { ClearEvent(); return; }

                if (mode == 0)
                {
                    ClearEvent();
                    IA.Rel(son, -10);
                    IAPolitics.BumpAuthority(1);
                    IA.Notify("申饬皇子" + N(son) + "，朝纲稍肃，皇权 +1。");
                }
                else
                {
                    // 金不足时【不清事件】：与 ResolveKin 一致，玩家可改日再来裁决。
                    if (p.Gold < 500) { IA.Notify("内库不足 500 金。"); return; }
                    ClearEvent();
                    p.ChangeHeroGold(-500);
                    IABudget.Add("harem", 500);
                    IA.Rel(son, 15);
                    IA.Notify("厚赐皇子" + N(son) + "以安其心。");
                }
            });
        }

        // ==================================================================
        // 每日结算
        // ==================================================================

        /// <summary>
        /// 存量自愈：旧档可能已册立两名以上皇后。每日结算时只保留第一位，
        /// 其余降为贵妃并清掉皇后的位号，避免「中宫有二」的错乱。
        /// </summary>
        private static void RepairSingleQueen(List<Hero> list)
        {
            if (list == null) return;
            bool seen = false;
            foreach (Hero h in list)
            {
                if (h == null || RankOf(h) < 5) continue;
                if (!seen) { seen = true; continue; }
                IA.SetInt(h, "hrank", 4);
                IA.Log("Harem repair: demote duplicate queen " + h.StringId);
            }
        }

        internal static void OnDaily()
        {
            IA.Safe("Harem.Daily", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                // 王庭与 cabinet 两处日结都会调到这里；同日只结算一次，避免用度/分娩/事件重复。
                if (!IATick.OncePerDay("harem.daily")) return;
                var list = Roster();
                RepairSingleQueen(list);

                // 用度：位号越高，日用越厚
                int cost = 0;
                foreach (Hero h in list) cost += 10 * (RankOf(h) + 1);
                if (cost > 0)
                {
                    // 按实付记账：旧版金不足时只扣现有金却按满额 cost 入账，度支「后宫用度」虚增。
                    int paid = 0;
                    if (p.Gold >= cost) { p.ChangeHeroGold(-cost); paid = cost; }
                    else { int have = Math.Max(0, p.Gold); if (have > 0) { p.ChangeHeroGold(-have); paid = have; } }
                    IABudget.Add("harem", paid);
                }

                // 恩宠自流：久不临幸、不赏赐者渐失恩宠，后宫不会靠一次册封吃一辈子。
                if (IATick.Today % 5 == 0)
                    foreach (Hero h in list)
                        if (FavorOf(h) > 12) SetFavor(h, FavorOf(h) - 1);

                DeliverAll();
                RollEvent();
            });
        }

        /// <summary>后宫用度（度支总账用）。</summary>
        internal static int DailyCost()
        {
            return IA.Safe("Harem.Cost", () =>
            {
                int cost = 0;
                foreach (Hero h in Roster()) cost += 10 * (RankOf(h) + 1);
                return cost;
            }, 0);
        }

        // ==================================================================
        // 菜单
        // ==================================================================

        private static string StatusLine()
        {
            return IA.Safe("Harem.Status", () =>
            {
                var list = Roster();
                if (list.Count == 0) return "后宫虚位 ｜ 尚无妃嫔，可选秀纳女";
                int preg = list.Count(Pregnant);
                int kids = 0;
                foreach (Hero h in list) kids += ChildCountOf(h);
                return "后宫 " + list.Count + "/" + MaxConcubines + " · 有孕 " + preg +
                       " · 子女 " + kids + " · 日用 " + DailyCost() + " 金";
            }, "");
        }

        private static string ConcubineLine(int idx)
        {
            return IA.Safe("Harem.Line", () =>
            {
                var list = Roster();
                if (idx >= list.Count) return "";
                Hero h = list[idx];
                string preg = Pregnant(h) ? " · 孕" + MonthOf(h) + "月" : "";
                return RankNames[RankOf(h)] + " " + N(h) + " " + (int)h.Age + "岁 恩" +
                       FavorOf(h) + " 子" + ChildCountOf(h) + preg;
            }, "");
        }

        private static string EventHead()
        {
            return IA.Safe("Harem.EventHead", () =>
            {
                string raw = PendingEvent();
                if (string.IsNullOrEmpty(raw)) return "";
                string[] f = raw.Split('|');
                Hero a = f.Length > 1 ? Hero.Find(f[1]) : null;
                Hero b = f.Length > 2 ? Hero.Find(f[2]) : null;
                string an = a != null ? N(a) : "";
                string bn = b != null ? N(b) : "";
                switch (f[0])
                {
                    case "kin": return "宫闱事：" + an + " 请为其父兄求一官半职，如何裁处？";
                    case "feud": return "宫闱事：" + an + " 与 " + bn + " 争宠相诟，如何裁处？";
                    case "heir": return "宫闱事：皇子" + an + " 阴结朝臣，有夺嫡之议，如何裁处？";
                    default: return "";
                }
            }, "");
        }

        internal static void Register(CampaignGameStarter s)
        {
            IA.Safe("Harem.Register", () =>
            {
                s.AddGameMenu(MenuId, "后宫 · 妃嫔与皇嗣",
                    a => IAMenu.RefreshMenu(MenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_hr_status", () => StatusLine());
                s.AddGameMenuOption(MenuId, "ia_hr_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("Harem.noop", () => { }), false, 0, false, null);

                // 名册
                for (int i = 0; i < MaxConcubines; i++)
                {
                    int idx = i;
                    string optId = "ia_hr_c" + i;
                    IAMenu.Text(optId, () => ConcubineLine(idx));
                    s.AddGameMenuOption(MenuId, optId, " ",
                        IAMenu.Cond(() => !string.IsNullOrEmpty(ConcubineLine(idx))),
                        IAMenu.Act("Harem.one." + idx, () =>
                        {
                            IA.SetInt(IA.Player, "hsel", idx);
                            IAMenu.Open(OneId);
                        }), false, 10 + i, false, null);
                }

                s.AddGameMenuOption(MenuId, "ia_hr_select", "选秀纳女（800 金）",
                    IAMenu.Cond(() => IA.Player != null && Roster().Count < MaxConcubines),
                    IAMenu.ActPage(MenuId, "Harem.select", SelectGirl), false, 20, false, null);

                // 事件裁处
                IAMenu.Text("ia_hr_ev", () => EventHead());
                s.AddGameMenuOption(MenuId, "ia_hr_ev", " ",
                    IAMenu.Cond(() => !string.IsNullOrEmpty(EventHead())),
                    IAMenu.Act("Harem.evnoop", () => { }), false, 30, false, null);

                IAMenu.Text("ia_hr_ev_a", () => EventChoice(0));
                s.AddGameMenuOption(MenuId, "ia_hr_ev_a", " ",
                    IAMenu.Cond(() => !string.IsNullOrEmpty(EventChoice(0))),
                    IAMenu.ActPage(MenuId, "Harem.evA", () => ResolveEvent(0)), false, 31, false, null);

                IAMenu.Text("ia_hr_ev_b", () => EventChoice(1));
                s.AddGameMenuOption(MenuId, "ia_hr_ev_b", " ",
                    IAMenu.Cond(() => !string.IsNullOrEmpty(EventChoice(1))),
                    IAMenu.ActPage(MenuId, "Harem.evB", () => ResolveEvent(1)), false, 32, false, null);

                IAMenu.Text("ia_hr_ev_c", () => EventChoice(2));
                s.AddGameMenuOption(MenuId, "ia_hr_ev_c", " ",
                    IAMenu.Cond(() => !string.IsNullOrEmpty(EventChoice(2))),
                    IAMenu.ActPage(MenuId, "Harem.evC", () => ResolveEvent(2)), false, 33, false, null);

                s.AddGameMenuOption(MenuId, "ia_hr_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("Harem.leave", () => IAMenu.Open(IAEmpire.MenuId)),
                    true, 99, false, null);

                // ---------- 单人 ----------
                s.AddGameMenu(OneId, "妃嫔",
                    a => IAMenu.RefreshMenu(OneId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_hr_one_status", () => OneStatus());
                s.AddGameMenuOption(OneId, "ia_hr_one_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("Harem.onoop", () => { }), false, 0, false, null);

                IAMenu.Text("ia_hr_sleep", () => "临幸（日一次 · 有孕成算 " + SleepChance() + "%）");
                s.AddGameMenuOption(OneId, "ia_hr_sleep", " ",
                    IAMenu.Cond(() => Selected() != null),
                    IAMenu.ActPage(OneId, "Harem.sleep", () => Sleep(Selected())), false, 10, false, null);

                IAMenu.Text("ia_hr_reward", () => "赏赐金帛（500 金 · 恩宠 +12）");
                s.AddGameMenuOption(OneId, "ia_hr_reward", " ",
                    IAMenu.Cond(() => Selected() != null),
                    IAMenu.ActPage(OneId, "Harem.reward", () => Reward(Selected())), false, 11, false, null);

                IAMenu.Text("ia_hr_promote", () => PromoteLine());
                s.AddGameMenuOption(OneId, "ia_hr_promote", " ",
                    IAMenu.Cond(() => Selected() != null && RankOf(Selected()) < 5),
                    IAMenu.ActPage(OneId, "Harem.promote", () => Promote(Selected())), false, 12, false, null);

                IAMenu.Text("ia_hr_expel", () => "遣出宫（民心 -1 · 关系 -40）");
                s.AddGameMenuOption(OneId, "ia_hr_expel", " ",
                    IAMenu.Cond(() => Selected() != null),
                    IAMenu.ActPage(MenuId, "Harem.expel", () => Expel(Selected())), false, 13, false, null);

                s.AddGameMenuOption(OneId, "ia_hr_one_back", "返回后宫",
                    IAMenu.Cond(() => true), IAMenu.Act("Harem.oback", () => IAMenu.Open(MenuId)),
                    true, 99, false, null);
            });
        }

        private static Hero Selected()
        {
            var list = Roster();
            Hero p = IA.Player;
            if (p == null) return null;
            int idx = IA.GetInt(p, "hsel");
            if (idx < 0 || idx >= list.Count) return null;
            return list[idx];
        }

        private static string OneStatus()
        {
            return IA.Safe("Harem.OneStatus", () =>
            {
                Hero h = Selected();
                if (h == null) return "此人已不在宫中。";
                string preg = Pregnant(h)
                    ? " 孕" + MonthOf(h) + "月·余" + Math.Max(0, IA.GetInt(h, "hpreg") + GestationDays - IATick.Today) + "日"
                    : " 未孕";
                return RankNames[RankOf(h)] + " " + N(h) + " " + (int)h.Age + "岁" +
                       " 恩" + FavorOf(h) + " 子" + ChildCountOf(h) + preg;
            }, "");
        }

        private static int SleepChance()
        {
            return IA.Safe("Harem.SleepChance", () =>
            {
                Hero h = Selected();
                Hero p = IA.Player;
                if (h == null || p == null) return 0;
                int c = 18 + FavorOf(h) / 6;
                if (p.Age > 55) c -= 15;
                return Math.Max(1, c);
            }, 0);
        }

        private static string PromoteLine()
        {
            return IA.Safe("Harem.PromoteLine", () =>
            {
                Hero h = Selected();
                if (h == null) return "";
                int r = RankOf(h);
                if (r >= 5) return "";
                return "晋位：" + RankNames[r] + " → " + RankNames[r + 1] + "（" + (1200 * (r + 1)) + " 金 · 需恩宠 " + (40 + r * 8) + "）";
            }, "");
        }

        // ==================================================================
        // 事件选项
        // ==================================================================

        private static string EventChoice(int slot)
        {
            return IA.Safe("Harem.EventChoice", () =>
            {
                string raw = PendingEvent();
                if (string.IsNullOrEmpty(raw)) return "";
                string[] f = raw.Split('|');
                Hero a = f.Length > 1 ? Hero.Find(f[1]) : null;
                Hero b = f.Length > 2 ? Hero.Find(f[2]) : null;
                switch (f[0])
                {
                    case "kin":
                        if (slot == 0) return "准其所请（800 金 · 授其兄县令 · 皇权 -1）";
                        if (slot == 1) return "驳回（恩宠 -12）";
                        return "";
                    case "feud":
                        if (slot == 0) return "偏袒" + (a != null ? N(a) : "");
                        if (slot == 1) return "偏袒" + (b != null ? N(b) : "");
                        if (slot == 2) return "各罚一月（民心 +1）";
                        return "";
                    case "heir":
                        if (slot == 0) return "申饬（皇权 +1 · 该子不悦）";
                        if (slot == 1) return "厚赐安抚（500 金 · 关系 +15）";
                        return "";
                    default: return "";
                }
            }, "");
        }

        private static void ResolveEvent(int slot)
        {
            string raw = PendingEvent();
            if (string.IsNullOrEmpty(raw)) return;
            string[] f = raw.Split('|');
            switch (f[0])
            {
                case "kin": ResolveKin(slot == 0); break;
                case "feud": ResolveFeud(slot); break;
                case "heir": ResolveHeir(slot); break;
                default: ClearEvent(); break;
            }
        }
    }
}
