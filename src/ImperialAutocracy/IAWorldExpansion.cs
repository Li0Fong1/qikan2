using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Xml;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Buildings;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using TaleWorlds.Core;
using TaleWorlds.ModuleManager;
using TaleWorlds.ObjectSystem;

namespace ImperialAutocracy
{
    /// <summary>
    /// 扩增地图的收尾：读旧档时 XML 反序列化会跳过 owner / hearth / bound / 建筑，
    /// 新据点因此没有归属、没有产业，日结会空引用。这里在会话启动后补齐。
    /// </summary>
    public class IAWorldExpansionBehavior : CampaignBehaviorBase
    {
        private sealed class NewSettlementInfo
        {
            public bool IsCastle;
            public string Bound;
            public int Hearth;
            public float Prosperity;
            public readonly List<KeyValuePair<string, int>> Buildings = new List<KeyValuePair<string, int>>();
        }

        private static Dictionary<string, NewSettlementInfo> _info;
        // Settlement.GatePosition 只有私有 setter（引擎在反序列化里赋值），补门点时用反射写。
        private static System.Reflection.FieldInfo _gatePos;

        private static readonly FieldInfo BoundField =
            typeof(Village).GetField("_bound", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo AddBoundVillage =
            typeof(Town).GetMethod("AddBoundVillageInternal", BindingFlags.Instance | BindingFlags.NonPublic);

        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            IA.Safe("WorldExpansion.Fix", Fix);
        }

        internal static void Fix()
        {
            // 四裔王国（大食/天竺/罗斯/东瀛）先建：新据点的归属按地域划给它们的家族，
            // 不再默认挂在阿塞莱/斯特吉亚的原生家族名下（2026-12-05 用户定案）。
            IAForeignKingdoms.Ensure();
            LoadInfo();
            FixClanCultures();
            try { _gatePos = typeof(Settlement).GetField("<GatePosition>k__BackingField", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic); } catch { _gatePos = null; }
            int owners = 0, builds = 0, villages = 0, rebind = 0;
            int seedGarrison = 0, seedMilitia = 0, seedNotable = 0, seedWorkshop = 0;
            foreach (Settlement s in Settlement.All)
            {
                if (s == null) continue;
                string id = s.StringId ?? "";
                if (!IsNew(id)) continue;

                NewSettlementInfo info;
                _info.TryGetValue(id, out info);

                if (s.Town != null)
                {
                    // 四裔地域：归属换到对应新王国的家族；其余走旧的「占位族重绑」逻辑。
                    Clan foreign = IAForeignKingdoms.OwnerClanFor(id);
                    if (foreign != null)
                    {
                        if (s.Town.OwnerClan != foreign)
                        {
                            // 直赋而非 ChangeOwnerOfSettlementAction：占位族无族长会引爆引擎
                            // FactionDiscontinuationCampaignBehavior.OnSettlementOwnerChanged（见 IAForeignKingdoms 注释）。
                            s.Town.OwnerClan = foreign;
                            IA.Log("WorldExpansion: " + id + " -> " + foreign.StringId);
                        }
                    }
                    else
                    {
                    // 模块 XML 里 owner="Faction.clan_x" 绑出来的是「同名占位族」：
                    // StringId 一样，但 Name 为空、Kingdom 为空，且不是 Clan.All 里的实例。
                    // 结果就是悬停提示显示「家族 ERROR」，族产/兵源/民兵计算也读不到文化。
                    // 按 id 找回真族改绑回去（ChangeClanInternal 会连带修 faction 指针）。
                    Clan real = null;
                    try
                    {
                        string ownerId = s.Town.OwnerClan != null ? s.Town.OwnerClan.StringId : null;
                        if (!string.IsNullOrEmpty(ownerId))
                        {
                            foreach (Clan c in Clan.All)
                            {
                                if (c != null && c.StringId == ownerId) { real = c; break; }
                            }
                        }
                    }
                    catch { }
                    if (s.Town.OwnerClan == null)
                    {
                        Clan c = real ?? NearestClan(s);
                        if (c != null) { s.Town.OwnerClan = c; owners++; }
                    }
                    else if (real != null && !object.ReferenceEquals(real, s.Town.OwnerClan))
                    {
                        s.Town.OwnerClan = real;
                        rebind++;
                    }
                    }
                    if (s.Town.Buildings.Count == 0 && info != null)
                    {
                        foreach (KeyValuePair<string, int> b in info.Buildings)
                        {
                            BuildingType bt = MBObjectManager.Instance.GetObject<BuildingType>(b.Key);
                            if (bt == null) continue;
                            s.Town.Buildings.Add(new Building(bt, s.Town, 0f, b.Value));
                            builds++;
                        }
                        s.Town.Prosperity = info.Prosperity;
                        s.Town.FoodStocks = Math.Max(s.Town.FoodStocks, 600f);
                    }
                    // 粮仓空着 → 繁荣度每天暴跌、驻军饿跑。新据点一律补到起步线。
                    try
                    {
                        if (s.Town.FoodStocks < 60f)
                            s.Town.FoodStocks = Math.Max(300f, s.Town.Prosperity * 0.25f);
                    }
                    catch { }

                    // 城门点兜底：直达存档注入的据点 GatePosition 可能为 (0,0)——
                    // 玩家点击据点后部队会朝城门走，城门在原点意味着永远"到不了"→ 进不了城。
                    // 城门缺失时用据点自身位置（偏东 0.3 以避免与城体重叠）。
                    try
                    {
                        bool gateBad = s.GatePosition.X == 0f && s.GatePosition.Y == 0f;
                        bool portBad = s.PortPosition.X == 0f && s.PortPosition.Y == 0f;
                        if (gateBad || portBad)
                        {
                            CampaignVec2 gate = new CampaignVec2(new TaleWorlds.Library.Vec2(s.Position.X + 0.3f, s.Position.Y), true);
                            if (gateBad && _gatePos != null) _gatePos.SetValue(s, gate);   // 反射字段缺失时跳过，勿让 NRE 连带跳过港位修复
                            if (portBad) s.SetPortPosition(gate);
                            IA.Log("WorldExpansion: gate/port repaired for " + id);
                        }
                    }
                    catch (Exception ex) { IA.Log("WorldExpansion.gate " + id + ": " + ex.Message); }
                }

                if (s.Village != null)
                {
                    if (s.Village.Hearth <= 0f) s.Village.Hearth = info != null && info.Hearth > 0 ? info.Hearth : 300f;
                    if (s.Village.Bound == null && info != null && !string.IsNullOrEmpty(info.Bound))
                    {
                        Settlement bound = Settlement.Find(info.Bound);
                        if (bound != null && bound.Town != null)
                        {
                            SetBound(s.Village, bound);
                            villages++;
                        }
                    }
                }

                // 补人气：名流 / 作坊 / 驻军 / 民兵。这些都是引擎在建城时一次性生成的，
                // 中途塞进世界的据点拿不到，于是城是空城、村无人可募兵。
                if (s.IsFortification || s.IsVillage)
                {
                    try
                    {
                        if (SeedNotables(s)) seedNotable++;
                        if (SeedWorkshops(s)) seedWorkshop++;
                        if (SeedGarrison(s)) seedGarrison++;
                        if (SeedMilitia(s)) seedMilitia++;
                    }
                    catch (Exception ex) { IA.LogException("WorldExpansion.seed " + id, ex); }
                }
            }
            IA.Log("WorldExpansion: owners=" + owners + " rebind=" + rebind + " buildings=" + builds + " villages=" + villages
                + " | seeded notables=" + seedNotable + " workshops=" + seedWorkshop
                + " garrisons=" + seedGarrison + " militia=" + seedMilitia);
            // 开发期：会话启动即把新据点体检表写进日志（发行包无 probe.on，不会执行）。
            try
            {
                if (File.Exists(Path.Combine(ModuleHelper.GetModuleFullPath("ImperialAutocracy"), "probe.on")))
                    IADevJump.Report();
            }
            catch { }
        }

