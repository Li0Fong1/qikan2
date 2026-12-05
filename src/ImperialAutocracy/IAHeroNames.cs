using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Localization;

namespace ImperialAutocracy
{
    /// <summary>
    /// 全图人物宋化改名。
    ///
    /// 规则：
    ///   1) 名字里已经有汉字的（玩家自定名、本 Mod 招揽的辅臣、科举进士）一律不动；
    ///   2) 其余按 StringId 排序后确定性取名——同一个存档每次进游戏名字都一样；
    ///   3) 姓名全局去重，撞名就顺延取下一个，不会出现两个「赵世忠」；
    ///   4) 家族名（如 Vlandia 的「瓦兰公社」）一并改成「赵氏 / 钱氏」，改的是族长的姓。
    ///
    /// 写入用 Hero.SetName(TextObject, TextObject)（引擎自带的公开接口，会顺手清部队名缓存），
    /// 同时把 Hero.CharacterObject 的名字字段同步过去，避免队伍/名册界面仍显示旧名。
    /// </summary>
    internal static class IAHeroNames
    {
        private static readonly string[] Surnames =
        {
            "赵", "钱", "孙", "李", "周", "吴", "郑", "王", "冯", "陈", "褚", "卫", "蒋", "沈", "韩", "杨",
            "朱", "秦", "许", "何", "吕", "施", "张", "孔", "曹", "严", "华", "金", "魏", "陶", "姜", "谢",
            "邹", "喻", "柏", "窦", "章", "云", "苏", "潘", "葛", "范", "彭", "鲁", "韦", "马", "苗", "方",
            "俞", "任", "袁", "柳", "鲍", "史", "唐", "费", "廉", "岑", "薛", "雷", "贺", "倪", "汤", "滕",
            "罗", "毕", "郝", "安", "常", "傅", "康", "卜", "顾", "孟", "平", "黄", "穆", "萧", "尹", "姚",
            "邵", "湛", "汪", "祁", "毛", "狄", "米", "贝", "明", "臧", "计", "伏", "成", "戴", "谈", "宋",
        };

        /// <summary>双字名：宋人取名的常用字组合。</summary>
        private static readonly string[] GivenTwo =
        {
            "世忠", "彦博", "廷玉", "元晦", "安石", "光世", "邦彦", "宗泽", "元敬", "伯远",
            "文山", "端礼", "俊明", "汝愚", "梦得", "景略", "敏中", "惟演", "公亮", "尧臣",
            "道济", "元嘉", "义真", "子明", "仲宣", "季札", "伯禽", "叔向", "子产", "无忌",
            "长孺", "广汉", "充国", "安国", "定远", "博望", "冠军", "龙骧", "虎臣", "云长",
            "翼德", "子龙", "孟起", "汉升", "公瑾", "伯符", "仲谋", "元直", "文长", "孝先",
            "公明", "佐治", "元让", "妙才", "子孝", "子廉", "仲康", "文若", "公达", "奉孝",
            "承嗣", "延昭", "继隆", "守拙", "从简", "知节", "利用", "怀德", "惟正", "崇文",
            "希哲", "师道", "端明", "梦炎", "应龙", "子才", "仲甫", "季常", "德昭", "元镇",
            "子固", "茂叔", "明道", "伊川", "横渠", "龟山", "了翁", "西山", "北溪", "东莱",
            "克明", "允恭", "允文", "允武", "秉忠", "守仁", "守义", "守礼", "守智", "守信",
        };

        private static readonly string[] GivenOne =
        {
            "肇", "构", "昚", "惇", "扩", "昀", "禥", "昰", "昺", "桓",
            "琦", "瑗", "顼", "佶", "桓", "桓", "楷", "栻", "栎", "樘",
            "武", "穆", "烈", "刚", "毅", "雄", "杰", "俊", "英", "豪",
            "龙", "虎", "彪", "威", "猛", "胜", "安", "邦", "定", "国",
            "兴", "福", "康", "宁", "平", "顺", "文", "德", "仁", "礼",
            "智", "信", "谦", "俭", "让", "贤", "良", "才", "学", "谋",
        };

