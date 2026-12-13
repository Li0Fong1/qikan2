using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Engine;
using TaleWorlds.Library;

namespace ImperialAutocracy
{
    /// <summary>
    /// 扩张据点的地图模型。
    ///
    /// 引擎的链路是：SettlementVisual.OnStartup → Scene.GetCampaignEntityWithName(据点 id)
    ///   → 有 → 直接用；没有 → MapScene.AddNewEntityToMapScene(id) 走 GameEntity.Instantiate 预制体。
    /// 地图据点模型并不是预制体，而是场景里按 id 命名的实体，所以 Instantiate 必然返回 null，
    /// 随后 StrategicEntity 空引用。原版据点靠编辑器预先摆在地图上，我们的新据点没有实体。
    ///
    /// 对策：直接拦 Scene.GetCampaignEntityWithName——这是唯一的入口，也是唯一出口。
    /// 新据点第一次被查询时，就地用「同文化同档次」的原版据点实体做深拷贝（含子实体/网格），
    /// 改名成新据点 id，按目标地形高度落位，返回给引擎。之后 OnStartup 后续逻辑
    /// （攻城器械挂点、旗帜位、MapScreen.VisualsOfEntities 注册、predisplay 预显示）全部照常走，
    /// 视觉表现与原版据点完全一致。
    /// </summary>
    internal static class IAMapVisual
    {
        private static bool _applied;
        private static bool _busy;
        private static readonly Dictionary<string, GameEntity> Made = new Dictionary<string, GameEntity>();
        // 实体缓存必须跟随场景：读档/新战役会重建地图场景，旧实体随之销毁，
        // 复用已销毁实体（引擎侧指针悬空）是访问违例级卡退。场景一变即整库作废。
        private static Scene _scene;

        internal static void Apply()
        {
            // 顺便把开发期每帧钩子挂上（SandBox 已载入的时机与这里一致）。
            if (IA.DevMode) IA.Safe("DevFrame.Apply", IADevFrame.Apply);
            if (_applied) return;
            IA.Safe("MapVisual.Apply", () =>
            {
                MethodInfo get = AccessTools.Method(typeof(Scene), "GetCampaignEntityWithName",
                    new[] { typeof(string) });
                if (get == null) { IA.Log("MapVisual: GetCampaignEntityWithName not found"); return; }
                var h = new Harmony("ImperialAutocracy.MapVisual");
                h.Patch(get, prefix: new HarmonyMethod(
                    AccessTools.Method(typeof(IAMapVisual), nameof(PreGet))));
                _applied = true;
                IA.Log("MapVisual: hooked Scene.GetCampaignEntityWithName");
            });
        }

        /// <summary>新据点 id（与扩张 XML 对应）。</summary>
        internal static bool IsNewId(string id)
        {
            return IAExpandLoad.IsNewId(id);
        }

        private static bool PreGet(Scene __instance, string name, ref GameEntity __result)
        {
            try
            {
                if (_busy || name == null || !IsNewId(name)) return true;
                if (!ReferenceEquals(__instance, _scene))
                {
                    Made.Clear();
                    _scene = __instance;
                }
                GameEntity cached;
                if (Made.TryGetValue(name, out cached) && cached != null)
                {
                    __result = cached;
                    return false;
                }
                Settlement s = Settlement.Find(name);
                if (s == null) return true;
                GameEntity e = Create(__instance, s);
                if (e == null) return true;
                Made[name] = e;
                __result = e;
                return false;
            }
            catch (Exception ex)
            {
                IA.Log("MapVisual.PreGet " + name + ": " + ex.Message);
                return true;
            }
        }

        /// <summary>绕过钩子，问引擎本来有没有这个实体（诊断用）。</summary>
        internal static GameEntity NativeLookup(Scene scene, string id)
        {
            if (scene == null || id == null) return null;
            _busy = true;
            try { return scene.GetCampaignEntityWithName(id); }
            catch { return null; }
            finally { _busy = false; }
        }

