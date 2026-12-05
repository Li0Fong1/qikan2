using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.CampaignSystem.GameMenus;

namespace ImperialAutocracy
{
    /// <summary>
    /// 行省：郡县之上的省级政区。
    /// 划分：本国城镇按地理就近聚为若干省（每省约 3 镇），省内城镇、城堡同属一省，
    ///       省会取省内主镇（聚簇锚点），省名沿古十三道之风取名并存档固化。
    /// 实义：巡抚一人抚一省，须赴省会到任；到任后整省得治——忠诚/治安/民兵/繁荣日增，
    ///       另按省内繁荣度收省课入国库。巡抚入品级俸禄，受罢黜、可更替。
    /// 菜单：内廷 → 行省志（ia_provinces），逐省可见省会、巡抚、属镇、省课。
    /// </summary>
    internal static class IAProvinces
    {
        internal const string MenuId = "ia_provinces";
        private const int TownsPerProvince = 7;
        private const int PerPage = 10;

        internal struct Province
        {
            internal string CapId;
            internal Settlement Capital;
            internal List<Settlement> Forts;   // 省内城镇+城堡（含省会）
            internal string Name;
            internal Hero Governor;
            internal bool AtPost;
        }

        private static List<Province> _cache;
        private static DateTime _at = DateTime.MinValue;

        private static readonly string[] Names =
        {
            "关内", "河东", "河北", "陇右", "山南", "剑南", "淮南", "江南",
            "河南", "京畿", "朔方", "陇西", "汉中", "巴蜀", "荆襄", "江淮"
        };

        private static string SetName(Settlement st)
        {
            try { return st != null && st.Name != null ? st.Name.ToString() : ""; } catch { return ""; }
        }

        private static double Dist(Settlement a, Settlement b)
        {
            try { return a.Position.DistanceSquared(b.Position); } catch { return 0; }
        }

        // ------------------------------------------------------------------
        // 划省（确定性聚簇）
        // ------------------------------------------------------------------

