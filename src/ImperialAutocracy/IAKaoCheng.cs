using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace ImperialAutocracy
{
    /// <summary>
    /// 考成法 + 赴任履职 + 节度使（含属官）。
    ///
    /// 赴任：三省六部、三公九卿等京官留京；郡县官（太守/郡守/县令）与节度使必须
    /// 到任上——有部队者每日自动移往任所（交战/围城/随军团者不夺其兵），无部队者
    /// 视为已到任。到任者亲临治理有实效（节镇安防忠诚日增）。
    ///
    /// 考成：十五日一查，按辖域 忠诚度/繁荣度/民户（经济）进退 定三级，
    /// 升降自动兑现（无须奏请亲裁）：
    ///   上考（升）→ 政绩 +4，政绩所及之爵即行晋封（武官受勋级封顶）；
    ///   同级 → 不动；
    ///   下考（降）→ 政绩 −5 并自动贬爵一等；连续两降 → 都察院弹劾罢官。
    ///   御史大夫按弹劾实绩、锦衣卫指挥使按缉查次数，同列考成升降。
    ///
    /// 节度使：三员，各领一节镇（系统点拨/移镇），节制边镇兵备；属官
    /// 行军司马（安防+战术）、节度判官（繁荣+度支）随任自动补授。
    /// 存玩家 meta：post_jd0..2 / post_jdfu0..2 / post_jdpg0..2 / post_jy / jdf_&lt;idx&gt;；
    /// 官员 meta：kcf 赴任之地、kcarr 到任、kcloy/kcpro/kchea 考成快照、
    /// kcg 最近考成（1/0/-1）、kcneg 连降、kcact 考成期内实事次数。
    /// </summary>
    internal static class IAKaoCheng
    {
        internal const int CheckInterval = 15;

        /// <summary>全朝进士存量上限：防止恩科反复造人，把家族伙伴涨到数百。</summary>
        internal const int MaxJinshi = 180;

        internal static int JinshiAlive()
        {
            return IA.Safe("KC.JinshiAlive", () =>
            {
                int n = 0;
                foreach (Hero h in Hero.AllAliveHeroes)
                    if (h != null && IA.IsAliveAndActive(h) && IA.HasFlag(h, "jinshi")) n++;
                return n;
            }, 0);
        }

        private const int JdPay = 60, FuPay = 25, PgPay = 20, JyPay = 50;
        private const int JyUpkeep = 20;   // 缇骑月费（每日由内府支给）

        // ==================================================================
        // 职位查询
        // ==================================================================

        internal static Hero HolderOf(string key)
        {
            return IA.Safe("KC.Holder", () =>
            {
                Hero p = IA.Player;
                if (p == null) return null;
                Hero h = Hero.Find(IA.GetMeta(p, key) ?? "");
                return IA.IsAliveAndActive(h) ? h : null;
            }, null);
        }

        internal static Hero JdHolder(int idx) { return HolderOf("post_jd" + idx); }
        internal static Hero JyHolder() { return HolderOf("post_jy"); }
        internal static Hero FuHolder(int idx) { return HolderOf("post_jdfu" + idx); }
        internal static Hero PgHolder(int idx) { return HolderOf("post_jdpg" + idx); }

        /// <summary>节镇：须仍在我王国的城塞，否则视为失镇（返回 null 并待补拨）。</summary>
        internal static Settlement FortOf(int idx)
        {
            return IA.Safe("KC.FortOf", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return null;
                string id = IA.GetMeta(p, "jdf_" + idx);
                if (string.IsNullOrEmpty(id)) return null;
                Settlement st = Settlement.Find(id);
                // 节镇是上州之任：节度使只驻城镇，城堡留给县令/县丞。
                if (st == null || !st.IsTown || st.OwnerClan == null) return null;
                Kingdom k = p.Clan.Kingdom;
                if (k == null || st.OwnerClan.Kingdom != k) return null;    // 节镇失守
                return st;
            }, null);
        }

        internal static string GradeTagOf(Hero h)
        {
            return IA.Safe("KC.GradeTag", () =>
            {
                if (h == null) return "未考";
                string g = IA.GetMeta(h, "kcg");
                if (g == "1") return "上考";
                if (g == "-1") return "下考";
                if (g == "0") return "中考";
                return "未考";
            }, "未考");
        }

        /// <summary>官员的赴任之地（郡塞或县城；太守由 jx_ 键定）。</summary>
        internal static Settlement FiefOf(Hero h)
        {
            return IA.Safe("KC.FiefOf", () =>
            {
                if (h == null) return null;
                string id = IA.GetMeta(h, "kcf");
                if (string.IsNullOrEmpty(id)) return null;
                return Settlement.Find(id);
            }, null);
        }

        internal static bool IsAtPost(Hero h) { return h != null && IA.GetMeta(h, "kcarr") == "1"; }

        /// <summary>该城塞是否仍属玩家所在王国（失地/旧档残留一律判否）。</summary>
        internal static bool IsRealmFief(Settlement st)
        {
            if (st == null) return false;
            Hero p = IA.Player;
            if (p == null || p.Clan == null) return false;
            Kingdom k = p.Clan.Kingdom;
            return k != null && st.OwnerClan != null && st.OwnerClan.Kingdom == k;
        }

        /// <summary>是否在任郡县图籍的太守（jx_ 键）。</summary>
        internal static bool HoldsJxSeat(Hero h)
        {
            return IA.Safe("KC.HoldsJx", () =>
            {
                if (h == null) return false;
                foreach (Settlement st in IAInstitutionBehavior.Commanderies())
                    if (st != null && IAInstitutionBehavior.Governor(st) == h) return true;
                return false;
            }, false);
        }

        // ==================================================================
        // 任命
        // ==================================================================

        internal static void AppointJd(int idx, Hero h)
        {
            IA.Safe("KC.AppointJd", () =>
            {
                if (h == null || idx < 0 || idx > 2) return;
                Hero p = IA.Player;
                // 旧任若被改替，清其节度标记
                Hero old = JdHolder(idx);
                if (old != null && old != h) IA.SetMeta(old, "jd", "");
                IA.SetMeta(p, "post_jd" + idx, h.StringId ?? "");
                IA.SetMeta(h, "jd", idx.ToString());
                IA.SetMeta(h, "kcg", ""); IA.SetMeta(h, "kcneg", ""); IA.SetMeta(h, "kcarr", "");
                Settlement ft = AssignFort(idx, null);
                IAPolitics.OnAppointed(h);
                IA.Notify("诏拜 " + IARanks.Name(h) + " 为节度使·第" + (idx + 1) + "镇" +
                          (ft != null ? "，节镇 " + SetName(ft) : "（节镇待拨，明日点定）") + "。");
                IA.Log("KC AppointJd " + idx + " = " + IARanks.Name(h) + " fort=" + (ft != null ? ft.StringId : "none"));
            });
        }

        internal static void AppointJy(Hero h)
        {
            IA.Safe("KC.AppointJy", () =>
            {
                if (h == null) return;
                Hero p = IA.Player;
                Hero old = JyHolder();
                if (old != null && old != h) IA.SetMeta(old, "jy", "");
                IA.SetMeta(p, "post_jy", h.StringId ?? "");
                IA.SetMeta(h, "jy", "1");
                IA.SetMeta(h, "kcg", ""); IA.SetMeta(h, "kcneg", "");
                IAPolitics.OnAppointed(h);
                IA.Notify("诏拜 " + IARanks.Name(h) + " 为锦衣卫指挥使。");
                IA.Log("KC AppointJy = " + IARanks.Name(h));
            });
        }

        /// <summary>点拨节镇：explicit 为空则取距该将最近且未被占用的我方城塞。</summary>
        internal static Settlement AssignFort(int idx, Settlement explicitSt)
        {
            return IA.Safe("KC.AssignFort", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return null;
                if (explicitSt != null && explicitSt.IsTown &&
                    explicitSt.OwnerClan != null && explicitSt.OwnerClan.Kingdom == p.Clan.Kingdom)
                {
                    IA.SetMeta(p, "jdf_" + idx, explicitSt.StringId ?? "");
                    return explicitSt;
                }
                Hero jd = JdHolder(idx);
                Settlement best = null; float bestD = float.MaxValue;
                MobileParty jdp = jd != null && jd.PartyBelongedTo != null ? jd.PartyBelongedTo
                                : (p.PartyBelongedTo != null ? p.PartyBelongedTo : MobileParty.MainParty);
                foreach (Settlement st in IAInstitutionBehavior.Commanderies())
                {
                    if (st == null || !st.IsTown) continue;   // 节度使不驻城堡
                    if (FortTakenByOther(idx, st)) continue;
                    float d = jdp != null ? st.Position.Distance(jdp.Position) : 0f;
                    if (d < bestD) { bestD = d; best = st; }
                }
                if (best != null) IA.SetMeta(p, "jdf_" + idx, best.StringId ?? "");
                return best;
            }, null);
        }

        private static bool FortTakenByOther(int idx, Settlement st)
        {
            for (int i = 0; i < 3; i++)
            {
                if (i == idx) continue;
                Settlement o = FortOf(i);
                if (o != null && o.StringId == st.StringId) return true;
            }
            return false;
        }

        private static string SetName(Settlement st)
        {
            return st != null && st.Name != null ? st.Name.ToString() : "?";
        }

        /// <summary>各官职守一览（考成菜单文案用）。</summary>
        internal static string DutyOf(string role)
        {
            switch (role)
            {
                case "太守": return "安民";
                case "郡守": return "劝农";
                case "县令": return "守堡";
                case "节度使": return "整兵";
                default: return "各司其职";
            }
        }

        /// <summary>免职：罢其节钺，清任所与考成痕迹，归第听调。</summary>
        internal static void FreeJd(int idx)
        {
            IA.Safe("KC.FreeJd", () =>
            {
                if (idx < 0 || idx > 2) return;
                Hero p = IA.Player;
                Hero jd = JdHolder(idx);
                if (jd == null) { IA.Notify("第" + (idx + 1) + "镇节度使本就缺任。"); return; }
                IA.SetMeta(p, "post_jd" + idx, "");
                IA.SetMeta(jd, "jd", "");
                IA.SetMeta(jd, "jdfu", "");
                IA.SetMeta(jd, "jdpg", "");
                // 属官随镇而罢：清该镇行军司马/判官及其英雄侧标记，免得留下无主的死键。
                Hero fu = FuHolder(idx);
                Hero pg = PgHolder(idx);
                if (fu != null) IA.SetMeta(fu, "jdfu", "");
                if (pg != null) IA.SetMeta(pg, "jdpg", "");
                IA.SetMeta(p, "post_jdfu" + idx, "");
                IA.SetMeta(p, "post_jdpg" + idx, "");
                IA.SetMeta(jd, "kcarr", "");
                IA.SetMeta(jd, "kcg", "");
                IA.SetMeta(jd, "kcneg", "");
                IA.Notify("诏免 " + IARanks.Name(jd) + " 节度使之职。");
                IA.Log("KC FreeJd " + idx + " (" + IARanks.Name(jd) + ")");
            });
        }

        // ==================================================================
        // 考成对象（赴任 + 考成共用）
        // ==================================================================

        private struct Sub { internal Hero H; internal Settlement Post; internal string Role; }

        // 名单缓存：菜单每 0.3 秒刷新一次，每次都要遍历全图据点与全图英雄。
        // 这部分改成只读 + 800ms 缓存；拨任所（写档）统一交给日结的 EnsureFiefs。
        private static List<Sub> _subCache;
        private static DateTime _subCacheAt;
        private const double SubCacheMs = 800;

        /// <summary>只读：当前在辖的郡守/县令/太守/节度使（不含未拨任所者）。</summary>
        private static List<Sub> Subjects()
        {
            DateTime now = DateTime.UtcNow;
            if (_subCache != null && (now - _subCacheAt).TotalMilliseconds < SubCacheMs) return _subCache;

            var list = new List<Sub>();
            IA.Safe("KC.Subjects", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                // 太守（郡县图籍 jx_ 键）
                foreach (Settlement st in IAInstitutionBehavior.Commanderies())
                {
                    Hero g = IAInstitutionBehavior.Governor(st);
                    if (g != null && IA.IsAliveAndActive(g))
                        list.Add(new Sub { H = g, Post = st, Role = "太守" });
                }
                // 郡守 / 县令（朝 Officials 品级 2/3，文官轨）
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || !IA.IsAliveAndActive(h)) continue;
                    if (!string.IsNullOrEmpty(IA.GetMeta(h, "xunfu"))) continue;   // 巡抚自成一途，不入郡守/县令考成
                    string o2 = IA.GetMeta(h, "office2");
                    string dep = IA.GetMeta(h, "dep");
                    bool isMain = (o2 == "2" || o2 == "3") && IA.GetMeta(h, "offcivil") == "1";
                    bool isDeputy = !isMain && (dep == "郡丞" || dep == "县丞");
                    if (!isMain && !isDeputy) continue;
                    Settlement f = FiefOf(h);
                    // 任所不合职守（县令挂属县、郡守挂城堡）或尚未拨给：视为未到任，
                    // 由日结 EnsureFiefs 收回重拨；此处只读，绝不在菜单刷新时写档。
                    if (f == null) continue;
                    if (isMain)
                    {
                        if (o2 == "3" && !f.IsCastle) continue;
                        if (o2 == "2" && f.IsCastle) continue;
                        list.Add(new Sub { H = h, Post = f, Role = o2 == "2" ? "郡守" : "县令" });
                    }
                    else
                    {
                        if (dep == "县丞" && !f.IsCastle) continue;
                        if (dep == "郡丞" && f.IsCastle) continue;
                        list.Add(new Sub { H = h, Post = f, Role = dep });
                    }
                }
                // 节度使
                for (int i = 0; i < 3; i++)
                {
                    Hero jd = JdHolder(i);
                    if (jd == null) continue;
                    Settlement ft = FortOf(i);
                    if (ft != null) list.Add(new Sub { H = jd, Post = ft, Role = "节度使" });
                }

                // 去重：同一英雄可能同时满足「太守（jx_）」与「郡守（office2）」两路，
                // 或兼任两郡太守，会在日结里被结算两遍（繁荣/治安/民兵翻倍）。按人+任所+职名去重。
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var uniq = new List<Sub>(list.Count);
                foreach (Sub s in list)
                {
                    string key = (s.H != null ? s.H.StringId : "") + "|" +
                                 (s.Post != null ? s.Post.StringId : "") + "|" + (s.Role ?? "");
                    if (seen.Add(key)) uniq.Add(s);
                }
                list.Clear();
                list.AddRange(uniq);
            });

            _subCache = list;
            _subCacheAt = now;
            return list;
        }

        internal static void InvalidateSubjects() { _subCache = null; }

        /// <summary>
        /// 日结：为郡守/县令/郡丞/县丞拨任所（城官守城镇、堡官守城堡），并收回不合职守的旧任所。
        /// 写档集中在这里，显示路径只读，避免菜单刷新时反复写入。
        /// </summary>
        internal static void EnsureFiefs()
        {
            var _sw = System.Diagnostics.Stopwatch.StartNew();   // 工单D：拨任所耗时
            IA.Safe("KC.EnsureFiefs", () =>
            {
                Hero p = IA.Player;
                if (p == null) return;
                int changed = 0;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || !IA.IsAliveAndActive(h)) continue;
                    if (IA.GetMeta(h, "offcivil") != "1") continue;
                    if (!string.IsNullOrEmpty(IA.GetMeta(h, "xunfu"))) continue;   // 巡抚不占郡守任所、不被强派 kcf
                    string o2 = IA.GetMeta(h, "office2");
                    string dep = IA.GetMeta(h, "dep");
                    bool main = o2 == "2" || o2 == "3";
                    bool deputy = !main && (dep == "郡丞" || dep == "县丞");
                    if (!main && !deputy) continue;

                    Settlement f = FiefOf(h);
                    // 任所必须仍在本国版图：失城/旧档残留的 kcf 若不清，官员会被当成
                    // 「已有任所」而永远排不进待选池，系统只好不断开恩科造新人。
                    if (f != null && !IsRealmFief(f))
                    {
                        IA.SetMeta(h, "kcf", "");
                        IA.SetMeta(h, "kcarr", "");
                        changed++;
                        f = null;
                    }
                    bool wantCastle = o2 == "3" || dep == "县丞";
                    bool wrong = f != null && (wantCastle ? !f.IsCastle : f.IsCastle);
                    if (wrong) { IA.SetMeta(h, "kcf", ""); IA.SetMeta(h, "kcarr", ""); changed++; f = null; }
                    if (f == null)
                    {
                        int grade = main ? (o2 == "2" ? 2 : 3) : (dep == "郡丞" ? 4 : 5);
                        TryAssignFief(h, grade);
                        if (FiefOf(h) != null) changed++;
                    }
                }
                // 太守是上州之任：旧档若把太守挂在城堡，收回改由县令守土。
                foreach (Settlement st in IAInstitutionBehavior.Commanderies())
                {
                    if (st == null || !st.IsCastle) continue;
                    Hero g = IAInstitutionBehavior.Governor(st);
                    if (g == null) continue;
                    IA.SetMeta(p, "jx_" + (st.StringId ?? ""), "");
                    IAInstitutionBehavior.InvalidateJx();
                    IA.Log("KC.EnsureFiefs: governor removed from castle " + SetName(st) + " (" + IARanks.Name(g) + ")");
                    changed++;
                }
                // 节镇若仍指城堡，撤销由日结改拨城镇。
                for (int i = 0; i < 3; i++)
                {
                    string id = IA.GetMeta(p, "jdf_" + i);
                    if (string.IsNullOrEmpty(id)) continue;
                    Settlement ft = Settlement.Find(id);
                    if (ft != null && ft.IsTown) continue;
                    IA.SetMeta(p, "jdf_" + i, "");
                    IA.Log("KC.EnsureFiefs: jiedu fort removed from castle " + SetName(ft) + " (" + (i + 1) + ")");
                    changed++;
                }
                if (changed > 0) { IA.Log("KC.EnsureFiefs: adjusted " + changed + " assignments"); InvalidateSubjects(); }
                if (_sw.ElapsedMilliseconds > 200) IA.Log("KC.EnsureFiefs: cost=" + _sw.ElapsedMilliseconds + "ms");   // 工单D
            });
        }

        // ==================================================================
        // 守令员额：一城三席、一堡三席（主官 + 两佐贰）
        // 主官走 office2（2 郡守 / 3 县令），佐贰走 dep 键（郡丞 / 县丞），
        // 不入京官品级序列，免得与三省六部的升降纠缠；但同样要本人到任、同样有政绩。
        // ==================================================================

        internal const int DeputiesPerFief = 2;

        private struct Seat { internal Settlement St; internal int Grade; }   // 2郡守 3县令 4郡丞 5县丞

        internal static string DepOf(Hero h) { return h == null ? "" : (IA.GetMeta(h, "dep") ?? ""); }

        /// <summary>某城/堡已到任的佐贰人数（按职名分别计）。</summary>
        private static int DeputyCount(Dictionary<string, int> depCount, Settlement st, string role)
        {
            if (depCount == null || st == null || string.IsNullOrEmpty(st.StringId)) return 0;
            int n;
            return depCount.TryGetValue(st.StringId + "|" + role, out n) ? n : 0;
        }

        /// <summary>一次遍历，扫出「主官占位」与「佐贰人名数」，供缺额计算与补拨共用。</summary>
        private static void ScanSeats(Dictionary<string, bool> mainTaken, Dictionary<string, int> depCount)
        {
            if (mainTaken != null) mainTaken.Clear();
            if (depCount != null) depCount.Clear();
            foreach (Hero h in Hero.AllAliveHeroes)
            {
                if (h == null || !IA.IsAliveAndActive(h)) continue;
                string sid = IA.GetMeta(h, "kcf");
                if (string.IsNullOrEmpty(sid)) continue;
                string o2 = IA.GetMeta(h, "office2");
                if (o2 == "2" || o2 == "3")
                {
                    if (mainTaken != null) mainTaken[sid] = true;
                    continue;
                }
                string dep = IA.GetMeta(h, "dep");
                if (!string.IsNullOrEmpty(dep) && depCount != null)
                {
                    string k = sid + "|" + dep;
                    int n;
                    depCount.TryGetValue(k, out n);
                    depCount[k] = n + 1;
                }
            }
        }

        /// <summary>当前空缺席位：城镇（郡守缺则补主官，佐贰至两员）、城堡（县令 + 佐贰两员）。</summary>
        private static List<Seat> VacantSeatList()
        {
            var list = new List<Seat>();
            var mainTaken = new Dictionary<string, bool>(StringComparer.Ordinal);
            var depCount = new Dictionary<string, int>(StringComparer.Ordinal);
            ScanSeats(mainTaken, depCount);

            // 节度使节镇自有镇将，不另派守令（与旧 FiefTaken 的口径一致）。
            var forts = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < 3; i++)
            {
                Settlement ft = FortOf(i);
                if (ft != null && !string.IsNullOrEmpty(ft.StringId)) forts.Add(ft.StringId);
            }

            foreach (Settlement st in IAInstitutionBehavior.Commanderies())
            {
                if (st == null || string.IsNullOrEmpty(st.StringId)) continue;
                if (forts.Contains(st.StringId)) continue;
                bool town = st.IsTown;
                if (!town && !st.IsCastle) continue;
                bool taken;
                mainTaken.TryGetValue(st.StringId, out taken);
                if (town)
                {
                    // 太守（jx_ 图籍）兼领者不再设郡守，佐贰照设。
                    if (!taken && IAInstitutionBehavior.Governor(st) == null)
                        list.Add(new Seat { St = st, Grade = 2 });
                    string role = "郡丞";
                    for (int i = DeputyCount(depCount, st, role); i < DeputiesPerFief; i++)
                        list.Add(new Seat { St = st, Grade = 4 });
                }
                else
                {
                    if (!taken) list.Add(new Seat { St = st, Grade = 3 });
                    string role = "县丞";
                    for (int i = DeputyCount(depCount, st, role); i < DeputiesPerFief; i++)
                        list.Add(new Seat { St = st, Grade = 5 });
                }
            }
            return list;
        }

        /// <summary>授一席：主官写 office2，佐贰写 dep；到任标记一律清空，须本人走一趟。</summary>
        private static void AssignSeat(Hero h, Settlement st, int grade)
        {
            if (h == null || st == null) return;
            // 一人一职：授守令前先摘掉其全部旧职（中央/地方/军职一并清），
            // 否则旧版会出现「有官无俸」与「县令兼任尚书」两种兼职。
            ImperialCabinetBehavior.StripAllOfficials(h);
            if (grade == 4 || grade == 5)
            {
                IA.SetMeta(h, "dep", grade == 4 ? "郡丞" : "县丞");
                IA.SetMeta(h, "office2", "");
            }
            else
            {
                IA.SetMeta(h, "dep", "");
                IA.SetMeta(h, "office2", grade.ToString());
            }
            IA.SetMeta(h, "offcivil", "1");
            IA.SetMeta(h, "kcf", st.StringId ?? "");
            IA.SetMeta(h, "kcarr", "");
            IA.SetMeta(h, "kcg", "");
            IA.SetInt(h, "kcday", IATick.Today);   // 授职日：履职页据以显示「在途 N 日」
            if (IA.GetInt(h, "gov") < 15) IA.SetInt(h, "gov", 20);
            // jinshi 是「科举出身」的永久功名，不是「候补」标记。
            // 旧版授职即清除，导致每任一名官就永久少一名进士，系统只好不断开恩科造人；
            // 官员去职后也因失去功名而无法再入待选池。是否在任由 kcf/京职判定即可。
        }

        /// <summary>
        /// 从下一级在任官中挑一人升补：品级数字更大者为更低一阶。
        /// 必须已有任所（在途者先到任，不参与迁转），且非巡抚。
        /// </summary>
        private static Hero FindLowerOfficial(int targetGrade)
        {
            Hero best = null;
            int bestScore = -1;
            foreach (Hero h in Hero.AllAliveHeroes)
            {
                if (h == null || !IA.IsAliveAndActive(h)) continue;
                if (IA.GetMeta(h, "offcivil") != "1") continue;
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "xunfu"))) continue;
                string o2 = IA.GetMeta(h, "office2");
                string dep = IA.GetMeta(h, "dep") ?? "";
                int g = 0;
                if (o2 == "2") g = 2;
                else if (o2 == "3") g = 3;
                else if (dep == "郡丞") g = 4;
                else if (dep == "县丞") g = 5;
                if (g <= targetGrade) continue;                 // 只从更低一阶里升
                if (string.IsNullOrEmpty(IA.GetMeta(h, "kcf"))) continue;   // 须已到任
                int sc = IA.GetInt(h, "gov") + IA.GetInt(h, "caixue");
                if (sc > bestScore) { bestScore = sc; best = h; }
            }
            return best;
        }

        /// <summary>
        /// 自动补官：考成后逐级递补。高位缺员由下一级在任官升任，
        /// 最低的郡丞/县丞无人可升时以白身充任，白身自此进入官员序列，
        /// 下一轮考成即可凭政绩再升。
        /// </summary>
        internal static int AutoFillPositions()
        {
            return IA.Safe("KC.AutoFill", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return 0;

                int promoted = 0, fresh = 0, created = 0;
                var pool = WardenPool(p);
                pool.Sort((a, b) => Score(b).CompareTo(Score(a)));

                // 多轮递补：补一个高位会空出原职，再往下一级补，直到无缺可补。
                for (int pass = 0; pass < 10; pass++)
                {
                    var vac = VacantSeatList();
                    if (vac.Count == 0) break;
                    vac.Sort((a, b) => a.Grade.CompareTo(b.Grade));   // 先补高品
                    int filled = 0;
                    foreach (Seat seat in vac)
                    {
                        if (seat.Grade == 2 && CivilPostsOf(2) >= MaxJunshouPosts) continue;
                        if (seat.Grade == 3 && CivilPostsOf(3) >= MaxXianlingPosts) continue;

                        bool isFresh = false;
                        Hero pick = FindLowerOfficial(seat.Grade);
                        if (pick == null && seat.Grade >= 4)
                        {
                            // 白身只补最低两阶（郡丞/县丞）；县令、郡守一律由在任官递升，
                            // 避免白身越级。恩科每轮至多造 8 人，余缺下轮再补。
                            if (pool.Count == 0 && created < 8 && JinshiAlive() < MaxJinshi)
                            {
                                Hero nw = IAInstitutionBehavior.MakeScholar("恩科进士");
                                if (nw != null)
                                {
                                    IA.SetInt(nw, "gov", 12 + MBRandom.RandomInt(10));
                                    pool.Add(nw);
                                    created++;
                                }
                            }
                            if (pool.Count > 0) { pick = pool[0]; pool.RemoveAt(0); isFresh = true; }
                        }
                        if (pick == null) continue;

                        AssignSeat(pick, seat.St, seat.Grade);
                        if (!string.IsNullOrEmpty(IA.GetMeta(pick, "kcf")) && !isFresh)
                            IA.Log("KC autofill promote: " + IARanks.Name(pick) + " -> 品 " + seat.Grade + " @ " + SetName(seat.St));
                        if (isFresh) fresh++; else promoted++;
                        filled++;
                    }
                    InvalidateSubjects();
                    if (filled == 0) break;
                }

                if (promoted + fresh > 0)
                {
                    GoToPost();
                    InvalidateSubjects();
                    IA.Notify("考成递补：升任 " + promoted + " 员，白身补授 " + fresh + " 员。");
                    IA.Log("KC autofill: promoted=" + promoted + " fresh=" + fresh +
                           " created=" + created + " vacantLeft=" + VacantSeats());
                    ImperialDynastyBehavior.Annal("考成递补：升任 " + promoted + " 员，白身补授 " + fresh + " 员。");
                }
                return promoted + fresh;
            }, 0);
        }

        /// <summary>缺员席位数：城镇无主官算一席，佐贰不足各按差数计；城堡同理。</summary>
        internal static int VacantSeats()
        {
            return IA.Safe("KC.VacantSeats", () => VacantSeatList().Count, 0);
        }

        /// <summary>把某人直接补到指定品级的空缺任所；无缺可补返回 null。</summary>
        internal static Settlement AppointVacant(Hero h, int grade)
        {
            if (h == null) return null;
            foreach (Seat s in VacantSeatList())
            {
                if (s.Grade != grade) continue;
                AssignSeat(h, s.St, grade);
                return s.St;
            }
            return null;
        }

        /// <summary>
        /// 简派守令：一城三席（郡守 + 两郡丞）、一堡三席（县令 + 两县丞），
        /// 以本族子弟、门生、进士按才具补缺；主官先派，佐贰随后。
        /// 这里只授「任所」与职名，人还得自己走马上任（GoToPost 每日推），
        /// 所以点完不会立刻生效 —— 这才是「赴任」，不是凭空多一行文字。
        /// </summary>
        internal static void OneClickWardens()
        {
            IA.Safe("KC.Wardens", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return;

                var pool = WardenPool(p);

                // 主官席在前（好手牧大城），佐贰席随后；各按 郡守 → 县令 → 郡丞 → 县丞 排。
                List<Seat> vac = VacantSeatList();
                var seats = new List<Seat>();
                foreach (Seat s in vac) if (s.Grade == 2) seats.Add(s);
                foreach (Seat s in vac) if (s.Grade == 3) seats.Add(s);
                foreach (Seat s in vac) if (s.Grade == 4) seats.Add(s);
                foreach (Seat s in vac) if (s.Grade == 5) seats.Add(s);

                // 人手不济则开恩科（一次至多 24 人，免得一夕之间满朝新贵），余缺下次再补。
                // 进士存量已满则不再造人，先用尽现有待选者，避免伙伴名册无限膨胀。
                int enke = 0;
                int room = Math.Max(0, MaxJinshi - JinshiAlive());
                int deficit = Math.Min(Math.Min(seats.Count - pool.Count, 24), room);
                for (int k = 0; k < deficit; k++)
                {
                    Hero nw = IAInstitutionBehavior.MakeScholar("恩科进士");
                    if (nw == null) break;                  // 造人不成就此打住，余缺照实报
                    IA.SetInt(nw, "gov", 18 + MBRandom.RandomInt(14));
                    pool.Add(nw);
                    enke++;
                }
                if (enke > 0)
                {
                    IA.Log("KC warden exam: 恩科取士 " + enke + " 人，补守令之缺");
                    ImperialDynastyBehavior.Annal("守令缺员，特开恩科，取士 " + enke + " 人。");
                }

                pool.Sort((a, b) => Score(b).CompareTo(Score(a)));   // 才具高者先挑

                int towns = 0, castles = 0, jc = 0, xc = 0, i = 0;
                foreach (Seat s in seats)
                {
                    if (i >= pool.Count) break;
                    if (s.Grade == 2 && CivilPostsOf(2) >= MaxJunshouPosts) continue;
                    if (s.Grade == 3 && CivilPostsOf(3) >= MaxXianlingPosts) continue;

                    Hero h = pool[i++];
                    AssignSeat(h, s.St, s.Grade);
                    if (s.Grade == 2) towns++;
                    else if (s.Grade == 3) castles++;
                    else if (s.Grade == 4) jc++;
                    else xc++;
                }
                InvalidateSubjects();
                GoToPost();                            // 即刻移文：无兵者入城驻衙，有兵者就道
                InvalidateSubjects();

                int left = VacantSeats();
                IA.Notify("简派郡守 " + towns + " 员、县令 " + castles + " 员、郡丞 " + jc + " 员、县丞 " + xc +
                          " 员，皆已移文赴任" +
                          (enke > 0 ? "（恩科补授 " + enke + " 人）" : "") +
                          (left > 0 ? "；尚缺 " + left + " 席，宜再开科。" : "；守令佐贰已备。"));
                IA.Log("KC wardens: towns=" + towns + " castles=" + castles +
                       " juncheng=" + jc + " xiancheng=" + xc +
                       " enke=" + enke + " vacantLeft=" + left);
                ImperialDynastyBehavior.Annal("简派守令：郡守 " + towns + " 员、县令 " + castles +
                                             " 员，郡丞 " + jc + " 员、县丞 " + xc + " 员。");
            });
        }

        /// <summary>可派为守令的人：本族子弟、进士；须无任所、无京职、无其他差遣。</summary>
        private static List<Hero> WardenPool(Hero p)
        {
            var pool = new List<Hero>();
            foreach (Hero h in Hero.AllAliveHeroes)
            {
                if (h == null || h == p || !IA.IsAliveAndActive(h)) continue;
                if (h.Clan == null) continue;
                bool ours = h.Clan == p.Clan || IA.HasFlag(h, "jinshi");
                if (!ours) continue;
                if (h.Clan != p.Clan && h.Clan.Settlements != null && h.Clan.Settlements.Count > 0) continue;
                string kcf = IA.GetMeta(h, "kcf");
                // 只有任所仍在本国的人算「在任」；失地残留的 kcf 视同白身，可重新授职。
                if (!string.IsNullOrEmpty(kcf) && IsRealmFief(Settlement.Find(kcf))) continue;
                // 藩王已出一镇，不再兼守令/佐贰，否则 AssignSeat 会剥掉封藩带来的任命。
                if (IA.HasFlag(h, "vassal") || !string.IsNullOrEmpty(IA.GetMeta(h, "feoff"))) continue;
                // 诏狱在案或流放者不得补官。
                if (IA.HasFlag(h, "exiled") || IAJail.HasOpenCase(h)) continue;
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "jd"))) continue;
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "jy"))) continue;
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "aux"))) continue;
                if (HoldsJxSeat(h)) continue;
                if (HasCourtPost(h)) continue;
                if (h.PartyBelongedTo == MobileParty.MainParty) continue;       // 随驾者不夺
                pool.Add(h);
            }
            return pool;
        }

        private static bool HasCourtPost(Hero h)
        {
            if (h == null) return false;
            string hid = h.StringId ?? "";
            // 中央任命真相源在玩家侧：post_<职>=英雄 StringId、bu_<部>/buz_<部>=StringId。
            // 旧实现只扫英雄侧，英雄侧根本没有 post_ 键，六部键也不叫 bu_/buz_（而是 bu/buz），
            // 这道闸门因此恒为 false：一键铨叙刚拜的尚书/侍中被同一次点击的守令补授抓走，
            // AssignSeat → StripAllOfficials 当场抹掉中央任命（日志实锤同一批人两秒内被剥）。
            Hero p = IA.Player;
            if (p != null && hid.Length > 0)
            {
                foreach (var kv in IA.ReadMeta(p))
                {
                    if (string.IsNullOrEmpty(kv.Value) || kv.Value != hid) continue;
                    string kp = kv.Key ?? "";
                    if (kp.StartsWith("post_", StringComparison.Ordinal) ||
                        kp.StartsWith("bu_", StringComparison.Ordinal) ||
                        kp.StartsWith("buz_", StringComparison.Ordinal) ||
                        kp.StartsWith("xunfu_", StringComparison.Ordinal) ||
                        kp.StartsWith("jx_", StringComparison.Ordinal)) return true;
                }
            }
            if (!string.IsNullOrEmpty(IAOfficials.RoleOf(h))) return true;
            var meta = IA.ReadMeta(h);
            foreach (var kv in meta)
            {
                string k = kv.Key;
                if (string.IsNullOrEmpty(k)) continue;
                if (string.IsNullOrEmpty(kv.Value)) continue;
                // 英雄侧真实键名；带下划线的仅兼容旧档。
                if (k == "bu" || k == "buz" || k == "instpost" || k == "xunfu" ||
                    k == "jd" || k == "jy") return true;
                if (k.StartsWith("post_", StringComparison.Ordinal) ||
                    k.StartsWith("bu_", StringComparison.Ordinal) ||
                    k.StartsWith("buz_", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static int Score(Hero h)
        {
            int s = IA.GetInt(h, "caixue") + IA.GetInt(h, "gov");
            if (IA.HasFlag(h, "jinshi")) s += 40;
            if (h.Clan == IA.Player.Clan) s += 10;
            return s;
        }

        /// <summary>按品级拨一席空位：郡守/郡丞在城镇，县令/县丞在城堡；席位已满则留缺待补。</summary>
        private static void TryAssignFief(Hero h, int grade)
        {
            IA.Safe("KC.AssignFief", () =>
            {
                if (h == null) return;
                foreach (Seat s in VacantSeatList())
                {
                    if (s.Grade != grade) continue;
                    AssignSeat(h, s.St, grade);
                    IA.Log("KC fief assigned: " + IARanks.Name(h) + " -> " + SetName(s.St) +
                           " (" + GradeName(grade) + ")");
                    return;
                }
            });
        }

        internal static string GradeName(int grade)
        {
            if (grade == 2) return "郡守";
            if (grade == 3) return "县令";
            if (grade == 4) return "郡丞";
            if (grade == 5) return "县丞";
            return "官";
        }

        // ==================================================================
        // 每日：实效 / 赴任 / 考成 / 俸禄
        // ==================================================================

        internal static void OnDaily()
        {
            IA.Safe("KC.OnDaily", () =>
            {
                Hero p = IA.Player;
                if (p == null || p.Clan == null) return;

                // 1) 外官实效（亲临到任方生效——赴任才有职权，缺席者无政）
                // 先拨/收回任所：郡守守城镇、县令守城堡，不合职守者当日改派。
                EnsureFiefs();
                InvalidateSubjects();
                for (int i = 0; i < 3; i++)
                {
                    IA.Safe("KC.JdDuty", () =>
                    {
                        Settlement ft = FortOf(i);
                        if (ft == null || ft.Town == null) return;
                        Hero jd = JdHolder(i);
                        // 节度使主官的日结实效由 IADuty.OnDaily 统一发放（此处旧版再发一遍 =
                        // 治安/忠诚/民兵双倍增长）。属官行军司马/判官 IADuty 未覆盖，保留在此。
                        Hero fu = FuHolder(i);
                        if (fu != null && IsAtPost(fu))
                            ft.Town.Security += 0.3f + fu.GetSkillValue(DefaultSkills.Tactics) / 400f;
                        Hero pg = PgHolder(i);
                        if (pg != null && IsAtPost(pg))
                            ft.Town.Prosperity += 1.0f;
                    });
                }

                // 1b) 郡守 / 县令 / 太守的亲民实效（到任方生效）
                IA.Safe("KC.CivDuty", () =>
                {
                    foreach (Sub sub in Subjects())
                    {
                        Hero h = sub.H;
                        Settlement post = sub.Post;
                        if (h == null || post == null || !IA.IsAliveAndActive(h) || !IsAtPost(h)) continue;
                        // 郡守/县令的亲民实效由 IADuty.OnDaily 统一发放（旧版双日结致繁荣/治安/民兵翻倍）。
                        // 本处只保留 IADuty 未覆盖的太守/郡丞/县丞佐贰分支。
                        if (sub.Role == "郡守" || sub.Role == "县令") continue;
                        if (sub.Role == "郡守" && post.Town != null)
                        {
                            post.Town.Prosperity += 0.6f + h.GetSkillValue(DefaultSkills.Steward) / 300f;
                            post.Town.Loyalty += 0.12f;
                            IA.AddMilitia(post, 1f);
                        }
                        else if (sub.Role == "县令" && post.IsFortification)
                        {
                            // 县令守堡：以城堡民兵与城防为政（堡无以为民，惟守土是务）
                            IA.AddMilitia(post, 1.2f);
                            if (post.Town != null)
                            {
                                post.Town.Security += 0.25f + h.GetSkillValue(DefaultSkills.Tactics) / 500f;
                                post.Town.Loyalty += 0.08f;
                            }
                        }
                        else if (sub.Role == "太守" && post.Town != null)
                        {
                            post.Town.Loyalty += 0.1f;
                            post.Town.Security += 0.15f;
                            IA.AddMilitia(post, 1f);
                        }
                        else if (sub.Role == "郡丞" && post.Town != null)
                        {
                            // 郡丞佐治：勾稽簿书，劝课劝输，不主一郡之政，故效减半。
                            post.Town.Prosperity += 0.25f + h.GetSkillValue(DefaultSkills.Steward) / 700f;
                            IA.AddMilitia(post, 0.4f);
                        }
                        else if (sub.Role == "县丞" && post.IsFortification)
                        {
                            // 县丞守堡：点视民兵、巡城，佐县令而不管民。
                            IA.AddMilitia(post, 0.5f);
                            if (post.Town != null) post.Town.Security += 0.1f;
                        }
                    }
                });

                // 2) 节镇失守自动补拨
                for (int i = 0; i < 3; i++)
                    if (JdHolder(i) != null && FortOf(i) == null) AssignFort(i, null);

                // 3) 缇骑月费
                IA.Safe("KC.JyUpkeep", () =>
                {
                    Hero jy = JyHolder();
                    if (jy == null) return;
                    if (p.Gold >= JyUpkeep) p.ChangeHeroGold(-JyUpkeep);
                    else IA.SetInt(p, "jyunpaid", 1);
                });

                // 4) 赴任
                GoToPost();

                // 5) 考成：十五日一查
                if (IATick.Today % CheckInterval == 0)
                {
                    Examine(p);
                    CensorAudit(p);
                }

                // 6) 公卿月俸（实发到人，欠俸不造钱）
                PaySalaries(p);
            });
        }

        private static void PaySalaries(Hero p)
        {
            IA.Safe("KC.Pay", () =>
            {
                int total = 0;
                var pays = new List<KeyValuePair<Hero, int>>();
                for (int i = 0; i < 3; i++)
                {
                    Hero jd = JdHolder(i); if (jd != null) { total += JdPay; pays.Add(new KeyValuePair<Hero, int>(jd, JdPay)); }
                    Hero fu = FuHolder(i); if (fu != null) { total += FuPay; pays.Add(new KeyValuePair<Hero, int>(fu, FuPay)); }
                    Hero pg = PgHolder(i); if (pg != null) { total += PgPay; pays.Add(new KeyValuePair<Hero, int>(pg, PgPay)); }
                }
                Hero jy = JyHolder(); if (jy != null) { total += JyPay; pays.Add(new KeyValuePair<Hero, int>(jy, JyPay)); }
                if (total <= 0) return;
                if (p.Gold < total)
                {
                    if (IATick.Throttle("kc.unpaid", 600f))
                        IA.Notify("内府欠俸 " + total + " 金。");
                    return;
                }
                p.ChangeHeroGold(-total);
                foreach (var kv in pays) kv.Key.ChangeHeroGold(kv.Value);
                IA.Log("KC salaries paid: total=" + total + " holders=" + pays.Count);
            });
        }

        /// <summary>
        /// 到任即实授城镇长官：城镇写入引擎 Governor，官员真正获得城镇管理权；
        /// 城堡没有知事席位，仍以驻衙方式治理。已有他人任知事时不夺其职。
        /// </summary>
        internal static void SyncGovernor(Hero h, Settlement post)
        {
            IA.Safe("KC.SyncGovernor", () =>
            {
                if (h == null || post == null || post.Town == null) return;
                if (post.OwnerClan == null || (IA.PlayerKingdom != null && post.OwnerClan.Kingdom != IA.PlayerKingdom)) return;
                if (post.Town.Governor == h) return;
                // 藩王镇守自己的封地，不能同时被守令同步拉去当别城知事；
                // 反过来也不能让守令顶掉藩王在封地的总督（实机「未领州事 2」的根因）。
                if (IA.HasFlag(h, "vassal") || !string.IsNullOrEmpty(IA.GetMeta(h, "feoff"))) return;
                Hero gov = post.Town.Governor;
                if (gov != null && (IA.HasFlag(gov, "vassal") || !string.IsNullOrEmpty(IA.GetMeta(gov, "feoff"))) &&
                    IA.GetMeta(gov, "feoff") == (post.StringId ?? "")) return;
                // 已投递同目标的延迟传送就别再投：ChangeGovernorAction.Apply 每次都把
                // Governor 置 null 再塞一条，重复条目会让引擎 HourlyTick 倒序删表越界。
                if (IATeleportGuard.HasPending(h, post)) return;
                // 郡县制：本朝任命的守令就是该城长官，替换原由领主兼任的 Governor。
                ChangeGovernorAction.Apply(post.Town, h);
            });
        }

        /// <summary>每日校一遍：到任者确保仍挂本城知事（城易主/被引擎改派后可自愈）。</summary>
        internal static void SyncGovernors()
        {
            foreach (Sub sub in Subjects())
            {
                if (sub.H == null || sub.Post == null) continue;
                if (IA.GetMeta(sub.H, "kcarr") != "1") continue;
                SyncGovernor(sub.H, sub.Post);
            }
        }

        /// <summary>
        /// 巡抚自主辟署：在本省缺员的据点上补授官员，只用现成人才池，不额外开恩科。
        /// 这是封疆大吏的实权，但人选仍可被中央罢黜。
        /// </summary>
        internal static int ProvinceHire(Hero governor, List<Settlement> forts, int max)
        {
            if (governor == null || forts == null || max <= 0) return 0;
            return IA.Safe("KC.ProvinceHire", () =>
            {
                var pool = WardenPool(IA.Player);
                if (pool.Count == 0) return 0;
                pool.Sort((a, b) => Score(b).CompareTo(Score(a)));
                var vac = VacantSeatList();
                int done = 0;
                foreach (Settlement st in forts)
                {
                    if (done >= max) break;
                    if (st == null) continue;
                    int grade = 0;
                    bool found = false;
                    foreach (Seat s in vac)
                        if (s.St == st) { grade = s.Grade; found = true; break; }
                    if (!found || pool.Count == 0) continue;
                    Hero pick = pool[0];
                    pool.RemoveAt(0);
                    AssignSeat(pick, st, grade);
                    done++;
                }
                if (done > 0)
                {
                    InvalidateSubjects();
                    IA.Log("Province hire by " + IARanks.Name(governor) + ": " + done);
                }
                return done;
            }, 0);
        }

        private static void GoToPost()
        {
            IA.Safe("KC.GoToPost", () =>
            {
                int moved = 0, arrived = 0;
                foreach (Sub sub in Subjects())
                {
                    IA.Safe("KC.GoOne", () =>
                    {
                        Hero h = sub.H;
                        Settlement post = sub.Post;
                        if (h == null || post == null || !IA.IsAliveAndActive(h)) return;
                        MobileParty mp = h.PartyBelongedTo;

                        // 一、无部队的文官：直接驻衙入城。
                        // 这是真到任——人被放进城中（Settlement.HeroesWithoutParty），
                        // 城池的治理与考成从此算在他头上，不是只写一个标记。
                        if (mp == null)
                        {
                            if (!TryStayIn(h, post)) return;
                            if (IA.GetMeta(h, "kcarr") != "1")
                            {
                                IA.SetMeta(h, "kcarr", "1");
                                SyncGovernor(h, post);
                                // 佐贰到任不逐一弹窗（一城三席，三十余城便是百条），只在名册里显示。
                                if (sub.Role != "郡丞" && sub.Role != "县丞")
                                    IA.Notify(sub.Role + IARanks.Name(h) + " 已入 " + SetName(post) + " 视事。");
                                arrived++;
                            }
                            return;
                        }

                        // 二、随驾者：不夺其从龙之身，须先出籍方得赴任。
                        if (mp == MobileParty.MainParty)
                        {
                            if (h.CurrentSettlement == post) { IA.SetMeta(h, "kcarr", "1"); SyncGovernor(h, post); }
                            else IA.SetMeta(h, "kcarr", "");
                            return;
                        }

                        // 三、他人部曲（非主帅）：改隶无由，只入城视事。
                        // 不写 StayingInSettlement：有队伍者被引擎传送队列登记后，
                        // TeleportationCampaignBehavior.HourlyTick 会越界崩溃。
                        if (mp.LeaderHero != h || !mp.IsActive)
                        {
                            IA.SetMeta(h, "kcarr", "1");
                            SyncGovernor(h, post);
                            return;
                        }

                        // 四、自带一军者：正在交战/围城/编入军团不夺其兵，余者开拔就道。
                        if (mp.MapEvent != null || mp.BesiegedSettlement != null || mp.Army != null) return;
                        float d = mp.Position.Distance(post.Position);
                        bool inside = false;
                        try { inside = mp.CurrentSettlement == post; } catch { }
                        if (!inside && d > 8f)
                        {
                            try { mp.SetMoveGoToSettlement(post, MobileParty.NavigationType.Default, false); } catch { }
                            IA.SetMeta(h, "kcarr", "");
                            moved++;
                        }
                        else if (IA.GetMeta(h, "kcarr") != "1")
                        {
                            IA.SetMeta(h, "kcarr", "1");
                            SyncGovernor(h, post);
                            if (sub.Role != "郡丞" && sub.Role != "县丞")
                                IA.Notify(sub.Role + IARanks.Name(h) + " 已赴任 " + SetName(post) + "。");
                            arrived++;
                        }
                    });
                }
                if (moved + arrived > 0) InvalidateSubjects();
                SyncGovernors();   // 到任者每日复核知事席位，防城易主后被引擎改派
            });
        }

        /// <summary>把无部队的官放进城中驻衙（真的进 settlement 的 HeroesWithoutParty）。</summary>
        private static bool TryStayIn(Hero h, Settlement post)
        {
            try
            {
                if (h.StayingInSettlement != post) h.StayingInSettlement = post;
                return true;
            }
            catch { return false; }
        }

        /// <summary>催促赴任（菜单手动触发）：未到任者即刻移文就道。</summary>
        internal static int NudgeAll()
        {
            return IA.Safe("KC.Nudge", () =>
            {
                int n = 0;
                foreach (Sub sub in Subjects())
                {
                    Hero h = sub.H;
                    Settlement post = sub.Post;
                    if (h == null || post == null || !IA.IsAliveAndActive(h) || IsAtPost(h)) continue;
                    MobileParty mp = h.PartyBelongedTo;
                    if (mp == null)
                    {
                        if (TryStayIn(h, post)) { IA.SetMeta(h, "kcarr", "1"); n++; }
                        continue;
                    }
                    // 驻城队伍 inactive 是引擎常态，不能据此跳过赴任。
                    if (mp == MobileParty.MainParty) continue;
                    bool leads = false; try { leads = mp.LeaderHero == h; } catch { }
                    if (!leads) continue;
                    if (mp.MapEvent != null || mp.BesiegedSettlement != null || mp.Army != null) continue;
                    bool inside = false;
                    try { inside = mp.CurrentSettlement == post; } catch { }
                    if (!inside && mp.Position.Distance(post.Position) > 8f)
                    {
                        try { mp.SetMoveGoToSettlement(post, MobileParty.NavigationType.Default, false); } catch { }
                        n++;
                    }
                    else
                    {
                        // 近畿到任只落标记；有队伍者写 StayingInSettlement 会撞引擎传送队列崩溃。
                        IA.SetMeta(h, "kcarr", "1");
                        SyncGovernor(h, post);
                        n++;
                    }
                }
                return n;
            }, 0);
        }

        // ==================================================================
        // 考成（十五日一查）
        // ==================================================================

        private static int HearthSum(Settlement fort)
        {
            return IA.Safe("KC.HearthSum", () =>
            {
                if (fort == null || fort.BoundVillages == null) return 0;
                int s = 0;
                foreach (Village v in fort.BoundVillages)
                    if (v != null) s += (int)v.Hearth;
                return s;
            }, 0);
        }

        /// <summary>上考兑现：政绩入账并**自动晋爵**（文官按政绩、武官受勋级封顶），返回晋爵附言。</summary>
        private static string Rise(Hero h, int govDelta)
        {
            IA.SetInt(h, "gov", IA.GetInt(h, "gov") + govDelta);
            int gov = IA.GetInt(h, "gov");
            int target = IARanks.LevelForMerit(gov);
            if (!IARanks.IsCivilOfficial(h))
                target = Math.Min(target, ImperialSystemBehavior.XunLevelOf(h));   // 爵不逾勋
            string extra = "";
            if (target > IARanks.LevelOf(h) && IARanks.PromoteTo(h, target, false))
                extra = "，晋爵「" + IARanks.TitleOf(h) + "」";
            // 政绩已兑现之爵不再悬奏请
            if (IARanks.LevelForMerit(gov) <= IARanks.LevelOf(h)) IA.SetFlag(h, "qjue", false);
            return extra;
        }

        /// <summary>下考兑现：政绩扣减并**自动贬爵一等**（白身无可再贬），返回贬爵附言。</summary>
        private static string Fall(Hero h, int govDelta)
        {
            IA.SetInt(h, "gov", Math.Max(0, IA.GetInt(h, "gov") + govDelta));
            return IARanks.DemoteOne(h, false) ? "，贬爵「" + IARanks.TitleOf(h) + "」" : "";
        }

        private static void Examine(Hero p)
        {
            IA.Safe("KC.Examine", () =>
            {
                int up = 0, down = 0, same = 0;
                foreach (Sub sub in Subjects())
                {
                    IA.Safe("KC.ExamineOne", () =>
                    {
                        Hero h = sub.H;
                        if (h == null || !IA.IsAliveAndActive(h)) return;
                        int grade = GradeOfSubject(sub);        // 1 / 0 / -1
                        if (grade > 0)
                        {
                            string extra = Rise(h, 4);
                            string seat = PromoteSeat(sub, h);     // 县令积考迁郡守
                            IA.SetMeta(h, "kcg", "1"); IA.SetInt(h, "kcneg", 0);
                            IA.Notify("考成：" + sub.Role + IARanks.Name(h) + " 上考（升）" + seat + extra + "。");
                            up++;
                        }
                        else if (grade < 0)
                        {
                            string extra = Fall(h, -5);
                            string seat = DemoteSeat(sub, h);      // 郡守左迁县令
                            IA.SetMeta(h, "kcg", "-1");
                            int neg = IA.GetInt(h, "kcneg") + 1;
                            IA.SetInt(h, "kcneg", neg);
                            if (neg >= 2)
                                StripOffice(h, "都察院纠劾：" + sub.Role + IARanks.Name(h) + " 考成连下，罢官为民。");
                            else
                                IA.Notify("考成：" + sub.Role + IARanks.Name(h) + " 下考（降）" + seat + extra + "。");
                            down++;
                        }
                        else
                        {
                            IA.SetMeta(h, "kcg", "0");
                            IA.SetInt(h, "kcneg", 0);
                            same++;
                        }
                    });
                }

                // 御史大夫：按弹劾实绩
                IA.Safe("KC.ExamineYS", () =>
                {
                    Hero ys = IAInstitutionBehavior.PostHolderOf("yushi");
                    if (ys == null) return;
                    int act = IA.GetInt(ys, "kcact");
                    IA.SetInt(ys, "kcact", 0);
                    if (act >= 2)
                    {
                        string extra = Rise(ys, 3);
                        IA.SetMeta(ys, "kcg", "1");
                        IA.Notify("考成：御史大夫" + IARanks.Name(ys) + " 上考（升）。");
                        up++;
                    }
                    else if (act <= 0)
                    {
                        string extra = Fall(ys, -3);
                        IA.SetMeta(ys, "kcg", "-1");
                        IA.Notify("考成：御史大夫" + IARanks.Name(ys) + " 下考（降）。");
                        down++;
                    }
                    else { IA.SetMeta(ys, "kcg", "0"); same++; }
                });

                // 锦衣卫指挥使：按缉查次数
                IA.Safe("KC.ExamineJY", () =>
                {
                    Hero jy = JyHolder();
                    if (jy == null) return;
                    int act = IA.GetInt(jy, "kcact");
                    IA.SetInt(jy, "kcact", 0);
                    if (act >= 2)
                    {
                        string extra = Rise(jy, 3);
                        IA.SetMeta(jy, "kcg", "1");
                        IA.Notify("考成：指挥使" + IARanks.Name(jy) + " 上考（升）。");
                        up++;
                    }
                    else if (act <= 0)
                    {
                        string extra = Fall(jy, -3);
                        IA.SetMeta(jy, "kcg", "-1");
                        IA.Notify("考成：指挥使" + IARanks.Name(jy) + " 下考（降）。");
                        down++;
                    }
                    else { IA.SetMeta(jy, "kcg", "0"); same++; }
                });

                IA.Notify("考成毕：上考 " + up + " · 中考 " + same + " · 下考 " + down + "。");
                IA.Log("KC examine: up=" + up + " same=" + same + " down=" + down);

                // 考成罢黜/左迁后留下的空缺，立即逐级递补，不让官署空转。
                AutoFillPositions();
            });
        }

        // 员额跟着疆土走：郡守按本国城镇数、县令按本国城堡数，不设上限。
        // （旧值死钉 4/8，几十座城只有十二个守令，多数城堡长期无人到任。）
        private static int MaxJunshouPosts
        {
            get
            {
                return IA.Safe("KC.MaxJs", () =>
                {
                    int n = 0;
                    foreach (Settlement s in IAInstitutionBehavior.Commanderies())
                        if (s != null && s.IsTown) n++;
                    return Math.Max(4, n);
                }, 6);
            }
        }

        private static int MaxXianlingPosts
        {
            get
            {
                return IA.Safe("KC.MaxXl", () =>
                {
                    int n = 0;
                    foreach (Settlement s in IAInstitutionBehavior.Commanderies())
                        if (s != null && s.IsCastle) n++;
                    return Math.Max(8, n);
                }, 10);
            }
        }

        private static int CivilPostsOf(int grade)
        {
            int n = 0;
            foreach (Hero h in Hero.AllAliveHeroes)
            {
                if (h == null || !IA.IsAliveAndActive(h)) continue;
                if (IA.GetMeta(h, "offcivil") != "1") continue;
                if (IA.GetMeta(h, "office2") == grade.ToString()) n++;
            }
            return n;
        }

        /// <summary>上考迁官：县令满考者迁郡守（须有员额，且县令不至缺员）；迁官即换防，明日按新阶另拨城镇。</summary>
        private static string PromoteSeat(Sub sub, Hero h)
        {
            if (h == null || sub.Role != "县令") return "";
            if (IA.GetMeta(h, "office2") != "3") return "";
            if (CivilPostsOf(2) >= MaxJunshouPosts) return "";
            IA.SetMeta(h, "office2", "2");
            IA.SetMeta(h, "kcf", "");
            IA.SetMeta(h, "kcarr", "");
            IA.SetInt(h, "kcday", IATick.Today);
            IA.Log("KC promote seat: " + IARanks.Name(h) + " 县令->郡守");
            return "，迁郡守";
        }

        /// <summary>下考左迁：郡守贬县令，仍给城堡守土；连下两次才罢官。</summary>
        private static string DemoteSeat(Sub sub, Hero h)
        {
            if (h == null || sub.Role != "郡守") return "";
            if (IA.GetMeta(h, "office2") != "2") return "";
            if (!string.IsNullOrEmpty(IA.GetMeta(h, "xunfu"))) return "";   // 巡抚不得被左迁成县令
            if (CivilPostsOf(3) >= MaxXianlingPosts) return "";
            IA.SetMeta(h, "office2", "3");
            IA.SetMeta(h, "kcf", "");
            IA.SetMeta(h, "kcarr", "");
            IA.SetInt(h, "kcday", IATick.Today);
            IA.Log("KC demote seat: " + IARanks.Name(h) + " 郡守->县令");
            return "，贬县令";
        }

        private static int GradeOfSubject(Sub sub)
        {
            return IA.Safe("KC.GradeOfSubject", () =>
            {
                Hero h = sub.H;
                Settlement post = sub.Post;
                if (post == null) return 0;
                Kingdom k = IA.PlayerKingdom;
                if (k != null && post.OwnerClan != null && post.OwnerClan.Kingdom != k) return -1;   // 辖地失守

                if (sub.Role == "县令")
                {
                    // 县令守堡：以城防、民兵进退定考
                    int curSec = post.Town != null ? (int)post.Town.Security : 0;
                    int curMil = (int)post.Militia;
                    int lastSec = IA.GetInt(h, "kcsec", curSec);
                    int lastMil = IA.GetInt(h, "kcmil", curMil);
                    IA.SetInt(h, "kcsec", curSec); IA.SetInt(h, "kcmil", curMil);
                    float sc2 = (curSec - lastSec) * 0.6f + (curMil - lastMil) * 0.25f;
                    // 纯城堡没有 Town，curSec 恒 0：旧版「curSec<20 直定下考」会让每名守堡县令
                    // 每个考成周期必下考、两轮必罢官（补任→罢官死循环）。只在有 Town 可考时适用。
                    if (post.Town != null && curSec < 20) return -1;   // 城防废弛，直定下考
                    if (sc2 >= 1.5f) return 1;
                    if (sc2 <= -1.5f) return -1;
                    return 0;
                }

                if (post.Town == null) return 0;
                int curL, curP, curH;
                if (sub.Role == "节度使")
                {
                    // 节度使：以节镇安防与忠诚定考（kcloy 槽存安防值）
                    curL = (int)post.Town.Security;
                    curP = (int)post.Town.Loyalty;
                    curH = HearthSum(post);
                    int lastL = IA.GetInt(h, "kcloy", curL);
                    int lastP = IA.GetInt(h, "kcpro", curP);
                    int lastH = IA.GetInt(h, "kchea", curH);
                    IA.SetInt(h, "kcloy", curL); IA.SetInt(h, "kcpro", curP); IA.SetInt(h, "kchea", curH);
                    float sc = (curL - lastL) * 0.6f + (curP - lastP) * 0.4f;
                    if (curL < 25f) return -1;
                    if (sc >= 1.5f) return 1;
                    if (sc <= -1.5f) return -1;
                    return 0;
                }

                curL = (int)post.Town.Loyalty;
                curP = (int)post.Town.Prosperity;
                curH = HearthSum(post);
                int lLast = IA.GetInt(h, "kcloy", curL);
                int pLast = IA.GetInt(h, "kcpro", curP);
                int hLast = IA.GetInt(h, "kchea", curH);
                IA.SetInt(h, "kcloy", curL); IA.SetInt(h, "kcpro", curP); IA.SetInt(h, "kchea", curH);
                float score = (curL - lLast) * 0.5f + (curP - pLast) * 0.08f + (curH - hLast) * 0.04f;
                if (curL < 25) return -1;       // 民怨鼎沸，无论其余，直定下考
                if (score >= 2f) return 1;
                if (score <= -2f) return -1;
                return 0;
            }, 0);
        }

        /// <summary>都察院义务：考成日纠劾一名贪墨或连下之官，剥职追赃。</summary>
        private static void CensorAudit(Hero p)
        {
            IA.Safe("KC.Censor", () =>
            {
                Hero ys = IAInstitutionBehavior.PostHolderOf("yushi");
                if (ys == null) return;
                Hero worst = null; int worstSc = 0;
                foreach (Hero h in Hero.AllAliveHeroes)
                {
                    if (h == null || !IA.IsAliveAndActive(h) || h == p) continue;
                    bool corrupt = IA.HasFlag(h, "corrupt");
                    int neg = IA.GetInt(h, "kcneg");
                    if (!corrupt && neg < 1) continue;
                    if (!HasAnyOffice(h)) continue;
                    int sc = (corrupt ? 10 : 0) + neg;
                    if (sc > worstSc) { worstSc = sc; worst = h; }
                }
                if (worst == null) return;
                int seized = 0;
                try
                {
                    seized = worst.Gold / 2;
                    if (seized > 0) { worst.ChangeHeroGold(-seized); p.ChangeHeroGold(seized); }
                }
                catch (Exception ex) { IA.LogException("KC.CensorSeize", ex); }
                StripOffice(worst, "都察院弹劾：" + IARanks.Name(worst) + " 贪墨渎职，罢官" +
                           (seized > 0 ? "，追赃 " + seized + " 金入库" : "") + "。");
                IA.SetFlag(worst, "corrupt", false);
                IA.SetInt(ys, "kcact", IA.GetInt(ys, "kcact") + 1);
                IA.SetInt(ys, "gov", IA.GetInt(ys, "gov") + 2);
            });
        }

        /// <summary>罢官：剥去其一切朝廷官职——统一走 StripAllOfficials 确保所有键都清干净。</summary>
        internal static void StripOffice(Hero h, string reason)
        {
            IA.Safe("KC.Strip", () =>
            {
                if (h == null) return;
                ImperialCabinetBehavior.StripAllOfficials(h);
                if (!string.IsNullOrEmpty(reason)) IA.Notify(reason);
            });
        }

        private static bool HasAnyOffice(Hero h)
        {
            return IA.Safe("KC.HasAnyOffice", () =>
            {
                if (h == null) return false;
                Hero p = IA.Player;
                if (p == null) return false;
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "office2")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "dep")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "jd")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "jy")) ||
                    !string.IsNullOrEmpty(IA.GetMeta(h, "xunfu")) ||
                    !string.IsNullOrEmpty(IAOfficials.RoleOf(h))) return true;   // 职官志实职也是在任官，旧版漏判致纠劾永远选不中他们
                string hid = h.StringId ?? "";
                string[] keys =
                {
                    "post_shoufu", "post_yushi",
                    "post_zhongshu", "post_menxia", "post_shangshu",
                    "post_daxue0", "post_daxue1", "post_daxue2", "post_daxue3",
                    "bu_libu", "bu_hubu", "bu_libu2", "bu_bingbu", "bu_xingbu", "bu_gongbu",
                    "buz_libu", "buz_hubu", "buz_libu2", "buz_bingbu", "buz_xingbu", "buz_gongbu",
                };
                foreach (string k in keys)
                    if (IA.GetMeta(p, k) == hid) return true;
                foreach (string gk in IASanGong.GongKeys)
                    if (IASanGong.HolderOf(gk) == h) return true;
                foreach (string qk in IASanGong.QingKeys)
                    if (IASanGong.HolderOf(qk) == h) return true;
                foreach (Settlement st in IAInstitutionBehavior.Commanderies())
                    if (st != null && IAInstitutionBehavior.Governor(st) == h) return true;
                return false;
            }, false);
        }

        // ==================================================================
        // 铨叙：一键铨叙补节度使 / 属官 / 锦衣卫指挥使（只补缺）
        // ==================================================================

        internal static int AutoStaff(List<Hero> pool, List<Hero> used, bool autoRun)
        {
            return IA.Safe("KC.AutoStaff", () =>
            {
                int filled = 0;
                Hero p = IA.Player;
                if (p == null) return 0;
                // 锦衣卫指挥使
                if (JyHolder() == null)
                {
                    Hero best = BestOf(pool, used, h =>
                        h.GetSkillValue(DefaultSkills.Scouting) + h.GetSkillValue(DefaultSkills.Roguery) / 2 +
                        h.GetSkillValue(DefaultSkills.Charm));
                    if (best != null)
                    {
                        AppointJy(best); used.Add(best); filled++;
                        IA.Notify("铨叙：拜 " + IARanks.Name(best) + " 为锦衣卫指挥使。");
                    }
                }
                // 节度使 3 员：只补缺
                for (int i = 0; i < 3; i++)
                {
                    if (JdHolder(i) != null) continue;
                    Hero best = BestOf(pool, used, h =>
                        h.GetSkillValue(DefaultSkills.Tactics) + h.GetSkillValue(DefaultSkills.Leadership) +
                        h.GetSkillValue(DefaultSkills.Scouting) / 2);
                    if (best == null) break;
                    AppointJd(i, best); used.Add(best); filled++;
                    IA.Notify("铨叙：拜 " + IARanks.Name(best) + " 为节度使·第" + (i + 1) + "镇。");
                }
                // 属官：司马（兵备）、判官（度支）随镇补授
                for (int i = 0; i < 3; i++)
                {
                    if (JdHolder(i) == null) continue;
                    if (FuHolder(i) == null)
                    {
                        Hero b = BestOf(pool, used, h => h.GetSkillValue(DefaultSkills.Tactics));
                        if (b != null)
                        {
                            IA.SetMeta(p, "post_jdfu" + i, b.StringId ?? "");
                            IA.SetMeta(b, "jdfu", i.ToString());   // 英雄侧标记：便于罢免/剥离时定位其属官身份
                            used.Add(b); filled++;
                            IA.Notify("铨叙：拜 " + IARanks.Name(b) + " 为第" + (i + 1) + "镇行军司马。");
                        }
                    }
                    if (PgHolder(i) == null)
                    {
                        Hero b = BestOf(pool, used, h => h.GetSkillValue(DefaultSkills.Steward));
                        if (b != null)
                        {
                            IA.SetMeta(p, "post_jdpg" + i, b.StringId ?? "");
                            IA.SetMeta(b, "jdpg", i.ToString());
                            used.Add(b); filled++;
                            IA.Notify("铨叙：拜 " + IARanks.Name(b) + " 为第" + (i + 1) + "镇节度判官。");
                        }
                    }
                }
                return filled;
            }, 0);
        }

        private static Hero BestOf(List<Hero> pool, List<Hero> used, Func<Hero, int> score)
        {
            Hero p = IA.Player;
            Hero best = null; int bs = 0;
            foreach (Hero h in pool)
            {
                if (h == null || h == p || used.Contains(h)) continue;
                if (!IA.IsAliveAndActive(h) || h.Age < 16f) continue;
                if (!string.IsNullOrEmpty(IA.GetMeta(h, "bu")) || !string.IsNullOrEmpty(IA.GetMeta(h, "buz"))) continue;
                int sc = score(h);
                if (sc > bs) { bs = sc; best = h; }
            }
            return best;
        }

        // ==================================================================
        // 菜单：ia_kao 考成法总览 / ia_kao_ft 移镇择地
        // ==================================================================

        internal static void RegisterMenus(CampaignGameStarter s)
        {
            IA.Safe("KC.RegisterMenus", () =>
            {
                s.AddGameMenu("ia_kao", "考成法 · 赴任 · 节度使",
                    a => IAMenu.RefreshMenu("ia_kao"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);

                IAMenu.Text("ia_kc_status", () =>
                {
                    int left = CheckInterval - (IATick.Today % CheckInterval);
                    int absent = 0;
                    foreach (Sub sub in Subjects())
                        if (!IsAtPost(sub.H)) absent++;
                    return "考成 余" + left + "日 · 在辖" + (Subjects().Count - absent) +
                           " 未到" + absent + " · 缺员" + VacantSeats();
                });
                s.AddGameMenuOption("ia_kao", "ia_kc_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("kc.noop", () => { }), false, 0, false, null);

                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_kc_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Sub> list = Subjects();
                        int page = IAPick.ClampPage(IAPick.GetPage("kao"), list.Count);
                        int at = page * 8 + idx;
                        if (at >= list.Count) return "";
                        Sub sub = list[at];
                        return sub.Role + " " + IARanks.Name(sub.H) + " " + SetName(sub.Post) +
                               " " + GradeTagOf(sub.H) + (IsAtPost(sub.H) ? "" : " 未到");
                    });
                    s.AddGameMenuOption("ia_kao", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Sub> list = Subjects();
                            int at = IAPick.ClampPage(IAPick.GetPage("kao"), list.Count) * 8 + idx;
                            return at < list.Count;
                        }),
                        IAMenu.Act("kc.row:" + i, () =>
                        {
                            List<Sub> list = Subjects();
                            int at = IAPick.ClampPage(IAPick.GetPage("kao"), list.Count) * 8 + idx;
                            if (at >= list.Count) return;
                            Sub sub = list[at];
                            if (sub.Role != "节度使") return;
                            int idx2;
                            int.TryParse(IA.GetMeta(sub.H, "jd"), out idx2);
                            IA.SetInt(IA.Player, "kcpick", idx2);
                            IAPick.SetPage("kaft", 0);
                            IAMenu.Open("ia_kao_ft");
                        }), false, 1 + i, false, null);
                }
                for (int i = 0; i < 3; i++)
                {
                    int jdi = i;
                    IAMenu.Text("ia_kc_app" + i, () =>
                    {
                        Hero jd = JdHolder(jdi);
                        return jd != null
                            ? "第" + (jdi + 1) + "镇：" + IARanks.Name(jd)
                            : "第" + (jdi + 1) + "镇（缺）";
                    });
                    s.AddGameMenuOption("ia_kao", "ia_kc_app" + i, " ",
                        IAMenu.Cond(() => true),
                        IAMenu.Act("kc.app:" + i, () =>
                        {
                            IA.SetInt(IA.Player, "kcpick", jdi);
                            IAPick.SetPage("kaft", 0);
                            IAMenu.Open("ia_jd_mgr");
                        }), false, 20 + i, false, null);
                }
                s.AddGameMenuOption("ia_kao", "ia_kc_prev", "上一页",
                    IAMenu.Cond(() => IAPick.GetPage("kao") > 0),
                    IAMenu.ActPage("ia_kao", "kc.prev", () => IAPick.SetPage("kao", IAPick.GetPage("kao") - 1)), false, 10, false, null);
                s.AddGameMenuOption("ia_kao", "ia_kc_next", "下一页",
                    IAMenu.Cond(() =>
                    {
                        int total = Subjects().Count;
                        return IAPick.ClampPage(IAPick.GetPage("kao"), total) + 1 < IAPick.PageCount(total);
                    }),
                    IAMenu.ActPage("ia_kao", "kc.next", () => IAPick.SetPage("kao", IAPick.GetPage("kao") + 1)), false, 11, false, null);
                IAMenu.Text("ia_kc_fill", () =>
                {
                    int v = VacantSeats();
                    return v > 0
                        ? "简派守令 · 缺 " + v + " 席"
                        : "守令佐贰皆已有人";
                });
                s.AddGameMenuOption("ia_kao", "ia_kc_fill", " ",
                    IAMenu.Cond(() => VacantSeats() > 0),
                    IAMenu.ActPage("ia_kao", "kc.fill", OneClickWardens), false, 13, false, null);

                s.AddGameMenuOption("ia_kao", "ia_kc_nudge", "移文催促",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("kc.nudge", () =>
                    {
                        int n = NudgeAll();
                        IA.Notify(n > 0 ? "已移文 " + n + " 员，各官正赴任所。" : "百官皆已在任，无须催促。");
                    }), false, 12, false, null);
                s.AddGameMenuOption("ia_kao", "ia_kc_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("kc.leave", () => IAMenu.Open("ia_inst")), false, 99, false, null);

                // ---- 移镇 ----
                s.AddGameMenu("ia_kao_ft", "节度使 · 移镇择地",
                    a => IAMenu.RefreshMenu("ia_kao_ft"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_kcft_status", () =>
                {
                    int idx = IA.GetInt(IA.Player, "kcpick", 0);
                    Hero jd = JdHolder(idx);
                    Settlement ft = FortOf(idx);
                    return "第" + (idx + 1) + "镇 " + (jd != null ? IARanks.Name(jd) : "缺") +
                           " 镇" + (ft != null ? SetName(ft) : "待拨");
                });
                s.AddGameMenuOption("ia_kao_ft", "ia_kcft_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("kcft.noop", () => { }), false, 0, false, null);
                for (int i = 0; i < 8; i++)
                {
                    int idx = i;
                    string optId = "ia_kcft_" + i;
                    IAMenu.Text(optId, () =>
                    {
                        List<Settlement> list = FreeForts();
                        int page = IAPick.ClampPage(IAPick.GetPage("kaft"), list.Count);
                        int at = page * 8 + idx;
                        if (at >= list.Count) return "";
                        Settlement fts = list[at];
                        int vv = fts.BoundVillages != null ? fts.BoundVillages.Count : 0;
                        return "移镇于 " + SetName(fts) + "（属县 " + vv + "）";
                    });
                    s.AddGameMenuOption("ia_kao_ft", optId, " ",
                        IAMenu.Cond(() =>
                        {
                            List<Settlement> list = FreeForts();
                            int at = IAPick.ClampPage(IAPick.GetPage("kaft"), list.Count) * 8 + idx;
                            return at < list.Count;
                        }),
                        IAMenu.Act("kcft.pick:" + i, () =>
                        {
                            List<Settlement> list = FreeForts();
                            int at = IAPick.ClampPage(IAPick.GetPage("kaft"), list.Count) * 8 + idx;
                            int jdx = IA.GetInt(IA.Player, "kcpick", 0);
                            if (at < list.Count)
                            {
                                AssignFort(jdx, list[at]);
                                IA.Notify("第" + (jdx + 1) + "镇移驻 " + SetName(list[at]) + "。");
                            }
                            IAMenu.Open("ia_kao");
                        }), false, 1 + i, false, null);
                }
                s.AddGameMenuOption("ia_kao_ft", "ia_kcft_prev", "上一页",
                    IAMenu.Cond(() => IAPick.GetPage("kaft") > 0),
                    IAMenu.ActPage("ia_kao_ft", "kcft.prev", () => IAPick.SetPage("kaft", IAPick.GetPage("kaft") - 1)), false, 10, false, null);
                s.AddGameMenuOption("ia_kao_ft", "ia_kcft_next", "下一页",
                    IAMenu.Cond(() =>
                    {
                        int total = FreeForts().Count;
                        return IAPick.ClampPage(IAPick.GetPage("kaft"), total) + 1 < IAPick.PageCount(total);
                    }),
                    IAMenu.ActPage("ia_kao_ft", "kcft.next", () => IAPick.SetPage("kaft", IAPick.GetPage("kaft") + 1)), false, 11, false, null);
                s.AddGameMenuOption("ia_kao_ft", "ia_kcft_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("kcft.leave", () => IAMenu.Open("ia_kao")), false, 99, false, null);

                // ---- 节度使任免 ----
                s.AddGameMenu("ia_jd_mgr", "节度使 · 任免",
                    a => IAMenu.RefreshMenu("ia_jd_mgr"), (GameMenu.MenuOverlayType)0, (GameMenu.MenuFlags)0, null);
                IAMenu.Text("ia_jdm_status", () =>
                {
                    int idx = IA.GetInt(IA.Player, "kcpick", 0);
                    Hero jd = JdHolder(idx);
                    Settlement ft = FortOf(idx);
                    return "第" + (idx + 1) + "镇：" + (jd != null ? IARanks.Name(jd) : "缺任") +
                           " ｜ 节镇 " + (ft != null ? SetName(ft) : "待拨");
                });
                s.AddGameMenuOption("ia_jd_mgr", "ia_jdm_status", " ",
                    IAMenu.Cond(() => true), IAMenu.Act("jdm.noop", () => { }), false, 0, false, null);
                s.AddGameMenuOption("ia_jd_mgr", "ia_jdm_change", "改任",
                    IAMenu.Cond(() => true),
                    IAMenu.Act("jdm.change", () =>
                    {
                        int idx = IA.GetInt(IA.Player, "kcpick", 0);
                        IAInstitutionBehavior.BeginPickExternal("jd" + idx, "ia_jd_mgr");
                    }), false, 1, false, null);
                s.AddGameMenuOption("ia_jd_mgr", "ia_jdm_free", "免职",
                    IAMenu.Cond(() => JdHolder(IA.GetInt(IA.Player, "kcpick", 0)) != null),
                    IAMenu.ActPage("ia_kao", "jdm.free", () => FreeJd(IA.GetInt(IA.Player, "kcpick", 0))), false, 2, false, null);
                s.AddGameMenuOption("ia_jd_mgr", "ia_jdm_move", "移镇",
                    IAMenu.Cond(() => JdHolder(IA.GetInt(IA.Player, "kcpick", 0)) != null),
                    IAMenu.Act("jdm.move", () => { IAPick.SetPage("kaft", 0); IAMenu.Open("ia_kao_ft"); }), false, 3, false, null);
                s.AddGameMenuOption("ia_jd_mgr", "ia_jdm_leave", "返回",
                    IAMenu.Cond(() => true), IAMenu.Act("jdm.leave", () => IAMenu.Open("ia_kao")), false, 99, false, null);
            });
        }

        private static List<Settlement> FreeForts()
        {
            var list = new List<Settlement>();
            IA.Safe("KC.FreeForts", () =>
            {
                foreach (Settlement st in IAInstitutionBehavior.Commanderies())
                {
                    if (st == null || !st.IsTown) continue;   // 移镇只在城镇之间
                    bool taken = false;
                    for (int i = 0; i < 3; i++)
                    {
                        Settlement ft = FortOf(i);
                        if (ft != null && ft.StringId == st.StringId) { taken = true; break; }
                    }
                    if (!taken) list.Add(st);
                }
            });
            return list;
        }

        // ==================================================================
        // 百官总览
        // ==================================================================

        internal static void AddRosterEntries(Action<Hero, string> add)
        {
            IA.Safe("KC.Roster", () =>
            {
                for (int i = 0; i < 3; i++)
                {
                    Hero jd = JdHolder(i);
                    if (jd != null) add(jd, "节度使·第" + (i + 1) + "镇");
                    Hero fu = FuHolder(i);
                    if (fu != null) add(fu, "行军司马");
                    Hero pg = PgHolder(i);
                    if (pg != null) add(pg, "节度判官");
                }
                Hero jy = JyHolder();
                if (jy != null) add(jy, "锦衣卫指挥使");
            });
        }
    }
}