        internal static GameEntity GetMade(string id)
        {
            GameEntity e;
            return id != null && Made.TryGetValue(id, out e) ? e : null;
        }

        internal static int MadeCount { get { return Made.Count; } }

        private static float TerrainHeight(Vec2 p)
        {
            try
            {
                float h;
                Vec3 n;
                Campaign.Current.MapSceneWrapper.GetTerrainHeightAndNormal(p, out h, out n);
                return h;
            }
            catch { return 0f; }
        }

        /// <summary>给新据点造实体：优先用模板实体自己的预制体名实例化，退而求其次做深拷贝。</summary>
        private static GameEntity Create(Scene scene, Settlement s)
        {
            string id = s.Party != null ? s.Party.Id : s.StringId;
            string prefab = ResolvePrefab(id);
            if (prefab == null) { IA.Log("MapVisual: no template for " + id); return null; }

            GameEntity src = null;
            try { src = NativeLookup(scene, prefab); } catch { }
            if (src == null) { IA.Log("MapVisual: template missing " + prefab + " for " + id); return null; }

            MatrixFrame sf;
            try { sf = src.GetGlobalFrame(); }
            catch { sf = MatrixFrame.Identity; }

            // 保留模板相对地面的高度差，再落到目标点的地形高度上——否则在起伏地形上会埋进山里。
            float hSrc = TerrainHeight(sf.origin.AsVec2);
            float hDst = TerrainHeight(s.Position.ToVec2());
            float z = sf.origin.z - hSrc + hDst;
            MatrixFrame frame = sf;
            frame.origin = new Vec3(s.Position.X, s.Position.Y, z);

            // 地图据点的模型实体本身是预制体实例，取它的预制体名重新实例化才是「原生」做法：
            // CreateEmpty(CopyFrom) 出来的实体能拿到子实体层级，但网格组件不会一起复制，画面上什么也没有。
            GameEntity e = null;
            string prefabName = null;
            try { prefabName = src.GetPrefabName(); } catch { }
            if (!string.IsNullOrEmpty(prefabName))
            {
                // createPhysics 必须给 true：false 会造出没有碰撞体的实体——
                // 地图上点不中（无法选为目标 → 永远进不了城），实测 476 旗与隐形城都由此而来。
                try { e = GameEntity.Instantiate(scene, prefabName, frame, true); }
                catch (Exception ex) { IA.Log("MapVisual: instantiate EX " + prefabName + ": " + ex.Message); }
            }
            if (e == null)
            {
                // createPhysics 必须给 true：SettlementVisual 刷新等级可见性时会对每个子实体
                // 调 SetPhysicsState，没有物理体的实体上做这件事会直接把引擎打崩。
                e = GameEntity.CopyFrom(scene, src, true, false);
            }
            if (e == null) { IA.Log("MapVisual: build null " + id + " prefab=" + prefabName); return null; }

            // 地图据点实体挂在同一个父节点下（campaign 层），新建实体必须挂回同一层，
            // 否则场景树里“看得见”却不在该层的渲染列表里，画面上什么也不出现。
            GameEntity parent = null;
            string parentName = "-";
            try { parent = src.Parent; parentName = parent != null ? (parent.Name ?? "?") : "-"; } catch { }
            try
            {
                if (parent != null) parent.AddChild(e, true);
                e.SetGlobalFrame(ref frame, true);
            }
            catch (Exception ex) { IA.Log("MapVisual: parent/place " + id + " " + ex.Message); }

            try { e.SetVisibilityExcludeParents(true); } catch { }
            try { e.SetReadyToRender(true); } catch { }

            // 关键一步：升级等级遮罩（UpgradeLevelMask）。
            // SettlementVisual.SetSettlementLevelVisibility 每帧按
            //   (子实体遮罩 & 当前等级遮罩) == 当前等级遮罩  → 显示，否则 SetVisibilityExcludeParents(false)
            // 决定每个子实体露不露面；当前等级遮罩由城墙等级（level_1/2/3）+ civilian/siege 位拼成。
            // 运行时拷贝出来的实体遮罩全为 0，于是「0 & 当前遮罩」永远不等于当前遮罩，
            // 95 个子实体全被判为不可见——画面上就只剩一块空地加名字牌。按模板逐个照抄遮罩即可。
            int copied = MirrorMasks(src, e);
            // 注意：不要在 OnStartup 期间调 CheckResources —— 读档时给 114 个实体做资源检查
            // 会在一秒后把引擎打崩（实测两次稳定复现）。
            bool res = false;
            try { e.Name = id; } catch (Exception ex) { IA.Log("MapVisual: rename " + id + " " + ex.Message); }

            int kids = 0, mesh = 0;
            try
            {
                var list = new List<GameEntity>();
                e.GetChildrenRecursive(ref list);
                kids = list.Count;
                mesh = e.MultiMeshComponentCount;
                foreach (GameEntity c in list) mesh += c.MultiMeshComponentCount;
            }
            catch { }
            IA.Log("MapVisual: made " + id + " via " + prefab + " prefab='" + prefabName + "' parent='" + parentName + "' kids=" + kids
                + " mesh=" + mesh + " mask=" + copied + " res=" + res + " z=" + z.ToString("0.0") + " terrain=" + hDst.ToString("0.0"));
            return e;
        }

