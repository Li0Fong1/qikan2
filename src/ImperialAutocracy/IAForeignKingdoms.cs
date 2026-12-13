using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using TaleWorlds.ObjectSystem;

namespace ImperialAutocracy
{
    /// <summary>
    /// 天下四裔：为西域/南天/北地/海东的新增据点各建一个王国（2026-12-05 用户定案）。
    ///   大食（报达/大马士革/亚历山大）、天竺（曲女城~真腊、逻些、羊苴咩）、
    ///   罗斯（诺夫哥罗德/基辅/莫斯科）、东瀛（平安京/开京）。
    /// 运行时按 StringId 幂等创建：Kingdom.CreateKingdom + Clan.CreateClan +
    /// HeroCreator.CreateBasicHero，据点归属走 ChangeOwnerOfSettlementAction
    /// （走引擎正规出口，连带家族/王国缓存与日志）。读档重跑时命中旧 id 直接跳过。
    /// </summary>
    internal static class IAForeignKingdoms
    {
        private sealed class Spec
        {
            public string Id, Short, Name, Formal, Title, Enc, CultureId;
            public uint C1, C2, BannerBg, BannerIcon;
            public int BannerMesh;
            public string[] Towns;
            public int Clans;
        }

        private static readonly Spec[] Specs =
        {
            new Spec
            {
                Id="kingdom_ia_dashi", Short="dashi", Name="大食", Formal="大食国", Title="哈里发",
                CultureId="aserai", C1=0xFF1F7A3D, C2=0xFFE8C766, BannerBg=0xFF1F7A3D, BannerIcon=0xFFF2D27A, BannerMesh=6, Clans=2,
                Enc="大食国据两河之沃、扼商路之冲，报达为其都会，大马士革、亚历山大皆其重镇。",
                Towns=new[]{ "town_IA_baoda", "town_IA_damashi", "town_IA_yali" }
            },
            new Spec
            {
                Id="kingdom_ia_tianzhu", Short="tianzhu", Name="天竺", Formal="南天诸国", Title="王",
                CultureId="aserai", C1=0xFFD07A1F, C2=0xFF6B3200, BannerBg=0xFFC96A1B, BannerIcon=0xFFFFE9C4, BannerMesh=11, Clans=3,
                Enc="南天诸国林立，天竺为其雄长：曲女城、华氏城、德里皆其名都，邏些、羊苴咩远接雪域，室利佛逝、蒲甘、真腊浮海南来。",
                Towns=new[]{ "town_IA_qunv", "town_IA_huashi", "town_IA_deli", "town_IA_nalantuo", "town_IA_shili", "town_IA_pugan", "town_IA_zhenla", "town_IA_luoxie", "town_IA_yangju" }
            },
            new Spec
            {
                Id="kingdom_ia_luosi", Short="luosi", Name="罗斯", Formal="罗斯诸公国", Title="大公",
                CultureId="sturgia", C1=0xFF8E1F2F, C2=0xFFD9D9D9, BannerBg=0xFF8E1F2F, BannerIcon=0xFFE6E6E6, BannerMesh=26, Clans=2,
                Enc="罗斯诸公国据北地雪原，基辅、诺夫哥罗德、莫斯科皆筑坚城以御风雪。",
                Towns=new[]{ "town_IA_novgorod", "town_IA_kiev", "town_IA_moscow" }
            },
            new Spec
            {
                Id="kingdom_ia_dongying", Short="dongying", Name="东瀛", Formal="海东之国", Title="天皇",
                CultureId="khuzait", C1=0xFF27408B, C2=0xFFEDEDED, BannerBg=0xFF27408B, BannerIcon=0xFFF0F0F0, BannerMesh=36, Clans=1,
                Enc="海东之国，平安京为其王都，开京次之，隔海而望上国。",
                Towns=new[]{ "town_IA_kaijing", "town_IA_pingan" }
            },
        };

        private static bool _done;
        private static readonly Dictionary<string, Clan> FiefOwners = new Dictionary<string, Clan>(StringComparer.Ordinal);

        /// <summary>换档/开新档必须调用：FiefOwners 缓存持有旧 Campaign 的 Clan 实例，
        /// _done 闸门若不清会导致新档永远不建四裔王国（12-05 审计项在回退中丢失，2026-12-06 补回）。</summary>
        internal static void Invalidate()
        {
            _done = false;
            FiefOwners.Clear();
        }

