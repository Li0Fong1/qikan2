using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Localization;

namespace ImperialAutocracy
{
    /// <summary>
    /// 地名宋化：把全地图的城镇 / 城堡 / 村庄改名为宋朝的府州军县。
    ///
    /// 关键点是「地理对得上」：名字池按**由北向南**排列，定居点按 Y 坐标由北向南排序，
    /// 两边一一对应。于是北境雪原拿到幽州、云州、代州，南疆拿到广州、雷州、琼州，
    /// 不会出现「雪地里冒出番禺县」这种出戏情况。
    ///
    /// 村庄不另设名字池，一律随父城命名：<c>开封府</c> 下辖 开封东乡 / 开封西乡 /
    /// 开封南乡 …… 这与宋代「县下有乡」的建制一致，也天然不会重名、不会跑错地域。
    ///
    /// 实现细节：<c>Settlement.Name</c> 只有 getter，必须反射写私有字段 <c>_name</c>。
    /// </summary>
    internal static class IASongNames
    {
        private static FieldInfo _nameField;

        // ================= 城镇：由北向南 =================
        // A 幽燕 · 河东 · 河北
        // B 中原 · 京东西 · 淮南
        // C 京西南 · 荆湖 · 两浙 · 江东
        // D 陕西 · 秦凤 · 成都 · 夔州
        // E 江西 · 福建 · 广南
        private static readonly string[] TownNames =
        {
            // A 幽燕 河东 河北
            "幽州","蓟州","檀州","涿州","易州","瀛州","莫州","雄州","霸州","平州",
            "营州","蔚州","应州","云州","朔州","代州","忻州","岚州","宪州","石州",
            "太原府","汾州","慈州","隰州","绛州","泽州","潞州","辽州","沁州","定州",
            "祁州","保州","中山府","真定府","河间府","沧州","深州","冀州","赵州","邢州",
            "洺州","相州","卫州","怀州","孟州",
            // B 中原 京东西 淮南
            "大名府","濮州","德州","博州","棣州","滨州","济南府","青州","淄州","潍州",
            "密州","登州","莱州","沂州","兖州","郓州","济州","单州","东平府","袭庆府",
            "徐州","宿州","泗州","开封府","河南府","应天府","许州","汝州","陈州","蔡州",
            "颍州","亳州","寿春府","濠州","滁州","和州","庐州","舒州","蕲州","黄州",
            "光州",
            // C 京西南 荆湖 两浙 江东
            "安州","随州","郢州","复州","江陵府","峡州","归州","均州","房州","鄂州",
            "岳州","鼎州","澧州","潭州","衡州","永州","郴州","建康府","江宁府","扬州",
            "真州","楚州","泰州","通州","海州","平江府","镇江府","常州","湖州","秀州",
            "临安府","绍兴府","衢州","婺州",
            // D 陕西 秦凤 成都 夔州
            "京兆府","华州","同州","耀州","邠州","宁州","庆阳府","环州","延州","鄜州",
            "坊州","丹州","麟州","府州","丰州","延安府","河中府","秦州","泾州","原州",
            "渭州","熙州","河州","兰州","洮州","岷州","阶州","成州","凤州","陇州",
            "会州","兴元府","凤翔府","成都府","绵州","梓州","遂州","果州","阆州","利州",
            "剑州","夔州","万州","忠州","涪州","渝州","泸州","嘉州","眉州","邛州",
            "雅州","黎州","茂州","威州",
            // E 江西 福建 广南
            "洪州","江州","饶州","信州","抚州","吉州","袁州","赣州","台州","处州",
            "温州","福州","泉州","漳州","汀州","南剑州","建州","广州","韶州","循州",
            "潮州","梅州","惠州","南雄州","英州","封州","新州","肇庆府","德庆府","连州",
            "贺州","昭州","梧州","浔州","贵州","横州","宾州","静江府","柳州","宜州",
            "容州","邕州","高州","雷州","琼州","化州","钦州","廉州",
        };