        /// <summary>把模板实体的升级等级遮罩逐个子实体照抄到拷贝上（两边层级同构，按名字对齐）。</summary>
        private static int MirrorMasks(GameEntity src, GameEntity dst)
        {
            int n = 0;
            try { dst.SetUpgradeLevelMask(src.GetUpgradeLevelMask()); n++; } catch { }
            try
            {
                var a = new List<GameEntity>();
                var b = new List<GameEntity>();
                src.GetChildrenRecursive(ref a);
                dst.GetChildrenRecursive(ref b);
                int total = Math.Min(a.Count, b.Count);
                for (int i = 0; i < total; i++)
                {
                    try
                    {
                        if (a[i].Name != b[i].Name) continue;      // 层级不同构就不敢乱抄
                        b[i].SetUpgradeLevelMask(a[i].GetUpgradeLevelMask());
                        n++;
                    }
                    catch { }
                }
            }
            catch (Exception ex) { IA.Log("MapVisual: mask " + ex.Message); }
            return n;
        }

        /// <summary>同文化、同档次的既有据点作为实体模板。</summary>
        internal static string ResolvePrefab(string id)
        {
            Settlement s = Settlement.Find(id);
            if (s == null) return null;
            string sameCulture = null, sameKindAnyCulture = null, anyVillage = null;
            foreach (Settlement o in Settlement.All)
            {
                if (o == null || o == s || o.StringId == null) continue;
                if (IsNewId(o.StringId)) continue;
                if (o.Party == null) continue;
                if (s.IsTown && !o.IsTown) continue;
                if (s.IsCastle && !o.IsCastle) continue;
                if (s.IsVillage && !o.IsVillage) continue;
                if (s.IsFortification)
                {
                    if (o.Culture == s.Culture) { if (sameCulture == null) sameCulture = o.StringId; }
                    else if (sameKindAnyCulture == null) sameKindAnyCulture = o.StringId;
                }
                else
                {
                    if (sameKindAnyCulture == null) sameKindAnyCulture = o.StringId;
                    if (o.Village != null && s.Village != null &&
                        o.Village.VillageType == s.Village.VillageType)
                    {
                        if (o.Culture == s.Culture) return o.StringId;
                        if (anyVillage == null) anyVillage = o.StringId;
                    }
                    if (o.Culture == s.Culture && sameCulture == null && o.Village != null)
                        sameCulture = o.StringId;
                }
            }
            return sameCulture ?? anyVillage ?? sameKindAnyCulture;
        }
    }
}