        /// <summary>据点 id（town/castle/village 同后缀）→ 应属家族。Fix 的归属重绑优先用它。</summary>
        internal static Clan OwnerClanFor(string settlementId)
        {
            Clan c;
            return settlementId != null && FiefOwners.TryGetValue(settlementId, out c) ? c : null;
        }

        internal static void Ensure()
        {
            if (_done) return;
            // _done 只在全部执行成功后置位：中途异常下次还能重试（12-05 审计项补回）。
            IA.Safe("ForeignKingdoms.Ensure", () =>
            {
                foreach (Spec sp in Specs)
                {
                    try { EnsureKingdom(sp); }
                    catch (Exception ex) { IA.LogException("ForeignKingdoms." + sp.Short, ex); }
                }
                int n = FiefOwners.Count;
                if (n > 0) IA.Log("ForeignKingdoms: mapped " + n + " fiefs across " + Specs.Length + " kingdoms");
                _done = true;
            });
        }

        private static void EnsureKingdom(Spec sp)
        {
            CultureObject culture = MBObjectManager.Instance.GetObject<CultureObject>(sp.CultureId);
            if (culture == null) { IA.Log("ForeignKingdoms: culture missing " + sp.CultureId); return; }

            Kingdom k = FindKingdom(sp.Id);
            if (k == null)
            {
                k = Kingdom.CreateKingdom(sp.Id);
                Banner banner = NewBanner(sp);
                k.InitializeKingdom(new TextObject(sp.Name), new TextObject(sp.Name),
                    culture, banner, sp.C1, sp.C2,
                    Settlement.Find(sp.Towns[0]),
                    new TextObject(sp.Enc), new TextObject(sp.Formal), new TextObject(sp.Title),
                    sp.BannerBg, sp.BannerIcon);
                IA.Log("ForeignKingdoms: kingdom created " + sp.Id);
            }

            // 家族：依 Sp.Clans 建若干个，均挂到王国。0 号为王室。
            List<Clan> clans = new List<Clan>();
            for (int i = 0; i < sp.Clans; i++)
            {
                string cid = "clan_ia_" + sp.Short + (i == 0 ? "" : "_" + i);
                Clan c = FindClan(cid);
                if (c == null)
                {
                    c = Clan.CreateClan(cid);
                    string nm = i == 0 ? sp.Name + "王室" : sp.Name + i + "氏";
                    TextObject tn = new TextObject(nm);
                    c.ChangeClanName(tn, tn);
                    c.Culture = culture;
                    c.Banner = NewBanner(sp);
                    c.Color = sp.C1;
                    c.Color2 = sp.C2;
                    try { typeof(Clan).GetField("_tier", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(c, 6); } catch { }
                    c.IsNoble = true;
                    IA.Log("ForeignKingdoms: clan created " + cid);
                }
                if (c.Kingdom != k)
                {
                    c.Kingdom = k;      // 引擎赋值器自带入伙簿记
                    IA.Log("ForeignKingdoms: clan " + cid + " joined " + sp.Id);
                }
                clans.Add(c);

                // 领袖：每族一主一副（副主保族祚，主死不灭族）。死人不立为族长——
                // 否则 RulingClan 挂死人，王国会进入"无主"判定，情报页和外交都会炸。
                Hero head = EnsureLeader(culture, sp.Short, i, 0);
                Hero mate = EnsureLeader(culture, sp.Short, i, 1);
                if (head != null && c.Leader != head)
                {
                    if (head.Clan != c) IAClan.MoveClan(head, c);   // 走引擎簿记，刷新 Clan.Heroes 缓存
                    c.SetLeader(head);
                }
                if (mate != null && mate.Clan != c) IAClan.MoveClan(mate, c);
                if (c.InitialHomeSettlement == null)
                    c.SetInitialHomeSettlement(Settlement.Find(sp.Towns[0]));
                try { c.CalculateMidSettlement(); } catch { }
                // 王室族长战死时 RulingClan 不能挂死人：按全部氏族挑第一位有活族长者（12-05 审计项补回）。
                if (clans.IndexOf(c) == 0 && k.RulingClan != c)
                {
                    Clan ruler = null;
                    foreach (Clan cc in clans)
                    {
                        try { if (cc.Leader != null && cc.Leader.IsAlive) { ruler = cc; break; } } catch { }
                    }
                    if (ruler != null && k.RulingClan != ruler)
                    {
                        k.RulingClan = ruler;
                        IA.Log("ForeignKingdoms: ruler of " + sp.Name + " = " + ruler.StringId);
                    }
                }
            }

            // 领地分配：轮转分给各族；城堡/村庄按后缀跟主城同主。
            int idx = 0;
            foreach (string tid in sp.Towns)
            {
                Settlement s = Settlement.Find(tid);
                if (s == null || s.Town == null) { IA.Log("ForeignKingdoms: town missing " + tid); continue; }
                Clan target = clans[idx % clans.Count];
                idx++;
                FiefOwners[tid] = target;
                FiefOwners[tid.Replace("town_IA_", "castle_IA_")] = target;
                if (s.Town.OwnerClan == target) continue;
                // 不能走 ChangeOwnerOfSettlementAction：引擎的归属变更事件处理器
                // (FactionDiscontinuationCampaignBehavior.OnSettlementOwnerChanged) 会无条件解引用
                // oldOwner.Clan——而新城现任归属是 XML 反序列化的"占位族"（族长为 null），
                // ApplyInternal 里 oldOwner = OwnerClan?.Leader 为 null → NRE（12-05 实机实锤）。
                // Town.OwnerClan 直赋走 ChangeClanInternal：清旧主缓存、挂新主 fief 缓存、
                // 刷附属村视觉，全套簿记齐全且不派发事件（Fix 的 rebind 路径 34 次直赋零事故）。
                s.Town.OwnerClan = target;
                IA.Log("ForeignKingdoms: " + tid + " -> " + target.StringId);
            }
        }

        private static Hero EnsureLeader(CultureObject culture, string shortName, int clanIdx, int mateIdx)
        {
            try
            {
                string hid = "ia_lord_" + shortName + "_" + clanIdx + "_" + mateIdx;
                Hero hero;
                CharacterObject tmpl = culture.BasicTroop;
                bool ok = HeroCreator.CreateBasicHero(hid, tmpl, out hero, true);
                if (!ok || hero == null) { IA.Log("ForeignKingdoms: leader failed " + hid); return null; }
                if (string.IsNullOrEmpty(IA.GetMeta(hero, "named")))
                {
                    string full = IA.RandomChineseName();
                    IAHeroNames.Stamp(hero, full);
                    IA.SetMeta(hero, "named", "1");
                    IA.SetMeta(hero, "kind", "foreign_lord");
                    // 岁数：主 35~50，副 20~35——CreateBasicHero 默认年龄不可控，只补技能与家底。
                    hero.SetSkillValue(DefaultSkills.Leadership, 80 + clanIdx * 5);
                    hero.SetSkillValue(DefaultSkills.Tactics, 60);
                    hero.SetSkillValue(DefaultSkills.Steward, 50);
                    hero.ChangeHeroGold(mateIdx == 0 ? 40000 : 15000);
                }
                // 有爵有土就该有兵：主员没队就在本城开一部（普通领主部曲，不带 ia_cmd_ 前缀、不上军府）。
                if (mateIdx == 0)
                {
                    try
                    {
                        MobileParty mp = hero.PartyBelongedTo;
                        if (mp == null && hero.Clan != null && hero.Clan.InitialHomeSettlement != null)
                        {
                            Settlement home = hero.Clan.InitialHomeSettlement;
                            mp = LordPartyComponent.CreateLordParty(
                                "ia_lordp_" + shortName + "_" + clanIdx, hero,
                                home.Position, 3f, home, hero);
                            if (mp != null)
                            {
                                mp.AddElementToMemberRoster(culture.BasicTroop, 140, false);
                                try { if (culture.EliteBasicTroop != null) mp.AddElementToMemberRoster(culture.EliteBasicTroop, 40, false); } catch { }
                            }
                        }
                    }
                    catch (Exception ex) { IA.Log("ForeignKingdoms.party " + shortName + ": " + ex.Message); }
                }
                return hero;
            }
            catch (Exception ex) { IA.LogException("ForeignKingdoms.leader", ex); return null; }
        }

        private static Banner NewBanner(Spec sp)
        {
            try { return Banner.CreateOneColoredBannerWithOneIcon(sp.BannerIcon, sp.BannerBg, sp.BannerMesh); }
            catch { try { return Banner.CreateOneColoredBannerWithOneIcon(sp.BannerIcon, sp.BannerBg, 0); } catch { return new Banner(); } }
        }

        private static Kingdom FindKingdom(string id)
        {
            foreach (Kingdom k in Kingdom.All)
                if (k != null && k.StringId == id) return k;
            return null;
        }

        private static Clan FindClan(string id)
        {
            foreach (Clan c in Clan.All)
                if (c != null && c.StringId == id) return c;
            return null;
        }
    }
}
