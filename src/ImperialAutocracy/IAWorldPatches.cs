using System;
using System.Reflection;
using System.Xml;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Buildings;
using TaleWorlds.ObjectSystem;

namespace ImperialAutocracy
{
    /// <summary>
    /// 读旧档时 Town/Village.Deserialize 会跳过 owner / 建筑 / hearth / bound，
    /// 新据点在建图前就是空壳，地图初始化会直接访存崩溃。
    /// 这里在反序列化当刻补齐，早于 map scene 初始化。
    /// </summary>
    internal static class IAWorldPatches
    {
        private static bool _applied;
        private static readonly FieldInfo BoundField =
            typeof(Village).GetField("_bound", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo AddBoundVillage =
            typeof(Town).GetMethod("AddBoundVillageInternal", BindingFlags.Instance | BindingFlags.NonPublic);

        internal static void Apply()
        {
            if (_applied) return;
            IA.Safe("WorldPatches.Apply", () =>
            {
                var h = new Harmony("ImperialAutocracy.WorldExpansion");
                MethodInfo town = typeof(Town).GetMethod("Deserialize",
                    BindingFlags.Public | BindingFlags.Instance, null,
                    new[] { typeof(MBObjectManager), typeof(XmlNode) }, null);
                MethodInfo village = typeof(Village).GetMethod("Deserialize",
                    BindingFlags.Public | BindingFlags.Instance, null,
                    new[] { typeof(MBObjectManager), typeof(XmlNode) }, null);
                if (town != null)
                    h.Patch(town, null, new HarmonyMethod(
                        typeof(IAWorldPatches).GetMethod("TownPostfix", BindingFlags.Static | BindingFlags.NonPublic)));
                if (village != null)
                    h.Patch(village, null, new HarmonyMethod(
                        typeof(IAWorldPatches).GetMethod("VillagePostfix", BindingFlags.Static | BindingFlags.NonPublic)));
                _applied = true;
                IA.Log("WorldPatches: town=" + (town != null) + " village=" + (village != null));
            });
        }

        private static void TownPostfix(Town __instance, MBObjectManager objectManager, XmlNode node)
        {
            try
            {
                // 新据点已由 IAExpandLoad 切到新建战役语义、完整读过 XML，此处无需补救。
                if (IAExpandLoad.InNewPath) return;
                if (__instance == null || node == null) return;
                Settlement s = __instance.Settlement;
                if (s == null || !IsNew(s.StringId)) return;
                XmlNode sn = node.ParentNode?.ParentNode;
                if (sn == null) return;

                // 每一步单独兜住：反序列化当刻对象只填了一半，某一步拿到空值不该拖累后面几步。
                Step("owner", () =>
                {
                    if (__instance.OwnerClan != null) return;
                    Clan c = objectManager.ReadObjectReferenceFromXml<Clan>("owner", sn);
                    if (c == null) c = NearestClan(s);
                    if (c != null) __instance.OwnerClan = c;
                });
                Step("buildings", () =>
                {
                    if (__instance.Buildings == null || __instance.Buildings.Count != 0) return;
                    foreach (XmlNode b in node.SelectNodes("Buildings/Building"))
                    {
                        string bid = b.Attributes?["id"]?.Value;
                        if (string.IsNullOrEmpty(bid)) continue;
                        BuildingType bt = objectManager.GetObject<BuildingType>(bid);
                        if (bt == null) continue;
                        int lv = 1;
                        int.TryParse(b.Attributes?["level"]?.Value, out lv);
                        __instance.Buildings.Add(new Building(bt, __instance, 0f, lv));
                    }
                    float prosperity;
                    if (float.TryParse(sn.Attributes?["prosperity"]?.Value, out prosperity))
                        __instance.Prosperity = prosperity;
                    __instance.FoodStocks = Math.Max(__instance.FoodStocks, 600f);
                });
            }
            catch (Exception ex) { IA.Log("WorldPatches.Town: " + ex.Message); }
        }

        private static void Step(string what, Action a)
        {
            try { a(); }
            catch (Exception ex) { IA.Log("WorldPatches." + what + ": " + ex.Message); }
        }

        private static void VillagePostfix(Village __instance, MBObjectManager objectManager, XmlNode node)
        {
            try
            {
                if (IAExpandLoad.InNewPath) return;
                if (__instance == null || node == null) return;
                Settlement s = __instance.Settlement;
                if (s == null || !IsNew(s.StringId)) return;
                Step("village.hearth", () =>
                {
                    if (__instance.Hearth > 0f) return;
                    int hearth;
                    if (int.TryParse(node.Attributes?["hearth"]?.Value, out hearth)) __instance.Hearth = hearth;
                });
                Step("village.bound", () =>
                {
                    if (__instance.Bound != null) return;
                    string bid = node.Attributes?["bound"]?.Value;
                    if (string.IsNullOrEmpty(bid)) return;
                    bid = bid.Replace("Settlement.", "");
                    Settlement bound = Settlement.Find(bid);
                    if (bound == null || bound.Town == null || BoundField == null || AddBoundVillage == null) return;
                    BoundField.SetValue(__instance, bound);
                    AddBoundVillage.Invoke(bound.Town, new object[] { __instance });
                });
            }
            catch (Exception ex) { IA.Log("WorldPatches.Village: " + ex.Message); }
        }

        private static bool IsNew(string id)
        {
            return id != null && (id.StartsWith("town_IA") || id.StartsWith("castle_IA") || id.StartsWith("village_IA"));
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
    }
}