        /// <summary>
        /// 本家子弟若是「五个汉字以内、没有引号间隔号」的干净名字，视为玩家自定，保留不动。
        /// 其余（外族音译名、带「医师」之类称号的）一律改成汉名。
        /// </summary>
        private static bool KeepAsIs(Hero h, string name)
        {
            if (h == null || string.IsNullOrEmpty(name)) return false;
            Hero me = IA.Player;
            if (me == null || me.Clan == null || h.Clan != me.Clan) return false;
            if (name.Length < 1 || name.Length > 5) return false;
            foreach (char c in name)
                if (c < 0x4E00 || c > 0x9FFF) return false;   // 必须全是汉字
            return true;
        }

        private static bool HasCJK(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char c in s)
                if (c >= 0x4E00 && c <= 0x9FFF) return true;
            return false;
        }

        private static int StableHash(string s)
        {
            unchecked
            {
                int h = 17;
                if (s != null)
                    foreach (char c in s) h = h * 31 + c;
                return h & 0x7FFFFFFF;
            }
        }

        private static string MakeGiven(string id, int round)
        {
            int seed = StableHash(id) + round * 7919;
            int k = (seed / 13) % 10;
            if (k < 7)
                return GivenTwo[(seed / 7) % GivenTwo.Length];
            return GivenOne[(seed / 3) % GivenOne.Length];
        }

        // ------------------------------------------------------------------
        // 姓氏谱系：儿女随父姓，父不详随母姓，再不详按 id 确定性分配。
        // 已有中文名的长辈（玩家自定名、旧改名者），其名首字即传给子孙。
        // ------------------------------------------------------------------

        private static Dictionary<string, string> BuildSurnames(List<Hero> list)
        {
            var map = new Dictionary<string, string>();
            var visiting = new HashSet<string>();
            foreach (Hero h in list) SurOf(h, map, visiting);
            return map;
        }

        private static string SurOf(Hero h, Dictionary<string, string> map, HashSet<string> visiting)
        {
            if (h == null || h.StringId == null) return null;
            if (map.TryGetValue(h.StringId, out string s)) return s;
            if (!visiting.Add(h.StringId)) return null;      // 谱系成环，按无亲长者处理

            string cur = h.Name != null ? h.Name.ToString() : "";
            Hero me = IA.Player;
            if (HasCJK(cur) && (h == me || IA.HasFlag(h, "cn") || KeepAsIs(h, cur)))
            {
                map[h.StringId] = cur.Substring(0, 1);
            }
            else
            {
                string ps = null;
                try { if (h.Father != null && h.Father != h) ps = SurOf(h.Father, map, visiting); } catch { }
                if (string.IsNullOrEmpty(ps))
                    try { if (h.Mother != null && h.Mother != h) ps = SurOf(h.Mother, map, visiting); } catch { }
                if (string.IsNullOrEmpty(ps))
                    ps = Surnames[StableHash(h.StringId ?? "") % Surnames.Length];
                map[h.StringId] = ps;
            }
            return map[h.StringId];
        }

        // ------------------------------------------------------------------

        /// <summary>
        /// 出生即名：新生儿立刻按父姓（父系不在宗族则随母姓，再退而取宗族之姓）
        /// 取汉名，清除模板随机名与外号——不必等下次读档的全图改名。
        /// </summary>
        internal static void NameNewborn(Hero baby)
        {
            if (baby == null) return;
            IA.Safe("IAHeroNames.NameNewborn", () =>
            {
                Hero me = IA.Player;
                Clan fam = me != null ? me.Clan : null;

                string root = null;
                // 姓随在宗族内的那一支（父系优先）；两系皆在宗族则父系优先；
                // 两系皆不在（外姓入宗）则取宗主之姓。
                if (baby.Father != null && (fam == null || baby.Father.Clan == fam)) root = CJKRoot(baby.Father);
                if (string.IsNullOrEmpty(root) && baby.Mother != null && (fam == null || baby.Mother.Clan == fam)) root = CJKRoot(baby.Mother);
                if (string.IsNullOrEmpty(root)) root = CJKRoot(baby.Father);
                if (string.IsNullOrEmpty(root)) root = CJKRoot(baby.Mother);
                if (string.IsNullOrEmpty(root)) root = CJKRoot(me);
                if (string.IsNullOrEmpty(root))
                    root = Surnames[StableHash(baby.StringId ?? "") % Surnames.Length];

                var used = new HashSet<string>();
                try { foreach (Hero h in Hero.AllAliveHeroes) if (h != null && h.Name != null) used.Add(h.Name.ToString()); } catch { }

                string full = null;
                for (int round = 0; round < 40 && full == null; round++)
                {
                    string cand = root + MakeGiven(baby.StringId ?? "", round);
                    if (!used.Contains(cand)) full = cand;
                }
                if (full == null) full = root + "氏嗣";
                string given = full.Length > 1 ? full.Substring(1) : full;
                baby.SetName(new TextObject(full), new TextObject(given));
                SyncCharacterName(baby, full);
                IA.SetFlag(baby, "cn", true);
                IA.Log("IAHeroNames: newborn named " + full);
            });
        }