        // ================= 城堡：由北向南 =================
        private static readonly string[] CastleNames =
        {
            // 燕云 河东 河北
            "雁门关","居庸关","紫荆关","倒马关","井陉关","壶关","宁化军","岢岚军","威胜军","平定军",
            "广信军","安肃军","永宁军","北平军","顺安军","保定军","信安军","三角城","扬子城","瓜洲城",
            // 关中 秦凤 西北堡寨
            "潼关","萧关","武关","散关","大散关","镇戎军","保安军","绥德军","晋宁军","定边军",
            "怀德军","震武军","积石军","威武军","平夏堡","长武堡","水洛城","甘谷城","定西城","通远城",
            "古渭寨","德顺城","镇原寨","大顺城","细腰城","金汤城","威羌寨","临洮堡","宁远堡","安远寨",
            // 京西 荆湖 剑门
            "剑门关","虎牢关","轘辕关","静边寨","绥平寨","白马关","分水关","梅关","严关","昆仑关",
            "青石堡","小石堡","石门城","长阳堡","夷陵城","江陵堡","公安城","石首城","巴东城","秭归城",
            // 江淮 两浙
            "涟水军","无为军","广德军","真州堡","海门堡","崇明镇","金山城","乍浦城","澉浦城","定海城",
            "象山城","石浦城","松门城","楚门城","黄岩城","瑞安堡","平阳堡","高邮城","宝应城","盐城",
            // 福建 广南 海防
            "邵武军","兴化军","桂阳军","武冈军","临海军","宁海军","建德军","沙埕堡","福宁城","怀安城",
            "水口城","黄崎镇","南台城","海口城","清源城","石井镇","漳浦城","云霄城","潮阳城","揭阳城",
        };

        private static FieldInfo NameField
        {
            get
            {
                if (_nameField != null) return _nameField;
                try
                {
                    _nameField = typeof(Settlement).GetField("_name",
                        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                catch (Exception ex) { IA.LogException("IASongNames.NameField", ex); }
                return _nameField;
            }
        }

        internal static void Apply()
        {
            IA.Safe("IASongNames.Apply", () =>
            {
                FieldInfo f = NameField;
                if (f == null) { IA.Log("IASongNames: Settlement._name not found, skip."); return; }

                var towns = new List<Settlement>();
                var castles = new List<Settlement>();
                var villages = new List<Settlement>();
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null || s.IsHideout) continue;
                    // 寰宇扩张生成的新据点自带世界地名，不参与「宋化」；否则它们会挤进
                    // 按纬度排好的州府名池，把原有城市的名字整体顶掉。
                    if (IsExpansion(s)) continue;
                    if (s.IsTown) towns.Add(s);
                    else if (s.IsCastle) castles.Add(s);
                    else if (s.IsVillage) villages.Add(s);
                }

                // 由北向南：Y 大者在前。
                Comparison<Settlement> north = (a, b) => PosY(b).CompareTo(PosY(a));
                towns.Sort(north);
                castles.Sort(north);

                var used = new HashSet<string>(StringComparer.Ordinal);
                int n = 0;
                n += AssignByLatitude(f, towns, TownNames, used);
                n += AssignByLatitude(f, castles, CastleNames, used);
                n += NameVillagesByParent(f, villages, used);

                IA.Log("IASongNames: " + n + " settlements renamed (town=" + towns.Count +
                       " castle=" + castles.Count + " village=" + villages.Count + ")");
            });
        }

        private static float PosY(Settlement s)
        {
            try { return s.Position.Y; } catch { return 0f; }
        }

        private static bool IsExpansion(Settlement s)
        {
            string id = s != null ? s.StringId : null;
            return id != null && (id.StartsWith("town_IA", StringComparison.Ordinal) ||
                                  id.StartsWith("castle_IA", StringComparison.Ordinal) ||
                                  id.StartsWith("village_IA", StringComparison.Ordinal));
        }

        private static int AssignByLatitude(FieldInfo f, List<Settlement> list, string[] pool, HashSet<string> used)
        {
            int n = 0;
            for (int i = 0; i < list.Count; i++)
            {
                Settlement s = list[i];
                string name = pool[i % pool.Length];
                if (used.Contains(name) || i >= pool.Length)
                {
                    string[] prefixes = { "新", "东", "西", "南", "北", "上", "下", "广", "安", "永" };
                    int k = i / pool.Length;
                    int guard = 0;
                    do
                    {
                        name = prefixes[(k + guard) % prefixes.Length] + pool[i % pool.Length];
                        guard++;
                    }
                    while (used.Contains(name) && guard < 64);
                }
                used.Add(name);
                if (SetName(f, s, name)) n++;
            }
            return n;
        }