        internal static List<Province> All()
        {
            DateTime now = DateTime.UtcNow;
            if (_cache != null && (now - _at).TotalMilliseconds < 800) return _cache;
            var list = new List<Province>();
            IA.Safe("Prov.All", () =>
            {
                Kingdom k = IA.PlayerKingdom;
                Hero p = IA.Player;
                if (k == null || p == null) return;

                var towns = new List<Settlement>();
                var castles = new List<Settlement>();
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification || s.OwnerClan == null || s.OwnerClan.Kingdom != k) continue;
                    if (s.IsTown) towns.Add(s); else castles.Add(s);
                }
                if (towns.Count == 0) return;
                towns.Sort((a, b) => string.CompareOrdinal(a.StringId ?? "", b.StringId ?? ""));
                castles.Sort((a, b) => string.CompareOrdinal(a.StringId ?? "", b.StringId ?? ""));

                // 省会：最远点采样，保证各省在地图上散开；省会序列按 StringId 定序以便稳定命名。
                int capCount = Math.Max(1, (towns.Count + TownsPerProvince - 1) / TownsPerProvince);
                var caps = new List<Settlement> { towns[0] };
                while (caps.Count < capCount)
                {
                    Settlement best = null; double bd = -1;
                    foreach (Settlement t in towns)
                    {
                        if (caps.Contains(t)) continue;
                        double dmin = double.MaxValue;
                        foreach (Settlement c in caps) dmin = Math.Min(dmin, Dist(t, c));
                        if (dmin > bd + 1e-6 || (Math.Abs(dmin - bd) <= 1e-6 && best != null &&
                            string.CompareOrdinal(t.StringId ?? "", best.StringId ?? "") < 0))
                        { bd = dmin; best = t; }
                    }
                    if (best == null) break;
                    caps.Add(best);
                }
                caps.Sort((a, b) => string.CompareOrdinal(a.StringId ?? "", b.StringId ?? ""));

                // 固化省会名单：旧省会若已失守（不在本国城镇之列），其巡抚自动去职，免得「抚着不存在的省」。
                var capIds = new List<string>();
                foreach (Settlement c in caps) capIds.Add(c.StringId ?? "");
                string capsNew = string.Join(";", capIds.ToArray());
                string capsOld = IA.GetMeta(p, "prov_caps");
                if (!string.IsNullOrEmpty(capsOld) && capsOld != capsNew)
                {
                    foreach (string oldCap in capsOld.Split(';'))
                    {
                        if (string.IsNullOrEmpty(oldCap) || capIds.Contains(oldCap)) continue;
                        string gid = IA.GetMeta(p, "xunfu_" + oldCap);
                        if (!string.IsNullOrEmpty(gid))
                        {
                            Hero og = Hero.Find(gid);
                            if (og != null)
                            {
                                StripXunfu(og);
                                IA.Log("Province " + oldCap + " lost: governor " + IARanks.Name(og) + " relieved");
                            }
                        }
                        IA.SetMeta(p, "xunfu_" + oldCap, "");
                    }
                }
                IA.SetMeta(p, "prov_caps", capsNew);

                foreach (Settlement c in caps)
                {
                    var pv = new Province { CapId = c.StringId ?? "", Capital = c, Forts = new List<Settlement> { c } };
                    pv.Name = ProvinceName(p, pv.CapId, c);
                    list.Add(pv);
                }
                foreach (Settlement t in towns)
                {
                    if (caps.Contains(t)) continue;
                    Province pv = Nearest(list, t);
                    if (pv.CapId == null) continue;
                    list[list.IndexOf(pv)].Forts.Add(t);
                }
                foreach (Settlement ct in castles)
                {
                    Province pv = Nearest(list, ct);
                    if (pv.CapId == null) continue;
                    list[list.IndexOf(pv)].Forts.Add(ct);
                }

                // 巡抚与到任标记
                for (int i = 0; i < list.Count; i++)
                {
                    string gid = IA.GetMeta(p, "xunfu_" + list[i].CapId);
                    Hero g = string.IsNullOrEmpty(gid) ? null : Hero.Find(gid);
                    if (g != null && IA.IsAliveAndActive(g))
                    {
                        Province pv = list[i];
                        pv.Governor = g;
                        pv.AtPost = IA.GetMeta(g, "xunfucarr") == "1";
                        list[i] = pv;
                    }
                }
            });
            _cache = list;
            _at = now;
            return list;
        }

        private static Province Nearest(List<Province> list, Settlement t)
        {
            Province best = default(Province);
            double bd = double.MaxValue;
            foreach (Province pv in list)
            {
                if (pv.Capital == null) continue;
                double d = Dist(t, pv.Capital);
                if (d < bd) { bd = d; best = pv; }
            }
            return best;
        }

        /// <summary>省名：首任生成后存档固化，撤省会前不变。</summary>
        private static string ProvinceName(Hero p, string capId, Settlement cap)
        {
            string key = "provname_" + capId;
            string nm = IA.GetMeta(p, key);
            if (!string.IsNullOrEmpty(nm))
            {
                if (nm.EndsWith("行省", StringComparison.Ordinal))
                    nm = nm.Substring(0, nm.Length - 2) + "镇";
                return nm;
            }
            int used = 0;
            for (int i = 0; i < 64; i++)
            {
                string cand = Names[i % Names.Length] + (i >= Names.Length ? "之" + ((i / Names.Length) + 1) : "") + "镇";
                bool taken = false;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || !s.IsFortification) continue;
                    string other = IA.GetMeta(p, "provname_" + (s.StringId ?? ""));
                    if (string.IsNullOrEmpty(other)) continue;
                    // 旧档镇名仍带「行省」，比较前统一成「镇」，否则改名后会撞出两个同名的镇。
                    if (other.EndsWith("行省", StringComparison.Ordinal))
                        other = other.Substring(0, other.Length - 2) + "镇";
                    if (other == cand) { taken = true; break; }
                }
                if (!taken) { IA.SetMeta(p, key, cand); return cand; }
                used++;
            }
            return SetName(cap) + "镇";
        }

        internal static Province? ByCapId(string capId)
        {
            if (string.IsNullOrEmpty(capId)) return null;
            foreach (Province pv in All())
                if (pv.CapId == capId) return pv;
            return null;
        }

        // ------------------------------------------------------------------
        // 巡抚：候选池 / 授任 / 罢黜
        // ------------------------------------------------------------------

        /// <summary>巡抚候选：王国英雄 + 族中伙伴 + 进士/辅臣；无实职冲突、无自带一军。</summary>
        internal static List<Hero> XunfuPool()
        {
            return IA.Safe("Prov.XunfuPool", () =>
            {
                var list = new List<Hero>();
                Kingdom k = IA.PlayerKingdom;
                Hero p = IA.Player;
                if (k == null || p == null) return list;
                Action<IEnumerable<Hero>> scan = src =>
                {
                    try
                    {
                        foreach (Hero h in src)
                        {
                            if (h == null || h == p || list.Contains(h)) continue;
                            if (XunfuEligible(h)) list.Add(h);
                        }
                    }
                    catch { }
                };
                scan(k.Heroes);
                if (p.Clan != null) scan(p.Clan.Companions);
                try
                {
                    foreach (Hero h in Hero.AllAliveHeroes)
                    {
                        if (h == null || h == p || list.Contains(h)) continue;
                        if (!IA.HasFlag(h, "jinshi") && string.IsNullOrEmpty(IA.GetMeta(h, "aux"))) continue;
                        if (XunfuEligible(h)) list.Add(h);
                    }
                }
                catch { }
                list.Sort((a, b) => XunfuScore(b).CompareTo(XunfuScore(a)));
                return list;
            }, new List<Hero>());
        }

        /// <summary>一键铨叙补授巡抚：每省择一贤能未任实职者，补满空省。</summary>
        internal static int AutoAppoint()
        {
            return IA.Safe("Prov.AutoAppoint", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return 0;
                // 玩家侧中央任命只读一遍，避免每候选人都扫全表元数据。
                var central = new HashSet<string>(StringComparer.Ordinal);
                try
                {
                    foreach (var kv in IA.ReadMeta(p))
                    {
                        if (string.IsNullOrEmpty(kv.Value)) continue;
                        string kk = kv.Key ?? "";
                        if (kk.StartsWith("post_", StringComparison.Ordinal) ||
                            kk.StartsWith("bu_", StringComparison.Ordinal) ||
                            kk.StartsWith("buz_", StringComparison.Ordinal))
                            central.Add(kv.Value);
                    }
                }
                catch { }
                int done = 0;
                foreach (Province pv in All())
                {
                    if (pv.Governor != null) continue;
                    string capId = pv.Capital != null ? (pv.Capital.StringId ?? "") : "";
                    if (string.IsNullOrEmpty(capId)) continue;
                    Hero best = null;
                    int bs = -1;
                    foreach (Hero h in Hero.AllAliveHeroes)
                    {
                        if (h == null || h == p || !XunfuEligible(h, central)) continue;
                        bool jail = false;
                        try { jail = h.IsPrisoner; } catch { }
                        if (jail) continue;   // 俘虏不得遥领藩镇
                        int sc = h.GetSkillValue(DefaultSkills.Steward) * 2 +
                                 h.GetSkillValue(DefaultSkills.Charm) + IARanks.LevelOf(h) * 10;
                        if (sc > bs) { bs = sc; best = h; }
                    }
                    if (best == null) break;
                    // 旧任若已失位（死亡/去职）但键还留着，先彻底摘掉，避免幽灵巡抚继续领俸。
                    string oldId = IA.GetMeta(p, "xunfu_" + capId);
                    if (!string.IsNullOrEmpty(oldId))
                    {
                        Hero old = Hero.Find(oldId);
                        if (old != null && old != best) StripXunfu(old);
                        else if (old == null) IA.SetMeta(p, "xunfu_" + capId, "");
                    }
                    ImperialCabinetBehavior.StripAllOfficials(best);
                    IA.SetMeta(p, "xunfu_" + capId, best.StringId ?? "");
                    IA.SetMeta(best, "xunfu", capId);
                    IA.SetMeta(best, "xunfucarr", "");
                    IA.SetMeta(best, "xunfuday", "");
                    IA.SetMeta(best, "office2", "1");
                    IA.SetMeta(best, "offcivil", "1");
                    done++;
                }
                if (done > 0) { _cache = null; IA.Notify("行省铨叙：除授巡抚 " + done + " 员。"); }
                return done;
            }, 0);
        }

        private static bool XunfuEligible(Hero h, HashSet<string> central = null)
        {
            if (h == null || !IA.IsAliveAndActive(h) || h.IsFemale) return false;
            if (!string.IsNullOrEmpty(IA.GetMeta(h, "zgrole")) ||
                !string.IsNullOrEmpty(IA.GetMeta(h, "bu")) ||
                !string.IsNullOrEmpty(IA.GetMeta(h, "buz")) ||
                !string.IsNullOrEmpty(IA.GetMeta(h, "dep")) ||
                !string.IsNullOrEmpty(IA.GetMeta(h, "jd")) ||
                IA.GetMeta(h, "jy") == "1" ||
                !string.IsNullOrEmpty(IA.GetMeta(h, "kcf")) ||
                !string.IsNullOrEmpty(IA.GetMeta(h, "xunfu"))) return false;
            if (!string.IsNullOrEmpty(IA.GetMeta(h, "instpost"))) return false; // 已据三省/六部等中央职
            // 已任中央官职（玩家侧 post_/bu_/buz_ 键指向本人）者不得再抚一省，免得双职。
            Hero p = IA.Player;
            string hid = h.StringId ?? "";
            if (central != null)
            {
                if (hid.Length > 0 && central.Contains(hid)) return false;
            }
            else if (p != null && hid.Length > 0)
            {
                foreach (var kv in IA.ReadMeta(p))
                {
                    if (string.IsNullOrEmpty(kv.Value) || kv.Value != hid) continue;
                    string k = kv.Key ?? "";
                    if (k.StartsWith("post_", StringComparison.Ordinal) ||
                        k.StartsWith("bu_", StringComparison.Ordinal) ||
                        k.StartsWith("buz_", StringComparison.Ordinal)) return false;
                }
            }
            // 领主自带队伍也可以出任节度使：赴镇时其队伍会被移驻开府，
            // 旧版把带兵者全部排除，结果整个王国只剩寥寥数人可选。
            return true;
        }

        private static int XunfuScore(Hero h)
        {
            try
            {
                return h.GetSkillValue(DefaultSkills.Steward) + h.GetSkillValue(DefaultSkills.Charm) +
                       IA.GetInt(h, "gov") + IARanks.LevelOf(h) * 8;
            }
            catch { return 0; }
        }

        /// <summary>授巡抚：清旧任、写新任、入品级。返回 false 时已告知原因。</summary>
        internal static bool AppointXunfu(string capId, Hero h)
        {
            return IA.Safe("Prov.AppointXunfu", () =>
            {
                Hero p = IA.Player;
                Province? q = ByCapId(capId);
                if (p == null || q == null || h == null) return false;
                Province pv = q.Value;
                if (pv.Governor == h) { IA.Notify(IARanks.Name(h) + " 已抚 " + pv.Name + "。"); return false; }
                if (!XunfuEligible(h))
                { IA.Notify(IARanks.Name(h) + " 已有实职在身，不可再抚一省。"); return false; }

                // 一省一抚：先清旧任。
                string oldId = IA.GetMeta(p, "xunfu_" + capId);
                if (!string.IsNullOrEmpty(oldId))
                {
                    Hero old = Hero.Find(oldId);
                    if (old != null) StripXunfu(old);
                }
                // 一人一职：除巡抚前先摘其旧职（含郡守/县令/京官），免得兼职领双俸。
                ImperialCabinetBehavior.StripAllOfficials(h);
                IA.SetMeta(p, "xunfu_" + capId, h.StringId ?? "");
                IA.SetMeta(h, "xunfu", capId);
                IA.SetMeta(h, "xunfucarr", "");
                IA.SetMeta(h, "xunfuday", "");
                IA.SetMeta(h, "office2", "1");       // 节度使＝从二品封疆，高于知州，入俸禄与考成
                IA.SetMeta(h, "offcivil", "1");
                _cache = null;
                IA.Notify("诏除 " + IARanks.Name(h) + " 为 " + pv.Name + "节度使，开府 " + SetName(pv.Capital) + "。");
                IA.Log("Province " + pv.Name + ": jiedushi " + IARanks.Name(h) + " @ " + SetName(pv.Capital));
                return true;
            }, false);
        }

        internal static void StripXunfu(Hero h)
        {
            if (h == null) return;
            IA.Safe("Prov.StripXunfu", () =>
            {
                Hero p = IA.Player;
                string capId = IA.GetMeta(h, "xunfu");
                if (!string.IsNullOrEmpty(capId) && p != null &&
                    IA.GetMeta(p, "xunfu_" + capId) == (h.StringId ?? ""))
                    IA.SetMeta(p, "xunfu_" + capId, "");
                IA.SetMeta(h, "xunfu", "");
                IA.SetMeta(h, "xunfucarr", "");
                IA.SetMeta(h, "xunfuday", "");
                // 罢抚必须收回品级：旧版不清 office2/offcivil，罢黜者仍被考成 EnsureFiefs
                // 当作在职郡守强派 kcf 席、继续领俸。仅在其确为巡抚档（无郡守 kcf 席）时收回。
                string o2 = IA.GetMeta(h, "office2");
                if ((o2 == "1" || o2 == "2") && string.IsNullOrEmpty(IA.GetMeta(h, "kcf")))
                { IA.SetMeta(h, "office2", ""); IA.SetMeta(h, "offcivil", ""); }
                _cache = null;
            });
        }

        // ------------------------------------------------------------------
        // 到任与日结：巡抚到任，整省得治
        // ------------------------------------------------------------------

        private static int Nudge()
        {
            int moved = 0, arrived = 0;
            foreach (Province pv in All())
            {
                Hero g = pv.Governor;
                if (g == null || pv.Capital == null) continue;
                bool prisoner = false; try { prisoner = g.IsPrisoner; } catch { }
                if (prisoner) continue;   // 俘虏不得被瞬移出狱赴任、也不得到任生效
                if (IA.GetMeta(g, "xunfucarr") == "1") continue;
                MobileParty mp = g.PartyBelongedTo;
                if (mp == null)
                {
                    try { if (g.StayingInSettlement != pv.Capital) g.StayingInSettlement = pv.Capital; } catch { }
                    IA.SetMeta(g, "xunfucarr", "1");
                    arrived++;
                    continue;
                }
                // 不查 IsActive：城内驻留队伍在引擎里就是 inactive，旧版据此 continue，
                // 5 名巡抚全被判「不可赴任」，整省 Loyalty/Security/Prosperity/Militia 终身为零。
                if (mp == MobileParty.MainParty) continue;
                bool leads = false; try { leads = mp.LeaderHero == g; } catch { }
                if (!leads) continue;
                if (mp.MapEvent != null || mp.BesiegedSettlement != null || mp.Army != null) continue;
                bool inside = false;
                try { inside = mp.CurrentSettlement == pv.Capital; } catch { }
                if (!inside && mp.Position.Distance(pv.Capital.Position) > 8f)
                {
                    try { mp.SetMoveGoToSettlement(pv.Capital, MobileParty.NavigationType.Default, false); } catch { }
                    moved++;
                }
                else
                {
                    // 已在省会城内或近畿：真到任（驻衙），不再强制要求 CurrentSettlement 恰好相等。
                    // 有队伍者绝不可写 StayingInSettlement：引擎 TeleportationCampaignBehavior
                    // 会把「有 MobileParty 又驻留」的英雄塞进传送队列，HourlyTick 越界崩溃
                    // （2026-12-05 00:47 崩溃转储堆栈实证）。
                    IA.SetMeta(g, "xunfucarr", "1");
                    arrived++;
                }
            }
            return moved + arrived;
        }

        /// <summary>校验：巡抚亡故、省会失守的自动去职。</summary>
        private static int Validate()
        {
            int fixedN = 0;
            Hero p = IA.Player;
            if (p == null) return 0;
            List<Province> pvs = All();
            for (int i = 0; i < pvs.Count; i++)
            {
                if (pvs[i].Governor != null) continue;
                string gid = IA.GetMeta(p, "xunfu_" + pvs[i].CapId);
                if (string.IsNullOrEmpty(gid)) continue;
                Hero g = Hero.Find(gid);
                if (g != null)
                {
                    // 保留条件：在世、非俘虏、且本人 xunfu 键仍指本省。旧版用 XunfuEligible 判断，
                    // 而在任巡抚必然不满足其「无实职」条件，恒为 false，等于每次都误罢。
                    bool keep = IA.IsAliveAndActive(g);
                    if (keep) { try { keep = !g.IsPrisoner; } catch { } }
                    if (keep && IA.GetMeta(g, "xunfu") == pvs[i].CapId) continue;
                }
                IA.SetMeta(p, "xunfu_" + pvs[i].CapId, "");
                if (g != null) StripXunfu(g);
                fixedN++;
            }
            return fixedN;
        }

        internal static void OnDaily()
        {
            IA.Safe("Prov.OnDaily", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                Validate();
                // Nudge 当日新到任者必须立刻刷新省份快照：All() 缓存里的 AtPost 还是旧值，
                // 不失效就会让刚赴任的巡抚当天照旧「无政无绩」，等于白跑一趟。
                int justArrived = Nudge();
                if (justArrived > 0) { _cache = null; _at = DateTime.MinValue; }
                int gold = 0, acted = 0, guarded = 0, filledPosts = 0;
                bool atWar = false;
                try
                {
                    Kingdom kd = IA.PlayerKingdom;
                    atWar = kd != null && kd.FactionsAtWarWith != null && kd.FactionsAtWarWith.Count > 0;
                }
                catch { }
                foreach (Province pv in All())
                {
                    Hero g = pv.Governor;
                    if (g == null || !pv.AtPost || pv.Capital == null) continue;
                    float charm = g.GetSkillValue(DefaultSkills.Charm);
                    float stew = g.GetSkillValue(DefaultSkills.Steward);
                    float loy = 0.06f + charm / 900f;
                    float sec = 0.05f + stew / 1000f;
                    float pro = 0.12f + stew / 700f;
                    int towns = 0, castles = 0;
                    float prosSum = 0f;
                    foreach (Settlement st in pv.Forts)
                    {
                        if (st == null) continue;
                        if (st.OwnerClan == null || st.OwnerClan.Kingdom != IA.PlayerKingdom) continue;
                        if (st.Town != null)
                        {
                            st.Town.Loyalty = Math.Min(100f, st.Town.Loyalty + loy);
                            st.Town.Security = Math.Min(100f, st.Town.Security + sec);
                            st.Town.Prosperity += pro;
                            towns++; prosSum += st.Town.Prosperity;
                        }
                        else castles++;
                        try { IA.AddMilitia(st, 0.5f); } catch { }
                    }
                    int tax = Math.Max(4, (int)(prosSum * 0.02f) + castles);
                    gold += tax;
                    int gar = IADuty.AddGarrison(pv.Capital, 6 + (int)stew / 60);
                    // 守土之责：战时逐城补守军，被围之城加倍驰援。
                    int guard = 0;
                    foreach (Settlement st in pv.Forts)
                    {
                        if (st == null) continue;
                        // 当日易主之城不再驰援，避免给敌国送守军。
                        if (st.OwnerClan == null || st.OwnerClan.Kingdom != IA.PlayerKingdom) continue;
                        bool siege = false;
                        try { siege = st.IsUnderSiege; } catch { }
                        if (siege)
                        {
                            guard += IADuty.AddGarrison(st, 24);
                            IA.Notify("节度使 " + IARanks.Name(g) + " 驰援 " + SetName(st) + "。");
                        }
                        else if (atWar) guard += IADuty.AddGarrison(st, 8);
                    }
                    guarded += guard;
                    // 考成：治绩与兵备合成一镇考语，优者加叙，劣者记过。
                    int score = ProvinceScore(pv);
                    string grade = score >= 80 ? "优" : score >= 65 ? "良" : score >= 45 ? "平" : "劣";
                    IA.SetMeta(g, "pvgrade_" + pv.CapId, grade);
                    IA.SetInt(g, "pvscore", score);
                    int delta = grade == "优" ? 3 : grade == "良" ? 2 : grade == "平" ? 1 : -2;
                    IA.SetInt(g, "gov", IA.GetInt(g, "gov") + delta);
                    // 考成不是只记数字：连劣三考实罢，连优三考实加军职。
                    if (grade == "劣")
                    {
                        int bad = IA.GetInt(g, "pvb_" + pv.CapId) + 1;
                        IA.SetInt(g, "pvb_" + pv.CapId, bad);
                        IA.SetInt(g, "pvg_" + pv.CapId, 0);
                        IA.SetInt(g, "kcneg", IA.GetInt(g, "kcneg") + 1);
                        if (bad >= 3)
                        {
                            IA.Notify("考成连劣：罢 " + IARanks.Name(g) + " " + pv.Name + "节度使。");
                            IA.Log("Province " + pv.Name + ": jiedushi " + IARanks.Name(g) + " dismissed for 3 bad exams");
                            StripXunfu(g);
                            continue;
                        }
                    }
                    else
                    {
                        IA.SetInt(g, "pvb_" + pv.CapId, 0);
                        if (grade == "优")
                        {
                            int good = IA.GetInt(g, "pvg_" + pv.CapId) + 1;
                            IA.SetInt(g, "pvg_" + pv.CapId, good);
                            if (good >= 3)
                            {
                                IA.SetInt(g, "pvg_" + pv.CapId, 0);
                                IAJunZhi.AppointByGrace(g, IAJunZhi.LevelOf(g) + 1);
                                IA.Notify("考成三优：加 " + IARanks.Name(g) + " 军职一等。");
                            }
                        }
                        else IA.SetInt(g, "pvg_" + pv.CapId, 0);
                    }
                    int hired = IAKaoCheng.ProvinceHire(g, pv.Forts, 1);
                    IA.SetMeta(g, "xunfuday", IATick.Today + "|镇 " + pv.Name + "：城 " + towns + " 堡 " + castles +
                               "，省课 " + tax + " 金，守军 +" + (gar + guard) + "，辟署 " + hired +
                               " 员，考成 " + grade + " " + score);
                    IA.Log("Province " + pv.Name + "(" + SetName(pv.Capital) + "): " + IARanks.Name(g) +
                           " loy=" + loy.ToString("0.00") + " sec=" + sec.ToString("0.00") +
                           " pro=" + pro.ToString("0.00") + " militia=+0.5 tax=+" + tax +
                           " garrison=+" + (gar + guard) + " score=" + score + " grade=" + grade);
                    acted++;
                }
                if (gold > 0)
                {
                    try { p.ChangeHeroGold(gold); } catch { }
                    IABudget.Add("xunfu", gold);
                }
                // 疆土扩张后新划出的藩镇，自动择贤补授，不必等玩家一镇一镇点。
                int vacancies = 0;
                foreach (Province pv in All()) if (pv.Governor == null) vacancies++;
                if (vacancies > 0) filledPosts = AutoAppoint();
                if (filledPosts > 0) IA.Notify("新拓疆土：补授节度使 " + filledPosts + " 员。");
                if (acted > 0) IA.Log("Provinces daily: acted=" + acted + " gold=+" + gold + " guard=+" + guarded);
            });
        }

        /// <summary>
        /// 藩镇考成：忠诚三成、治安二成半、繁荣一成半、兵备三成。
        /// 兵备按各城守军占队伍上限的比例计，城防空虚会直接拉低考语。
        /// </summary>
        private static int ProvinceScore(Province pv)
        {
            return IA.Safe("Prov.Score", () =>
            {
                if (pv.Capital == null) return 0;
                float loy = 0f, sec = 0f, pros = 0f, gar = 0f;
                int towns = 0, forts = 0;
                foreach (Settlement st in pv.Forts)
                {
                    if (st == null) continue;
                    forts++;
                    if (st.Town != null)
                    {
                        towns++;
                        loy += st.Town.Loyalty;
                        sec += st.Town.Security;
                        pros += Math.Min(100f, st.Town.Prosperity / 100f);
                    }
                    try
                    {
                        if (st.Party != null && st.Party.PartySizeLimit > 0)
                            gar += Math.Min(1f, (float)st.Party.MemberRoster.TotalManCount / st.Party.PartySizeLimit);
                    }
                    catch { }
                }
                if (towns > 0) { loy /= towns; sec /= towns; pros /= towns; }
                if (forts > 0) gar /= forts;
                float score = loy * 0.30f + sec * 0.25f + pros * 0.15f + gar * 100f * 0.30f;
                return (int)Math.Max(0, Math.Min(100, score));
            }, 0);
        }

        // ------------------------------------------------------------------
        // 菜单：行省志
        // ------------------------------------------------------------------

        private static string SelectedCap()
        {
            return IA.GetMeta(IA.Player, "provsel") ?? "";
        }

        internal static void Register(CampaignGameStarter s)
        {
            IA.Safe("Prov.Register", () =>
            {
                s.AddGameMenu(MenuId, "节度使领 · 七城一镇",
                    a => IAMenu.RefreshMenu(MenuId), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("pv_status", () =>
                {
                    List<Province> pvs = All();
                    if (pvs.Count == 0)
                        return "尚无藩镇 · 需先立国或加入王国，城镇会自动划镇";
                    int filled = 0;
                    foreach (Province pv in pvs) if (pv.Governor != null) filled++;
                    return "节度使领 " + pvs.Count + " · 在任 " + filled + "/" + pvs.Count;
                });
                s.AddGameMenuOption(MenuId, "pv_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("pv.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < PerPage; i++)
                {
                    int idx = i;
                    string optId = "pv_row" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Province> pvs = All();
                        int at = IAPick.ClampPage(IAPick.GetPage("pvpage"), pvs.Count) * PerPage + idx;
                        if (at >= pvs.Count) return "";
                        Province pv = pvs[at];
                        int towns = 0, castles = 0;
                        foreach (Settlement st in pv.Forts)
                            if (st != null) { if (st.IsTown) towns++; else castles++; }
                        string gov = pv.Governor != null
                            ? IARanks.Name(pv.Governor) + (pv.AtPost ? " 在任" : " 在途")
                            : "缺";
                        string grade = pv.Governor != null ? IA.GetMeta(pv.Governor, "pvgrade_" + pv.CapId) : "";
                        string kao = string.IsNullOrEmpty(grade) ? "待考" : grade + " " + IA.GetInt(pv.Governor, "pvscore");
                        return pv.Name + " " + SetName(pv.Capital) + " " + gov +
                               " 城" + towns + "堡" + castles + " " + kao;
                    });
                    s.AddGameMenuOption(MenuId, optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Province> pvs = All();
                            return IAPick.ClampPage(IAPick.GetPage("pvpage"), pvs.Count) * PerPage + idx < pvs.Count;
                        }),
                        IAMenu.ActPage(MenuId, "pv.row" + i, () =>
                        {
                            List<Province> pvs = All();
                            int at = IAPick.ClampPage(IAPick.GetPage("pvpage"), pvs.Count) * PerPage + idx;
                            if (at < pvs.Count) IA.SetMeta(IA.Player, "provsel", pvs[at].CapId);
                        }), false, 10 + i, false, null);
                }
                s.AddGameMenuOption(MenuId, "pv_prev", "上一页",
                    IAMenu.Cond(() => IAPick.GetPage("pvpage") > 0),
                    IAMenu.ActPage(MenuId, "pv.prev", () => IAPick.SetPage("pvpage", IAPick.GetPage("pvpage") - 1)),
                    false, 30, false, null);
                s.AddGameMenuOption(MenuId, "pv_next", "下一页",
                    IAMenu.Cond(() =>
                    {
                        int total = All().Count;
                        return IAPick.ClampPage(IAPick.GetPage("pvpage"), total) + 1 < IAPick.PageCount(total);
                    }),
                    IAMenu.ActPage(MenuId, "pv.next", () => IAPick.SetPage("pvpage", IAPick.GetPage("pvpage") + 1)),
                    false, 31, false, null);

                s.AddGameMenuOption(MenuId, "pv_appoint", "命选中藩镇节度使",
                    IAMenu.Cond(() => !string.IsNullOrEmpty(SelectedCap())),
                    IAMenu.Act("pv.appoint", () =>
                    {
                        Province? pv = ByCapId(SelectedCap());
                        if (pv == null) { IA.Notify("请先点选一镇。"); return; }
                        IA.SetMeta(IA.Player, "instpick_xunfu", SelectedCap());
                        IAInstitutionBehavior.BeginPickExternal("xunfu", MenuId);
                    }), false, 20, false, null);
                s.AddGameMenuOption(MenuId, "pv_dismiss", "罢黜选中藩镇节度使",
                    IAMenu.Cond(() =>
                    {
                        Province? pv = ByCapId(SelectedCap());
                        return pv != null && pv.Value.Governor != null;
                    }),
                    IAMenu.Act("pv.dismiss", () =>
                    {
                        Province? pv = ByCapId(SelectedCap());
                        if (pv == null || pv.Value.Governor == null) return;
                        Hero g = pv.Value.Governor;
                        StripXunfu(g);
                        IA.Notify("罢 " + IARanks.Name(g) + " 节度使之任，" + pv.Value.Name + " 出缺。");
                        IA.Log("Province " + pv.Value.Name + ": jiedushi dismissed " + IARanks.Name(g));
                    }), false, 21, false, null);
                s.AddGameMenuOption(MenuId, "pv_nudge", "催节度使赴镇",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("pv.nudge", () =>
                    {
                        int n = Nudge();
                        IA.Notify(n > 0 ? "已移文 " + n + " 员节度使赴镇。" : "诸镇节度使皆已在任。");
                    }), false, 22, false, null);
                s.AddGameMenuOption(MenuId, "pv_leave", "返回内廷",
                    IAMenu.Cond(() => true), IAMenu.Act("pv.leave", () => IAMenu.Open(IAEmpire.HubId)),
                    false, 99, false, null);

                IA.Log("Provinces menus registered: ia_provinces");
            });
        }
    }
}