        /// <summary>谱系中最近一位汉字姓名者的首字（自身→父→母递归），找不到返回 null。</summary>
        private static string CJKRoot(Hero h, HashSet<string> visiting = null)
        {
            if (h == null) return null;
            if (visiting == null) visiting = new HashSet<string>();
            if (h.StringId != null && !visiting.Add(h.StringId)) return null;
            string cur = h.Name != null ? h.Name.ToString() : "";
            if (cur.Length > 0 && cur.Length <= 5)
            {
                bool allCjk = true;
                foreach (char c in cur)
                    if (c < 0x4E00 || c > 0x9FFF) { allCjk = false; break; }
                if (allCjk) return cur.Substring(0, 1);
            }
            string ps = null;
            try { ps = CJKRoot(h.Father, visiting); } catch { }
            if (string.IsNullOrEmpty(ps))
                try { ps = CJKRoot(h.Mother, visiting); } catch { }
            return ps;
        }

        /// <summary>
        /// 本 Mod 生成英雄的统一命名落账：SetName + 名册同步 + cn 标志。
        /// 打了 cn 标志的名字从此固定，全图改名不再动它。
        /// </summary>
        internal static void Stamp(Hero hero, string full)
        {
            if (hero == null || string.IsNullOrEmpty(full)) return;
            try
            {
                var used = new HashSet<string>();
                foreach (Hero x in Hero.AllAliveHeroes)
                    if (x != null && x != hero && x.Name != null) used.Add(x.Name.ToString());
                if (used.Contains(full))
                {
                    string basis = full;
                    string picked = null;
                    foreach (string c in GivenOne)
                    {
                        string cand = basis + c;
                        if (!used.Contains(cand)) { picked = cand; break; }
                    }
                    full = picked ?? (basis + "卿");
                }
            }
            catch { }
            // SetName(fullName, firstName)：FirstName 应为「名」而非「姓」，
            // 旧版传 full.Substring(0,1) 使所有生成角色的 {FIRST_NAME} 只剩一个姓。
            try { hero.SetName(new TextObject(full), new TextObject(full.Length > 1 ? full.Substring(1) : full)); } catch { }
            SyncCharacterName(hero, full);
            IA.SetFlag(hero, "cn", true);
        }