        /// <summary>村庄随父城命名：「开封府」→ 开封东乡 / 开封西乡 / 开封南乡 ……</summary>
        private static int NameVillagesByParent(FieldInfo f, List<Settlement> villages, HashSet<string> used)
        {
            var groups = new Dictionary<string, List<Settlement>>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (Settlement v in villages)
            {
                string key = "";
                try
                {
                    Settlement bound = v.Village != null ? v.Village.Bound : null;
                    if (bound != null) key = bound.StringId ?? "";
                }
                catch { }
                if (key.Length == 0) key = "orphan";

                List<Settlement> g;
                if (!groups.TryGetValue(key, out g))
                {
                    g = new List<Settlement>();
                    groups[key] = g;
                    order.Add(key);
                }
                g.Add(v);
            }

            string[] dirs = { "东", "西", "南", "北", "中" };
            int n = 0;
            foreach (string key in order)
            {
                List<Settlement> g = groups[key];
                g.Sort((a, b) => string.CompareOrdinal(a.StringId ?? "", b.StringId ?? ""));

                string baseName = "";
                try
                {
                    Settlement parent = g[0].Village != null ? g[0].Village.Bound : null;
                    if (parent != null && parent.Name != null) baseName = StripSuffix(parent.Name.ToString());
                }
                catch { }
                if (string.IsNullOrEmpty(baseName)) baseName = "安平";

                for (int i = 0; i < g.Count; i++)
                {
                    string dir = dirs[i % dirs.Length];
                    int round = i / dirs.Length;
                    string name = baseName + dir + (round == 0 ? "" : Num(round + 1)) + "乡";
                    int guard = 0;
                    while (used.Contains(name) && guard < 200)
                    {
                        name = baseName + dir + Num(round + 2 + guard) + "乡";
                        guard++;
                    }
                    used.Add(name);
                    if (SetName(f, g[i], name)) n++;
                }
            }
            return n;
        }

        private static string Num(int v)
        {
            string[] cn = { "一", "二", "三", "四", "五", "六", "七", "八", "九", "十" };
            if (v >= 1 && v <= 10) return cn[v - 1];
            return v.ToString();
        }

        private static string StripSuffix(string nm)
        {
            if (string.IsNullOrEmpty(nm)) return "";
            string[] tails = { "府", "州", "郡", "军", "堡", "关", "城", "县", "镇", "村", "寨", "乡" };
            foreach (string t in tails)
                if (nm.EndsWith(t, StringComparison.Ordinal) && nm.Length > 1)
                    return nm.Substring(0, nm.Length - t.Length);
            return nm;
        }

        private static bool SetName(FieldInfo f, Settlement s, string name)
        {
            try
            {
                f.SetValue(s, new TextObject(name));
                // Settlement.get_Name 优先返回 Party.CustomName：只写 _name 时，
                // 凡有自定义名的据点所有界面仍显示旧名。CustomName 只读，
                // 走引擎 SetCustomName 方法（反射，缺失时回退写 _customName 字段）让新名生效。
                try
                {
                    if (s != null && s.Party != null)
                    {
                        var mi = s.Party.GetType().GetMethod("SetCustomName");
                        if (mi != null) mi.Invoke(s.Party, new object[] { new TextObject(name) });
                        else
                        {
                            var cf = typeof(TaleWorlds.CampaignSystem.Party.PartyBase).GetField("_customName",
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                            if (cf != null) cf.SetValue(s.Party, new TextObject(name));
                        }
                    }
                }
                catch (Exception ex) { IA.LogException("IASongNames.PartyName", ex); }
                return true;
            }
            catch (Exception ex)
            {
                IA.LogException("IASongNames.Set " + (s != null ? s.StringId : "?"), ex);
                return false;
            }
        }
    }
}