        private static bool IsNew(string id)
        {
            return id.StartsWith("town_IA") || id.StartsWith("castle_IA") || id.StartsWith("village_IA");
        }

        // ================= 人气补给 =================
        // 引擎只在开新档时给全图据点配名流/作坊/驻军/民兵；中途从 XML 塞进来的据点没有这些，
        // 表现为「空城」（无驻军、无民兵、无作坊、无人可募兵）。这里按原版规则补一遍，天然幂等。

        /// <summary>
        /// 家族 Culture 为空会让引擎多处直接空引用：
        /// DefaultSettlementMilitiaModel.CalculateVeteranMilitiaSpawnChance 里
        /// 头一句就是 FeatHelper.ApplyCultureFeat(settlement.OwnerClan.Culture, ...)。
        /// 旧档里被吞并/复活的家族容易掉 Culture，这里按 王国 → 族长 → 领地 顺序补回。
        /// </summary>
        private static void FixClanCultures()
        {
            int fixedCount = 0;
            try
            {
                foreach (Clan c in Clan.All)
                {
                    if (c == null || c.Culture != null) continue;
                    CultureObject cul = null;
                    try { if (c.Kingdom != null) cul = c.Kingdom.Culture; } catch { }
                    if (cul == null)
                    {
                        try { if (c.Leader != null) cul = c.Leader.Culture; } catch { }
                    }
                    if (cul == null)
                    {
                        try
                        {
                            foreach (Settlement st in c.Settlements)
                            {
                                if (st != null && st.Culture != null) { cul = st.Culture; break; }
                            }
                        }
                        catch { }
                    }
                    if (cul == null) continue;
                    try
                    {
                        c.Culture = cul;
                        fixedCount++;
                        IA.Log("WorldExpansion: clan " + c.StringId + " culture restored to " + cul.StringId);
                    }
                    catch { }
                }
            }
            catch (Exception ex) { IA.LogException("WorldExpansion.clanCulture", ex); }
            if (fixedCount > 0) IA.Log("WorldExpansion: clan cultures restored " + fixedCount);
        }

