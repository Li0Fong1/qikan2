using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ModuleManager;

namespace ImperialAutocracy
{
    /// <summary>
    /// 开发期地形采样器：把战役地图的可走地形逐格导出，供离线生成据点坐标。
    /// 只在模块根目录存在 probe.on 时运行，正式发行包不带该文件，不会产生副作用。
    /// 导出 probe_terrain.bin（每格 float 高度 + 地形类型 + 标记）与 probe_settlements.csv。
    /// </summary>
    public class IAWorldProbeBehavior : CampaignBehaviorBase
    {
        private const int Grid = 384;

        public override void RegisterEvents()
        {
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
        }

        public override void SyncData(IDataStore dataStore) { }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            IA.Safe("WorldProbe", Export);
        }

        private static void Export()
        {
            string dir = ModuleHelper.GetModuleFullPath("ImperialAutocracy");
            if (!File.Exists(Path.Combine(dir, "probe.on"))) return;

            string binPath = Path.Combine(dir, "probe_terrain.bin");
            string csvPath = Path.Combine(dir, "probe_settlements.csv");
            if (File.Exists(binPath) && File.Exists(csvPath))
            {
                IA.Log("WorldProbe: already exported, skip.");
                return;
            }

            if (Campaign.Current == null || Campaign.Current.MapSceneWrapper == null)
            {
                IA.Log("WorldProbe: no map scene.");
                return;
            }

            var map = Campaign.Current.MapSceneWrapper;
            Vec2 min = Vec2.Zero, max = Vec2.Zero;
            float maxHeight = 0f;
            Vec2 terrainSize = Vec2.Zero;
            try { map.GetMapBorders(out min, out max, out maxHeight); } catch (Exception ex) { IA.LogException("WorldProbe.borders", ex); }
            try { terrainSize = map.GetTerrainSize(); } catch (Exception ex) { IA.LogException("WorldProbe.size", ex); }
            IA.Log("WorldProbe: borders " + min.X + "," + min.Y + " -> " + max.X + "," + max.Y +
                   " maxH=" + maxHeight + " size=" + terrainSize.X + "," + terrainSize.Y);

            // 若 GetMapBorders 失败，退回地形尺寸。
            if (max.X <= min.X || max.Y <= min.Y)
            {
                min = Vec2.Zero;
                max = new Vec2(terrainSize.X > 0f ? terrainSize.X : 1024f,
                               terrainSize.Y > 0f ? terrainSize.Y : 1024f);
            }

            using (var fs = new FileStream(binPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var bw = new System.IO.BinaryWriter(fs, Encoding.UTF8))
            {
                bw.Write("IAT1");
                bw.Write(Grid);
                bw.Write(min.X); bw.Write(min.Y);
                bw.Write(max.X); bw.Write(max.Y);
                bw.Write(maxHeight);
                bw.Write(terrainSize.X); bw.Write(terrainSize.Y);

                float minH = float.MaxValue, maxH = float.MinValue;
                int land = 0, water = 0, invalid = 0;
                for (int j = 0; j < Grid; j++)
                {
                    float y = min.Y + (max.Y - min.Y) * j / (Grid - 1);
                    for (int i = 0; i < Grid; i++)
                    {
                        float x = min.X + (max.X - min.X) * i / (Grid - 1);
                        var cv = new CampaignVec2(new Vec2(x, y), true);
                        float h = 0f;
                        bool ok = false;
                        byte flags = 0;
                        try { ok = map.GetHeightAtPoint(cv, ref h); } catch { }
                        if (ok) flags |= 1;
                        try { if (cv.Face.IsValid()) flags |= 2; } catch { }
                        TerrainType tt = TerrainType.Plain;
                        try { tt = map.GetTerrainTypeAtPosition(cv); } catch { }

                        if (tt == TerrainType.Water || tt == TerrainType.OpenSea || tt == TerrainType.CoastalSea ||
                            tt == TerrainType.Lake || tt == TerrainType.NonNavigableRiver || tt == TerrainType.SeaRestriction)
                        {
                            water++;
                        }
                        else
                        {
                            land++;
                        }
                        if (!ok) invalid++;
                        if (h < minH) minH = h;
                        if (h > maxH) maxH = h;

                        bw.Write(h);
                        bw.Write((byte)tt);
                        bw.Write(flags);
                    }
                }
                IA.Log("WorldProbe: grid=" + Grid + " land=" + land + " water=" + water +
                       " noHeight=" + invalid + " hRange=" + minH + ".." + maxH);
            }

            var sb = new StringBuilder();
            sb.AppendLine("id,name,kind,x,y,height,terrain,owner,culture,prosperity,hearth");
            foreach (Settlement s in Settlement.All)
            {
                if (s == null) continue;
                float h = 0f;
                string terr = "";
                try
                {
                    var cv = new CampaignVec2(s.Position.ToVec2(), true);
                    bool ok = map.GetHeightAtPoint(cv, ref h);
                    if (!ok) h = float.NaN;
                    TerrainType tt2 = map.GetTerrainTypeAtPosition(cv);
                    terr = map.GetTerrainTypeName(tt2);
                }
                catch { }
                string kind = s.IsTown ? "town" : s.IsCastle ? "castle" : s.IsVillage ? "village" : s.IsHideout ? "hideout" : "other";
                string owner = "";
                try { if (s.OwnerClan != null) owner = s.OwnerClan.StringId; } catch { }
                string culture = "";
                try { if (s.Culture != null) culture = s.Culture.StringId; } catch { }
                float prosperity = 0f;
                try { if (s.Town != null) prosperity = s.Town.Prosperity; } catch { }
                float hearth = 0f;
                try { if (s.Village != null) hearth = s.Village.Hearth; } catch { }

                sb.Append(s.StringId).Append(',')
                  .Append('"').Append((s.Name != null ? s.Name.ToString() : "").Replace("\"", "'")).Append('"').Append(',')
                  .Append(kind).Append(',')
                  .Append(s.Position.X.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                  .Append(s.Position.Y.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                  .Append(h.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                  .Append(terr).Append(',')
                  .Append(owner).Append(',')
                  .Append(culture).Append(',')
                  .Append(prosperity.ToString("F1", CultureInfo.InvariantCulture)).Append(',')
                  .Append(hearth.ToString("F1", CultureInfo.InvariantCulture))
                  .AppendLine();
            }
            File.WriteAllText(csvPath, sb.ToString(), Encoding.UTF8);
            IA.Log("WorldProbe: settlements exported " + Settlement.All.Count);
        }
    }
}