        internal static void Apply()
        {
            IA.Safe("IAHeroNames.Apply", () =>
            {
                int renamed = 0, skipped = 0;
                var used = new HashSet<string>();
                var list = new List<Hero>();
                try
                {
                    foreach (Hero h in Hero.AllAliveHeroes)
                        if (h != null) list.Add(h);
                }
                catch (Exception ex) { IA.LogException("IAHeroNames.Enumerate", ex); }

                // 按 StringId 排序，保证同一存档每次分配的姓名一致
                list.Sort((a, b) => string.CompareOrdinal(a.StringId ?? "", b.StringId ?? ""));

                // 先建姓氏谱系：儿女随父姓
                var surMap = BuildSurnames(list);

                Hero me = IA.Player;
                foreach (Hero h in list)
                {
                    IA.Safe("IAHeroNames.One", () =>
                    {
                        string cur = h.Name != null ? h.Name.ToString() : "";

                        // 保留：玩家本人、已由本 Mod 命名过的（cn=1）。
                        // 不再豁免「本家子弟的干净中文名」——引擎模板随机名（如 亚丝娜、
                        // “勇者”阿屈尔）也是汉字，留着只会永远顶着外族名。
                        if (h == me || IA.HasFlag(h, "cn"))
                        {
                            skipped++;
                            used.Add(cur);
                            if (h == me) IA.SetFlag(h, "cn", true);
                            return;
                        }

                        string sur = null;
                        if (h.StringId != null && surMap.TryGetValue(h.StringId, out string sv)) sur = sv;
                        if (string.IsNullOrEmpty(sur))
                            sur = Surnames[StableHash(h.StringId ?? "") % Surnames.Length];

                        string full = null;
                        for (int round = 0; round < 40 && full == null; round++)
                        {
                            string cand = sur + MakeGiven(h.StringId ?? "", round);
                            if (!used.Contains(cand)) full = cand;
                        }
                        if (full == null) return;
                        used.Add(full);

                        string given = full.Length > 1 ? full.Substring(1) : full;
                        h.SetName(new TextObject(full), new TextObject(given));
                        SyncCharacterName(h, full);
                        IA.SetFlag(h, "cn", true);          // 只改一次，此后固定
                        renamed++;
                    });
                }

                int clans = RenameClans();
                IA.Log("IAHeroNames: " + renamed + " heroes renamed, " + skipped + " kept, " + clans + " clans renamed.");
            });
        }

        /// <summary>CharacterObject 的 Name 只有 getter，反射写回，队伍名册才不会显示旧名。</summary>
        private static void SyncCharacterName(Hero h, string full)
        {
            try
            {
                if (h == null || h.CharacterObject == null) return;
                FieldInfo fi = h.CharacterObject.GetType().GetField("<Name>k__BackingField",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (fi != null) fi.SetValue(h.CharacterObject, new TextObject(full));
            }
            catch (Exception ex) { IA.LogException("IAHeroNames.SyncCharacterName", ex); }
        }

        private static int RenameClans()
        {
            return IA.Safe("IAHeroNames.RenameClans", () =>
            {
                int n = 0;
                var used = new HashSet<string>();
                var clans = new List<Clan>();
                try
                {
                    foreach (Clan c in Clan.All) if (c != null) clans.Add(c);
                }
                catch { }
                clans.Sort((a, b) => string.CompareOrdinal(a.StringId ?? "", b.StringId ?? ""));

                foreach (Clan c in clans)
                {
                    IA.Safe("IAHeroNames.RenameOneClan", () =>
                    {
                        string cur = c.Name != null ? c.Name.ToString() : "";
                        Hero me = IA.Player;

                        // 玩家本家不改名；已经是「X氏」的也不再动；改过的记在玩家元数据里，永久固定。
                        if (me != null && c == me.Clan) { used.Add(cur); return; }
                        if (cur.Length >= 2 && cur.Length <= 4 && cur.EndsWith("氏", StringComparison.Ordinal))
                        { used.Add(cur); return; }
                        if (me != null && IA.HasFlag(me, "cnclan_" + (c.StringId ?? "")))
                        { used.Add(cur); return; }

                        string sn = null;
                        try
                        {
                            Hero leader = c.Leader;
                            if (leader != null && leader.Name != null && HasCJK(leader.Name.ToString()))
                                sn = leader.Name.ToString().Substring(0, 1);
                        }
                        catch { }
                        if (string.IsNullOrEmpty(sn))
                        {
                            int seed = StableHash(c.StringId ?? "");
                            sn = Surnames[seed % Surnames.Length];
                        }

                        string nm = sn + "氏";
                        for (int i = 2; used.Contains(nm) && i < 40; i++)
                            nm = sn + "氏" + i;
                        used.Add(nm);

                        c.ChangeClanName(new TextObject(nm), new TextObject(nm));
                        if (me != null) IA.SetFlag(me, "cnclan_" + (c.StringId ?? ""), true);
                        n++;
                    });
                }
                return n;
            }, 0);
        }
    }
}