        private static bool SeedNotables(Settlement s)
        {
            if (s.Notables != null && s.Notables.Count > 0) return false;
            NotableSpawnModel model = Campaign.Current != null ? Campaign.Current.Models.NotableSpawnModel : null;
            if (model == null) return false;

            int made = 0;
            if (s.IsTown)
            {
                made += SpawnNotables(s, model, Occupation.Artisan, 1);
                made += SpawnNotables(s, model, Occupation.Merchant, 2);
                made += SpawnNotables(s, model, Occupation.GangLeader, 1);
            }
            else if (s.IsVillage)
            {
                made += SpawnNotables(s, model, Occupation.RuralNotable, 1);
                made += SpawnNotables(s, model, Occupation.Headman, 1);
            }
            return made > 0;
        }

        private static int SpawnNotables(Settlement s, NotableSpawnModel model, Occupation occ, int max)
        {
            int n = 0;
            try { n = model.GetTargetNotableCountForSettlement(s, occ); } catch { n = 0; }
            if (n <= 0) n = max;
            if (n > max) n = max;
            int made = 0;
            for (int i = 0; i < n; i++)
            {
                try
                {
                    Hero h = HeroCreator.CreateNotable(occ, s);
                    if (h != null) made++;
                }
                catch (Exception ex) { IA.LogException("WorldExpansion.notable " + s.StringId, ex); return made; }
            }
            return made;
        }

        private static bool SeedWorkshops(Settlement s)
        {
            if (!s.IsTown || s.Town == null) return false;
            try { if (s.Town.Workshops != null && s.Town.Workshops.Length > 0) return false; } catch { return false; }

            var owners = new List<Hero>();
            try
            {
                foreach (Hero h in s.Notables)
                {
                    if (h == null || !h.IsAlive) continue;
                    if (h.Occupation == Occupation.Merchant || h.Occupation == Occupation.Artisan) owners.Add(h);
                }
            }
            catch { }
            if (owners.Count == 0) return false;

            var types = WorkshopType.All;
            if (types == null || types.Count == 0) return false;

            int want = Math.Min(owners.Count, 2);
            try { s.Town.InitializeWorkshops(want); } catch (Exception ex) { IA.LogException("WorldExpansion.workshop.init " + s.StringId, ex); return false; }

            Workshop[] slots = s.Town.Workshops;
            if (slots == null || slots.Length == 0) return false;

            int made = 0;
            int seed = Math.Abs((s.StringId ?? "x").GetHashCode());
            for (int i = 0; i < slots.Length && i < owners.Count; i++)
            {
                try
                {
                    slots[i].InitializeWorkshop(owners[i], types[(seed + i * 5) % types.Count]);
                    made++;
                }
                catch (Exception ex) { IA.LogException("WorldExpansion.workshop " + s.StringId, ex); break; }
            }
            return made > 0;
        }

        private static bool SeedGarrison(Settlement s)
        {
            if (!s.IsFortification || s.Town == null) return false;
            int have = 0;
            try { have = s.Town.GarrisonParty != null ? s.Town.GarrisonParty.MemberRoster.TotalManCount : 0; } catch { have = 0; }
            if (have > 0) return false;

            CharacterObject basic = s.Culture != null ? s.Culture.BasicTroop : null;
            if (basic == null) return false;

            float pros = 0f;
            try { pros = s.Town.Prosperity; } catch { }
            int n = s.IsCastle ? 60 + (int)(pros / 40f) : 90 + (int)(pros / 25f);
            if (n < 40) n = 40;
            if (n > 240) n = 240;

            try
            {
                MobileParty g = s.Town.GarrisonParty;
                if (g == null) g = GarrisonPartyComponent.CreateGarrisonParty((s.StringId ?? "x") + "_garrison", s);
                if (g == null) return false;
                g.MemberRoster.AddToCounts(basic, n);
                CharacterObject elite = s.Culture.EliteBasicTroop;
                if (elite != null && s.IsCastle) g.MemberRoster.AddToCounts(elite, Math.Max(6, n / 6));
                return true;
            }
            catch (Exception ex) { IA.LogException("WorldExpansion.garrison " + s.StringId, ex); return false; }
        }

        private static bool SeedMilitia(Settlement s)
        {
            if (!s.IsFortification || s.Town == null) return false;
            float m = 0f;
            try { m = s.Militia; } catch { return false; }
            float pros = 0f;
            try { pros = s.Town.Prosperity; } catch { }
            float want = s.IsCastle ? 45f + pros * 0.03f : 60f + pros * 0.02f;
            if (m >= want * 0.9f) return false;

            try
            {
                s.Militia = want;
                return true;
            }
            catch (Exception ex)
            {
                // 引擎在 militia 队伍尚未建好时会空引用（DefaultSettlementMilitiaModel 读 OwnerClan.Culture）。
                // 退回最土的办法：自己建民兵队伍，直接往名册里塞人。
                IA.Log("WorldExpansion.militia fallback " + s.StringId + ": " + ex.GetType().Name);
                try
                {
                    MobileParty mp = null;
                    try { if (s.MilitiaPartyComponent != null) mp = s.MilitiaPartyComponent.MobileParty; } catch { }
                    if (mp == null) mp = MilitiaPartyComponent.CreateMilitiaParty((s.StringId ?? "x") + "_militia", s);
                    if (mp == null) return false;
                    int have = mp.MemberRoster.TotalManCount;
                    int add = (int)want - have;
                    CharacterObject mt = s.Culture != null ? s.Culture.MeleeMilitiaTroop : null;
                    if (mt == null) mt = s.Culture != null ? s.Culture.BasicTroop : null;
                    if (mt != null && add > 0) mp.MemberRoster.AddToCounts(mt, add);
                    return true;
                }
                catch (Exception ex2)
                {
                    IA.LogException("WorldExpansion.militia2 " + s.StringId, ex2);
                    return false;
                }
            }
        }

        private static void SetBound(Village v, Settlement bound)
        {
            if (BoundField == null || AddBoundVillage == null) return;
            BoundField.SetValue(v, bound);
            AddBoundVillage.Invoke(bound.Town, new object[] { v });
        }

        private static Clan NearestClan(Settlement s)
        {
            Clan best = null;
            float bestD = float.MaxValue;
            foreach (Settlement o in Settlement.All)
            {
                if (o == null || o == s || o.Town == null) continue;
                Clan c = o.Town.OwnerClan;
                if (c == null || c.Leader == null) continue;
                float d = s.Position.Distance(o.Position);
                if (d < bestD) { bestD = d; best = c; }
            }
            return best;
        }

        private static void LoadInfo()
        {
            if (_info != null) return;
            _info = new Dictionary<string, NewSettlementInfo>(StringComparer.Ordinal);
            try
            {
                string path = Path.Combine(ModuleHelper.GetModuleFullPath("ImperialAutocracy"), "ModuleData", "settlements.xml");
                if (!File.Exists(path)) return;
                var doc = new XmlDocument();
                doc.Load(path);
                XmlElement root = doc.DocumentElement;
                if (root == null) return;
                foreach (XmlNode node in root.ChildNodes)
                {
                    if (node.NodeType != XmlNodeType.Element || node.Name != "Settlement") continue;
                    string id = node.Attributes?["id"]?.Value;
                    if (string.IsNullOrEmpty(id) || !IsNew(id)) continue;
                    var info = new NewSettlementInfo
                    {
                        Hearth = ParseInt(node.Attributes?["hearth"]?.Value, 0),
                        Prosperity = ParseFloat(node.Attributes?["prosperity"]?.Value, 1200f)
                    };
                    foreach (XmlNode comp in node.ChildNodes)
                    {
                        if (comp.Name != "Components") continue;
                        foreach (XmlNode c in comp.ChildNodes)
                        {
                            if (c.Name == "Town") info.IsCastle = c.Attributes?["is_castle"]?.Value == "true";
                            if (c.Name == "Village")
                            {
                                info.Hearth = ParseInt(c.Attributes?["hearth"]?.Value, info.Hearth);
                                info.Bound = c.Attributes?["bound"]?.Value?.Replace("Settlement.", "");
                            }
                        }
                    }
                    foreach (XmlNode b in ((XmlElement)node).GetElementsByTagName("Building"))
                    {
                        string bid = b.Attributes?["id"]?.Value;
                        if (string.IsNullOrEmpty(bid)) continue;
                        info.Buildings.Add(new KeyValuePair<string, int>(bid, ParseInt(b.Attributes?["level"]?.Value, 1)));
                    }
                    _info[id] = info;
                }
            }
            catch (Exception ex)
            {
                IA.Log("WorldExpansion: read xml failed " + ex.Message);
            }
        }

        private static int ParseInt(string s, int fallback)
        {
            int v;
            return int.TryParse(s, out v) ? v : fallback;
        }

        private static float ParseFloat(string s, float fallback)
        {
            float v;
            return float.TryParse(s, out v) ? v : fallback;
        }
    }
}
