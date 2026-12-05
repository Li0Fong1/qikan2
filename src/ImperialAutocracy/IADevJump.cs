using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ModuleManager;

namespace ImperialAutocracy
{
    /// <summary>
    /// 开发期巡游器 / 体检器。仅在模块根目录存在 probe.on 时启用，发行包不带该文件。
    ///
    /// F9  = 镜头跳到下一个新扩张据点（城镇 → 城堡 → 村庄，按坐标排序）
    /// F10 = 镜头回到下一个据点的上一个
    /// F11 = 把新据点的体检结果写进 mod.log（归属/建筑/驻军/民兵/名流/作坊/附属村）
    /// F12 = 镜头回主队
    ///
    /// 相机走 SandBox.View.Map.MapScreen 的反射调用，免得 mod 硬引用 SandBox 程序集。
    /// </summary>
    internal static class IADevJump
    {
        private static bool _checked;
        private static bool _enabled;
        private static readonly List<Settlement> Targets = new List<Settlement>();
        private static int _index = -1;
        private static bool _f9, _f10, _f11;

        private static object _screen;
        private static Type _screenType;
        private static MethodInfo _fastMove;
        private static MethodInfo _fastMain;
        private static PropertyInfo _viewProp;

        private static bool Enabled
        {
            get
            {
                if (_checked) return _enabled;
                _checked = true;
                try
                {
                    _enabled = File.Exists(Path.Combine(
                        ModuleHelper.GetModuleFullPath("ImperialAutocracy"), "probe.on"));
                }
                catch { }
                return _enabled;
            }
        }

        internal static void Tick(float dt)
        {
            if (!Enabled) return;

            bool k6 = false, k7 = false, k8 = false;
            try
            {
                k6 = Input.IsKeyDown(InputKey.F6);
                k7 = Input.IsKeyDown(InputKey.F7);
                k8 = Input.IsKeyDown(InputKey.F8);
            }
            catch { return; }

            if (k7 && !_f9) Step(1);
            if (k8 && !_f10) Step(-1);
            if (k6 && !_f11) IA.Safe("DevJump.report", Report);

            _f9 = k7; _f10 = k8; _f11 = k6;
        }

        /// <summary>
        /// 每帧调用（由 IADevFrame 挂在 MapCameraView.OnBeforeTick 上）。
        /// 战役 TickEvent 只在时间流动时触发，暂停时读不到指令，所以文件通道走这里。
        /// </summary>
        internal static void PollFrame()
        {
            if (!Enabled || Campaign.Current == null) return;
            double now = DateTime.UtcNow.TimeOfDay.TotalSeconds;
            if (now - _lastPoll < 0.35) return;
            _lastPoll = now;
            try { PollFile(); } catch (Exception ex) { IA.Log("DevJump.poll: " + ex.Message); }
        }

        private static string _lastCmd;
        private static double _lastPoll;

        private static void PollFile()
        {
            string path = Path.Combine(ModuleHelper.GetModuleFullPath("ImperialAutocracy"), ".modding", "jump.txt");
            if (!File.Exists(path)) return;
            string cmd = "";
            try { cmd = File.ReadAllText(path).Trim(); } catch { return; }
            if (string.IsNullOrEmpty(cmd) || cmd == _lastCmd) return;
            _lastCmd = cmd;

            if (cmd == "next") { Step(1); return; }
            if (cmd == "prev") { Step(-1); return; }
            if (cmd == "report") { Report(); return; }
            if (cmd == "main") { JumpToMainParty(); return; }
            if (cmd == "ent") { DiagCurrent(); return; }
            if (cmd == "entall") { DiagAll(); return; }
            if (cmd == "dup " + "") { } // no-op guard
            if (cmd.StartsWith("dup ")) { Dup(cmd.Substring(4).Trim()); return; }
            if (cmd == "mesh") { MeshTest(); return; }
            if (cmd == "pfx") { PrefabTest(); return; }
            if (cmd == "preload") { SceneCall(true); return; }
            if (cmd == "sres") { SceneCall(false); return; }
            if (cmd == "prefabs") { PrefabNames(); return; }
            if (cmd == "flag") { FlagTest(); return; }
            if (cmd == "res") { ResTest(); return; }
            if (cmd.StartsWith("dup2 ")) { Dup2(cmd.Substring(5).Trim()); return; }
            if (cmd.StartsWith("fill ")) { Fill(cmd.Substring(5).Trim()); return; }
            if (cmd == "mask") { MaskDump(); return; }
            if (cmd.StartsWith("cam")) { float d; CamDist(float.TryParse(cmd.Substring(3).Trim(), out d) ? d : 15f); return; }
            if (cmd.StartsWith("cmp ")) { Cmp(cmd.Substring(4).Trim()); return; }
            if (cmd.StartsWith("enter ")) { EnterById(cmd.Substring(6).Trim()); return; }
            if (cmd == "neterr") { NetErr(); return; }

            Settlement st = Settlement.Find(cmd);
            if (st == null) { IA.Log("DevJump: no settlement " + cmd); return; }
            IA.Log("DevJump(file) " + Describe(st));
            JumpTo(st);
            Diag(st);
        }

        /// <summary>
        /// 直接进据点（不走地图行军）。等价于在地图上点据点再点「进入」：
        /// RestartPlayerEncounter 建遭遇 → EnterSettlement 生成 LocationEncounter 并派发
        /// EnterSettlementAction（据点菜单由此打开）。用来验证扩张据点的菜单链是否可用。
        /// </summary>
        private static void EnterById(string id)
        {
            try
            {
                if (Campaign.Current == null) { IA.Log("enter: no campaign"); return; }
                Settlement s = Settlement.Find(id);
                if (s == null) { IA.Log("enter: no settlement " + id); return; }
                // 只挪位置，不硬造遭遇：这是引擎自己的寻路调位接口，
                // 落到城门口之后由 MobileParty 的到达判定按原版流程开菜单。
                MobileParty.MainParty.SetPositionAfterMapChange(s.Position);
                Vec2 p = MobileParty.MainParty.Position.ToVec2();
                IA.Log("goto " + id + " party=" + p.X.ToString("0.0") + "," + p.Y.ToString("0.0")
                    + " settle=" + s.Position.ToVec2().X.ToString("0.0") + "," + s.Position.ToVec2().Y.ToString("0.0")
                    + " enc=" + (PlayerEncounter.Current != null));
            }
            catch (Exception ex) { IA.Log("enter EX " + id + ": " + ex); }
        }

        /// <summary>把悬停提示框读的那几个字段逐个打出来，排查「家族 ERROR / 部队 ?? ?」。</summary>
        private static void NetErr()
        {
            try
            {
                if (Campaign.Current == null) return;
                foreach (Settlement s in Settlement.All)
                {
                    if (s == null) continue;
                    bool isNew = IAMapVisual.IsNewId(s.StringId);
                    if (!isNew) continue;
                    string cn = "-", kn = "-", mn = "-", pn = "-", cul = "-", own = "-";
                    try { own = s.OwnerClan != null ? s.OwnerClan.StringId : "NULL"; } catch { own = "EX"; }
                    cn = Tx(s.OwnerClan != null ? s.OwnerClan.Name : null);
                    kn = Tx(s.OwnerClan != null && s.OwnerClan.Kingdom != null ? s.OwnerClan.Kingdom.Name : null);
                    mn = Tx(s.MapFaction != null ? s.MapFaction.Name : null);
                    pn = Tx(s.Party != null ? s.Party.Name : null);
                    cul = Tx(s.Culture != null ? s.Culture.Name : null);
                    string sname = Tx(s.Name);
                    Clan real = null;
                    try { foreach (Clan c in Clan.All) { if (c != null && c.StringId == own) { real = c; break; } } } catch { }
                    string same = real == null ? "notInAll"
                        : (object.ReferenceEquals(real, s.OwnerClan) ? "same" : "diff");
                    IA.Log("neterr " + s.StringId + " name=" + sname + " owner=" + own + " clan=" + cn
                        + " kd=" + kn + " faction=" + mn + " party=" + pn + " cul=" + cul
                        + " sameClan=" + same + " realName=" + Tx(real != null ? real.Name : null));
                    int total = 0, nullName = 0;
                    string sample = "";
                    try
                    {
                        foreach (Clan c in Clan.All)
                        {
                            if (c == null) continue;
                            total++;
                            if (c.Name == null) nullName++;
                            else if (sample.Length < 80) sample += c.Name.ToString() + "/";
                        }
                    }
                    catch { }
                    IA.Log("neterr clans total=" + total + " nullName=" + nullName + " sample=" + sample);
                    break;
                }
            }
            catch (Exception ex) { IA.Log("neterr EX " + ex.Message); }
        }

        /// <summary>
        /// 把一个 TextObject 打印成「id|值|ToString()」三段，专治「界面显示 ERROR」这类查不出来的文本问题：
        /// 引擎的 TextObject.ToString() 在取不到本地化/变量时会直接返回 ERROR，
        /// 而 Value 为 null 说明是压根没设文本（例如自建 Clan 的 Name）。
        /// </summary>
        private static string Tx(TaleWorlds.Localization.TextObject t)
        {
            if (t == null) return "NULLOBJ";
            try
            {
                string v = t.Value;
                string s;
                try { s = t.ToString(); } catch (Exception e) { s = "TOSTRING_EX:" + e.GetType().Name; }
                return "[" + (v ?? "NULLVAL") + "|" + (s ?? "NULLSTR") + "]";
            }
            catch (Exception e) { return "EX:" + e.GetType().Name; }
        }

        private static void Step(int dir)
        {
            if (Campaign.Current == null) return;
            if (Targets.Count == 0) BuildTargets();
            if (Targets.Count == 0) { IA.Log("DevJump: no target"); return; }
            _index = ((_index + dir) % Targets.Count + Targets.Count) % Targets.Count;
            Settlement st = Targets[_index];
            IA.Log("DevJump [" + (_index + 1) + "/" + Targets.Count + "] " + Describe(st));
            JumpTo(st);
        }

        private static void BuildTargets()
        {
            Targets.Clear();
            foreach (Settlement s in Settlement.All)
            {
                if (s == null || s.StringId == null) continue;
                if (!s.StringId.Contains("_IA_")) continue;
                Targets.Add(s);
            }
            Targets.Sort((a, b) =>
            {
                int ka = Kind(a), kb = Kind(b);
                if (ka != kb) return ka.CompareTo(kb);
                return a.Position.Y != b.Position.Y
                    ? a.Position.Y.CompareTo(b.Position.Y)
                    : a.StringId.CompareTo(b.StringId);
            });
        }

        private static int Kind(Settlement s)
        {
            return s.Town != null ? (s.Town.IsCastle ? 1 : 0) : 2;
        }

        internal static string Describe(Settlement s)
        {
            var sb = new StringBuilder();
            sb.Append(s.StringId).Append(" \"").Append(s.Name).Append("\" ");
            sb.Append(s.IsTown ? "town" : s.IsCastle ? "castle" : "village");
            sb.Append(" @").Append(s.Position.X.ToString("0.0")).Append(",").Append(s.Position.Y.ToString("0.0"));
            sb.Append(" culture=").Append(s.Culture != null ? s.Culture.StringId : "null");
            if (s.OwnerClan != null)
            {
                sb.Append(" owner=").Append(s.OwnerClan.StringId);
                sb.Append("/").Append(s.OwnerClan.Kingdom != null ? s.OwnerClan.Kingdom.StringId : "none");
                sb.Append(" ocCul=").Append(s.OwnerClan.Culture != null ? s.OwnerClan.Culture.StringId : "NULL");
            }
            else sb.Append(" owner=null");
            if (s.MapFaction != null) sb.Append(" faction=").Append(s.MapFaction.StringId);
            return sb.ToString();
        }

        internal static void Report()
        {
            if (Campaign.Current == null) return;
            BuildTargets();
            IA.Log("DevJump report: targets=" + Targets.Count);
            int towns = 0, castles = 0, villages = 0;
            int noOwner = 0, noBuilding = 0, noGarrison = 0, noMilitia = 0, noNotable = 0, noBound = 0, noWorkshop = 0;
            foreach (Settlement s in Targets)
            {
                var sb = new StringBuilder("  ");
                sb.Append(s.StringId).Append('|').Append(s.Name);
                if (s.Town != null)
                {
                    if (s.Town.IsCastle) castles++; else towns++;
                    int gar = 0;
                    try { gar = s.Town.GarrisonParty != null ? s.Town.GarrisonParty.MemberRoster.TotalManCount : 0; } catch { }
                    int ws = 0;
                    try { ws = s.Town.Workshops != null ? s.Town.Workshops.Count() : 0; } catch { }
                    int nb = 0;
                    try { nb = s.Notables != null ? s.Notables.Count : 0; } catch { }
                    int bv = 0;
                    try { bv = s.BoundVillages != null ? s.BoundVillages.Count : 0; } catch { }
                    sb.Append("|owner=").Append(s.OwnerClan != null ? s.OwnerClan.StringId : "-");
                    sb.Append("|pros=").Append(s.Town.Prosperity.ToString("0"));
                    sb.Append("|food=").Append(s.Town.FoodStocks.ToString("0"));
                    sb.Append("|mil=").Append(s.Militia.ToString("0"));
                    sb.Append("|gar=").Append(gar);
                    sb.Append("|bld=").Append(s.Town.Buildings != null ? s.Town.Buildings.Count : 0);
                    sb.Append("|ws=").Append(ws);
                    sb.Append("|notab=").Append(nb);
                    sb.Append("|villages=").Append(bv);
                    if (s.OwnerClan == null) noOwner++;
                    if (s.Town.GarrisonParty == null || gar == 0) noGarrison++;
                    if (s.Militia <= 1f) noMilitia++;
                    if (s.Town.Buildings == null || s.Town.Buildings.Count == 0) noBuilding++;
                    if (ws == 0) noWorkshop++;
                    if (nb == 0) noNotable++;
                }
                else if (s.Village != null)
                {
                    villages++;
                    int nb = 0;
                    try { nb = s.Notables != null ? s.Notables.Count : 0; } catch { }
                    sb.Append("|bound=").Append(s.Village.Bound != null ? s.Village.Bound.StringId : "-");
                    sb.Append("|hearth=").Append(s.Village.Hearth.ToString("0"));
                    sb.Append("|notab=").Append(nb);
                    sb.Append("|type=").Append(s.Village.VillageType != null ? s.Village.VillageType.StringId : "-");
                    if (s.Village.Bound == null) noBound++;
                    if (nb == 0) noNotable++;
                }
                IA.Log(sb.ToString());
            }
            IA.Log("DevJump summary: town=" + towns + " castle=" + castles + " village=" + villages
                + " noOwner=" + noOwner + " noBuilding=" + noBuilding + " noGarrison=" + noGarrison
                + " noMilitia=" + noMilitia + " noWorkshop=" + noWorkshop
                + " noNotable=" + noNotable + " noBound=" + noBound);
        }

        /// <summary>地图实体体检：据点 id 在场景里到底有没有实体、有几个子实体、在什么高度。</summary>
        internal static void Diag(Settlement s)
        {
            if (s == null || Campaign.Current == null) return;
            try
            {
                object ms = Campaign.Current.MapSceneWrapper;
                PropertyInfo sp = ms != null ? ms.GetType().GetProperty("Scene") : null;
                object sceneObj = sp != null ? sp.GetValue(ms, null) : null;
                var scene = sceneObj as TaleWorlds.Engine.Scene;
                if (scene == null) { IA.Log("Diag " + s.StringId + ": no scene"); return; }

                string id = s.Party != null ? s.Party.Id : s.StringId;
                float h;
                TaleWorlds.Library.Vec3 n;
                try { Campaign.Current.MapSceneWrapper.GetTerrainHeightAndNormal(s.Position.ToVec2(), out h, out n); }
                catch { h = -999f; }

                TaleWorlds.Engine.GameEntity native = IAMapVisual.NativeLookup(scene, id);
                TaleWorlds.Engine.GameEntity made = IAMapVisual.GetMade(id);
                TaleWorlds.Engine.GameEntity now = scene.GetCampaignEntityWithName(id);

                var sb = new StringBuilder("Diag ");
                sb.Append(id).Append(" terrain=").Append(h.ToString("0.00"));
                try
                {
                    object view = _viewProp != null && _screen != null ? _viewProp.GetValue(_screen, null) : null;
                    sb.Append(" cam=").Append(GetDistance(view).ToString("0.0"));
                }
                catch { }
                try
                {
                    Clan oc = s.OwnerClan;
                    sb.Append(" clan='").Append(oc != null ? (oc.Name != null ? oc.Name.ToString() : "NULLNAME") : "-").Append('\'');
                    sb.Append(" kd='").Append(s.OwnerClan != null && s.OwnerClan.Kingdom != null && s.OwnerClan.Kingdom.Name != null
                        ? s.OwnerClan.Kingdom.Name.ToString() : "-").Append('\'');
                }
                catch { }
                sb.Append('|').Append(E1("native", native)).Append(E1("made", made)).Append(E1("now", now));
                IA.Log(sb.ToString());
            }
            catch (Exception ex) { IA.Log("Diag: " + ex.Message); }
        }

        private static string E1(string label, TaleWorlds.Engine.GameEntity e)
        {
            if (e == null) return label + "=null";
            var sb = new StringBuilder(label).Append("=ok");
            try
            {
                var list = new List<TaleWorlds.Engine.GameEntity>();
                e.GetChildrenRecursive(ref list);
                MatrixFrame f = e.GetGlobalFrame();
                sb.Append("(kids=").Append(list.Count);
                sb.Append(",z=").Append(f.origin.z.ToString("0.0"));
                sb.Append(",vis=").Append(e.IsVisibleIncludeParents() ? 1 : 0);
                sb.Append(",vlv=").Append(e.GetVisibilityLevelMaskIncludingParents());
                sb.Append(",lvl=").Append(e.GetUpgradeLevelOfEntity());
                int meshes = 0, near = 0, visKids = 0;
                float minx = 9e9f, maxx = -9e9f, miny = 9e9f, maxy = -9e9f;
                foreach (TaleWorlds.Engine.GameEntity c in list)
                {
                    if (c.HasTag("bo_town")) meshes++;
                    var cf = c.GetGlobalFrame();
                    if (cf.origin.x < minx) minx = cf.origin.x;
                    if (cf.origin.x > maxx) maxx = cf.origin.x;
                    if (cf.origin.y < miny) miny = cf.origin.y;
                    if (cf.origin.y > maxy) maxy = cf.origin.y;
                    if (Math.Abs(cf.origin.x - f.origin.x) < 60f && Math.Abs(cf.origin.y - f.origin.y) < 60f) near++;
                    if (c.IsVisibleIncludeParents()) visKids++;
                }
                sb.Append(",bo_town=").Append(meshes);
                sb.Append(",near=").Append(near).Append("/").Append(visKids);
                int mm = e.MultiMeshComponentCount;
                foreach (TaleWorlds.Engine.GameEntity c in list) mm += c.MultiMeshComponentCount;
                sb.Append(",mesh=").Append(mm);
                sb.Append(",box=").Append(minx.ToString("0")).Append(",").Append(miny.ToString("0"))
                  .Append("..").Append(maxx.ToString("0")).Append(",").Append(maxy.ToString("0")).Append(')');
            }
            catch (Exception ex) { sb.Append("(err ").Append(ex.GetType().Name).Append(')'); }
            return sb.ToString();
        }

        private static Settlement _cur;

        /// <summary>当前操作的据点：序号优先，其次最近一次跳转，最后取主角所在点最近的据点。</summary>
        private static Settlement Cur()
        {
            if (Campaign.Current == null) return null;
            if (Targets.Count == 0) BuildTargets();
            if (_index >= 0 && _index < Targets.Count) return Targets[_index];
            if (_cur != null) return _cur;
            try
            {
                if (MobileParty.MainParty != null)
                {
                    Settlement best = null;
                    float bd = 1e9f;
                    Vec2 p = MobileParty.MainParty.Position.ToVec2();
                    foreach (Settlement s in Settlement.All)
                    {
                        if (s == null) continue;
                        float dx = s.Position.X - p.X, dy = s.Position.Y - p.Y;
                        float d = dx * dx + dy * dy;
                        if (d < bd) { bd = d; best = s; }
                    }
                    return best;
                }
            }
            catch { }
            return null;
        }

        private static TaleWorlds.Engine.Scene SceneOf()
        {
            try
            {
                object ms = Campaign.Current.MapSceneWrapper;
                PropertyInfo sp = ms != null ? ms.GetType().GetProperty("Scene") : null;
                return (sp != null ? sp.GetValue(ms, null) : null) as TaleWorlds.Engine.Scene;
            }
            catch { return null; }
        }

        /// <summary>升级等级遮罩 −− 据点实体下每个子实体靠它决定在当前缩放/城防等级下是否显示。</summary>
        private static string MaskSummary(string label, TaleWorlds.Engine.GameEntity e)
        {
            if (e == null) return label + "=null";
            var sb = new StringBuilder(label).Append(":root=").Append((uint)e.GetUpgradeLevelMask());
            try
            {
                var list = new List<TaleWorlds.Engine.GameEntity>();
                e.GetChildrenRecursive(ref list);
                var hist = new Dictionary<uint, int>();
                int zero = 0;
                foreach (TaleWorlds.Engine.GameEntity c in list)
                {
                    uint m = (uint)c.GetUpgradeLevelMask();
                    if (m == 0) zero++;
                    int n;
                    hist.TryGetValue(m, out n);
                    hist[m] = n + 1;
                }
                sb.Append(" kids=").Append(list.Count).Append(" zero=").Append(zero).Append(" hist=");
                foreach (KeyValuePair<uint, int> kv in hist) sb.Append(kv.Key).Append('x').Append(kv.Value).Append(' ');
            }
            catch (Exception ex) { sb.Append("(err ").Append(ex.Message).Append(')'); }
            return sb.ToString();
        }

        /// <summary>对比「模板原版实体」与「我们的拷贝」的等级遮罩，顺便打印场景各等级位值。</summary>
        private static void MaskDump()
        {
            try
            {
                Settlement s = Cur();
                if (s == null) { IA.Log("mask: no target"); return; }
                var sb = new StringBuilder("mask scene:");
                foreach (string key in new[] { "level_1", "level_2", "level_3", "civilian", "looted", "siege" })
                {
                    uint v = 0;
                    try { v = Campaign.Current.MapSceneWrapper.GetSceneLevel(key); } catch { }
                    sb.Append(' ').Append(key).Append('=').Append(v);
                }
                IA.Log(sb.ToString());

                string id = s.Party != null ? s.Party.Id : s.StringId;
                var scene = SceneOf();
                IA.Log("mask " + MaskSummary("made(" + id + ")", IAMapVisual.GetMade(id)));
                string tpl = IAMapVisual.ResolvePrefab(id);
                IA.Log("mask " + MaskSummary("tpl(" + tpl + ")", tpl != null && scene != null ? scene.GetCampaignEntityWithName(tpl) : null));
                IA.Log("mask " + MaskSummary("now(" + id + ")", scene != null ? scene.GetCampaignEntityWithName(id) : null));
            }
            catch (Exception ex) { IA.LogException("mask", ex); }
        }

        /// <summary>把原版据点的网格逐个搬到新建实体上，验证「运行时新建实体 + 手工搬网格」能否渲染。</summary>
        private static void MeshTest()
        {
            try
            {
                var scene = SceneOf();
                if (scene == null) { IA.Log("MeshTest: no scene"); return; }
                Settlement s = Cur();
                Settlement van = Settlement.Find("town_A1");
                if (s == null || van == null) { IA.Log("MeshTest: no target"); return; }
                TaleWorlds.Engine.GameEntity src = scene.GetCampaignEntityWithName(van.Party.Id);
                if (src == null) { IA.Log("MeshTest: no src"); return; }

                float h;
                TaleWorlds.Library.Vec3 n;
                Campaign.Current.MapSceneWrapper.GetTerrainHeightAndNormal(s.Position.ToVec2(), out h, out n);
                var root = TaleWorlds.Engine.GameEntity.CreateEmpty(scene, true, true, true);
                root.SetLocalPosition(new Vec3(s.Position.X, s.Position.Y, h + 0.6f));
                root.SetVisibilityExcludeParents(true);
                root.SetReadyToRender(true);

                var all = new List<TaleWorlds.Engine.GameEntity>();
                src.GetChildrenRecursive(ref all);
                all.Add(src);
                int ents = 0, meshes = 0;
                MatrixFrame sf = src.GetGlobalFrame();
                foreach (TaleWorlds.Engine.GameEntity c in all)
                {
                    int cnt = c.MultiMeshComponentCount;
                    if (cnt == 0) continue;
                    var ce = TaleWorlds.Engine.GameEntity.CreateEmpty(scene, false, true, true);
                    MatrixFrame cf = c.GetGlobalFrame();
                    MatrixFrame rel = new MatrixFrame(cf.rotation, cf.origin - sf.origin);
                    ce.SetLocalFrame(ref rel, true);
                    try { ce.SetUpgradeLevelMask(c.GetUpgradeLevelMask()); } catch { }
                    int add = 0;
                    for (int i = 0; i < cnt; i++)
                    {
                        var mm = c.GetMetaMesh(i);
                        for (int j = 0; j < mm.MeshCount; j++)
                        {
                            ce.AddMesh(mm.GetMeshAtIndex(j), true);
                            add++;
                        }
                    }
                    ce.SetVisibilityExcludeParents(true);
                    ce.SetReadyToRender(true);
                    ents++;
                    meshes += add;
                }
                root.CheckResources(true, false);
                IA.Log("MeshTest: " + s.StringId + " from town_A1 ents=" + ents + " meshes=" + meshes + " h=" + h.ToString("0.00"));
            }
            catch (Exception ex) { IA.LogException("MeshTest", ex); }
        }

        /// <summary>把当前据点实体的 Ignore（predisplay）标志清掉，看是不是预显示通道没渲染它。</summary>
        private static void FlagTest()
        {
            try
            {
                Settlement s = Cur();
                if (s == null) { IA.Log("Flag: no target"); return; }
                string id = s.Party != null ? s.Party.Id : s.StringId;
                TaleWorlds.Engine.GameEntity e = IAMapVisual.GetMade(id);
                if (e == null) { IA.Log("Flag: no made entity " + id); return; }
                e.RemoveFromPredisplayEntity();
                e.EntityFlags = (TaleWorlds.Engine.EntityFlags)((uint)e.EntityFlags
                    & ~(uint)TaleWorlds.Engine.EntityFlags.Ignore
                    & ~(uint)TaleWorlds.Engine.EntityFlags.DontSaveToScene);
                e.SetVisibilityExcludeParents(true);
                e.SetReadyToRender(true);
                IA.Log("Flag: cleared for " + id + " " + E1("now", e));
            }
            catch (Exception ex) { IA.LogException("Flag", ex); }
        }

        /// <summary>对比两个据点实体的等级遮罩分布（空格分隔两个 id）。</summary>
        private static void Cmp(string arg)
        {
            try
            {
                var scene = SceneOf();
                if (scene == null) { IA.Log("cmp: no scene"); return; }
                string[] parts = arg.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string p in parts)
                {
                    Settlement s = Settlement.Find(p);
                    if (s == null) { IA.Log("cmp: no settlement " + p); continue; }
                    string id = s.Party != null ? s.Party.Id : s.StringId;
                    TaleWorlds.Engine.GameEntity e = IAMapVisual.GetMade(id) ?? scene.GetCampaignEntityWithName(id);
                    IA.Log("cmp " + MaskSummary(p + "[" + id + "]", e));
                }
            }
            catch (Exception ex) { IA.LogException("cmp", ex); }
        }

        private static TaleWorlds.Engine.GameEntity _lastDup;

        private static int CountMeshes(TaleWorlds.Engine.GameEntity e)
        {
            int n = 0;
            try
            {
                var list = new List<TaleWorlds.Engine.GameEntity>();
                e.GetChildrenRecursive(ref list);
                list.Add(e);
                foreach (TaleWorlds.Engine.GameEntity c in list)
                {
                    int cc = c.MultiMeshComponentCount;
                    for (int i = 0; i < cc; i++)
                    {
                        try
                        {
                            var mm = c.GetMetaMesh(i);
                            if (mm != null) n += mm.MeshCount;
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return n;
        }

        /// <summary>拷贝后把源实体的网格逐个 AddMesh 到拷贝对应子实体上，看看「拷贝丢了网格」是不是画不出来的原因。</summary>
        private static void Fill(string id)
        {
            try
            {
                Settlement s = Settlement.Find(id);
                if (s == null) { IA.Log("fill: no settlement " + id); return; }
                var scene = SceneOf();
                if (scene == null) { IA.Log("fill: no scene"); return; }
                TaleWorlds.Engine.GameEntity src = scene.GetCampaignEntityWithName(s.Party.Id);
                if (src == null) { IA.Log("fill: no entity"); return; }

                TaleWorlds.Engine.GameEntity dst = TaleWorlds.Engine.GameEntity.CopyFrom(scene, src, true, false);
                if (dst == null) { IA.Log("fill: copy null"); return; }

                var a = new List<TaleWorlds.Engine.GameEntity>();
                var b = new List<TaleWorlds.Engine.GameEntity>();
                src.GetChildrenRecursive(ref a);
                dst.GetChildrenRecursive(ref b);
                int n = Math.Min(a.Count, b.Count), added = 0, skipped = 0;
                for (int i = 0; i < n; i++)
                {
                    if (a[i].Name != b[i].Name) { skipped++; continue; }
                    int cc = a[i].MultiMeshComponentCount;
                    for (int k = 0; k < cc; k++)
                    {
                        try
                        {
                            var mm = a[i].GetMetaMesh(k);
                            if (mm == null) continue;
                            int mc = mm.MeshCount;
                            for (int j = 0; j < mc; j++)
                            {
                                try { b[i].AddMesh(mm.GetMeshAtIndex(j), true); added++; } catch { }
                            }
                        }
                        catch { }
                    }
                }

                MatrixFrame sf = src.GetGlobalFrame();
                dst.SetLocalPosition(new Vec3(s.Position.X + 14f, s.Position.Y, sf.origin.z));
                Patch(dst, src);
                dst.Name = "ia_fill_" + id;
                IA.Log("fill " + id + " srcMesh=" + CountMeshes(src) + " dstMesh=" + CountMeshes(dst)
                    + " added=" + added + " skipped=" + skipped + " " + E1("fill", dst));
            }
            catch (Exception ex) { IA.LogException("fill", ex); }
        }

        /// <summary>带全套「让它渲染」补丁的拷贝：可见等级遮罩、强制最高 LOD、去遮挡剔除、逐子实体 ReadyToRender。</summary>
        private static void Dup2(string id)
        {
            try
            {
                Settlement s = Settlement.Find(id);
                if (s == null) { IA.Log("Dup2: no settlement " + id); return; }
                var scene = SceneOf();
                if (scene == null) { IA.Log("Dup2: no scene"); return; }
                TaleWorlds.Engine.GameEntity src = scene.GetCampaignEntityWithName(s.Party.Id);
                if (src == null) { IA.Log("Dup2: no entity " + id); return; }

                TaleWorlds.Engine.GameEntity e = TaleWorlds.Engine.GameEntity.CopyFrom(scene, src, false, false);
                if (e == null) { IA.Log("Dup2: copy null"); return; }
                _lastDup = e;

                e.SetLocalPosition(new Vec3(s.Position.X + 14f, s.Position.Y, src.GetGlobalFrame().origin.z));
                Patch(e, src);
                e.Name = "ia_dup2_" + id;
                IA.Log("Dup2 " + id + " " + E1("copy", e));
                IA.Log("Dup2 " + MaskSummary("copy", e));
            }
            catch (Exception ex) { IA.LogException("Dup2", ex); }
        }

        private static void Patch(TaleWorlds.Engine.GameEntity e, TaleWorlds.Engine.GameEntity src)
        {
            try
            {
                e.EntityFlags = (TaleWorlds.Engine.EntityFlags)((uint)e.EntityFlags
                    & ~(uint)TaleWorlds.Engine.EntityFlags.Ignore
                    & ~(uint)TaleWorlds.Engine.EntityFlags.DontSaveToScene
                    | (uint)TaleWorlds.Engine.EntityFlags.NoOcclusionCulling);
            }
            catch { }
            try { e.SetEnforcedMaximumLodLevel(3); } catch { }
            try { e.UpdateVisibilityMask(); } catch { }
            try { e.SetVisibilityExcludeParents(true); } catch { }
            try { e.SetReadyToRender(true); } catch { }

            try
            {
                var list = new List<TaleWorlds.Engine.GameEntity>();
                e.GetChildrenRecursive(ref list);
                foreach (TaleWorlds.Engine.GameEntity c in list)
                {
                    try { c.UpdateVisibilityMask(); } catch { }
                    try { c.SetReadyToRender(true); } catch { }
                    try { c.SetVisibilityExcludeParents(true); } catch { }
                    try { c.SetEnforcedMaximumLodLevel(3); } catch { }
                }
                IA.Log("Patch: kids=" + list.Count + " vlv=" + e.GetVisibilityLevelMaskIncludingParents());
            }
            catch (Exception ex) { IA.Log("Patch: " + ex.Message); }
        }

        /// <summary>场景级资源准备：PreloadForRendering / CheckResources —— 运行时新建实体要进渲染管线可能就差这一步。</summary>
        private static void SceneCall(bool preload)
        {
            try
            {
                var scene = SceneOf();
                if (scene == null) { IA.Log("scene: no scene"); return; }
                if (preload) scene.PreloadForRendering(); else scene.CheckResources(false);
                IA.Log("scene: " + (preload ? "PreloadForRendering" : "CheckResources(false)") + " done roots=" + scene.RootEntityCount);
            }
            catch (Exception ex) { IA.LogException("scene", ex); }
        }

        /// <summary>场景根实体数量（预制体枚举接口不公开，仅作参考）。</summary>
        private static void PrefabNames()
        {
            var scene = SceneOf();
            IA.Log("prefabs: roots=" + (scene != null ? scene.RootEntityCount : -1));
        }

        /// <summary>验证地图据点是不是「预制体」：PrefabExists + Instantiate 走引擎原生实例化。</summary>
        private static void PrefabTest()
        {
            try
            {
                Settlement s = Cur();
                if (s == null) { IA.Log("pfx: no target"); return; }
                var scene = SceneOf();
                if (scene == null) { IA.Log("pfx: no scene"); return; }
                string id = s.Party != null ? s.Party.Id : s.StringId;
                string tpl = IAMapVisual.ResolvePrefab(id);
                string probe = "town_A1 castle_A1 village_A1_1 " + tpl;
                var sb = new StringBuilder("pfx exists:");
                foreach (string nm in probe.Split(' '))
                {
                    if (string.IsNullOrEmpty(nm)) continue;
                    bool ok = false;
                    try { ok = TaleWorlds.Engine.GameEntity.PrefabExists(nm); } catch { }
                    sb.Append(' ').Append(nm).Append('=').Append(ok ? 1 : 0);
                }
                IA.Log(sb.ToString());
                if (tpl == null) return;

                TaleWorlds.Engine.GameEntity src = scene.GetCampaignEntityWithName(tpl);
                if (src == null) { IA.Log("pfx: no src"); return; }
                MatrixFrame sf = src.GetGlobalFrame();
                float h;
                Vec3 n;
                Campaign.Current.MapSceneWrapper.GetTerrainHeightAndNormal(s.Position.ToVec2(), out h, out n);
                MatrixFrame frame = sf;
                frame.origin = new Vec3(s.Position.X + 14f, s.Position.Y, h + 0.8f);

                TaleWorlds.Engine.GameEntity e = null;
                try { e = TaleWorlds.Engine.GameEntity.Instantiate(scene, tpl, frame, true); }
                catch (Exception ex) { IA.Log("pfx: EX " + ex.Message); }
                if (e == null) { IA.Log("pfx: instantiate null"); return; }
                try { e.Name = "ia_pfx"; } catch { }
                TaleWorlds.Engine.GameEntity par = src.Parent;
                if (par != null) { try { par.AddChild(e, true); e.SetGlobalFrame(ref frame, true); } catch { } }
                IA.Log("pfx: made " + E1("pfx", e));
                IA.Log("pfx: " + MaskSummary("pfx", e));
            }
            catch (Exception ex) { IA.LogException("pfx", ex); }
        }

        /// <summary>只对拷贝做一次同步资源检查（addToQueue=false），验证网格显存是否已就绪。</summary>
        private static void ResTest()
        {
            try
            {
                if (_lastDup == null) { IA.Log("res: no dup"); return; }
                bool ok = _lastDup.CheckResources(false, true);
                IA.Log("res: CheckResources(false,true) = " + ok);
            }
            catch (Exception ex) { IA.LogException("res", ex); }
        }

        /// <summary>把某个据点现有的地图实体再拷一份放到旁边，验证「运行时拷贝的实体到底渲不渲染」。</summary>
        private static void Dup(string id)
        {
            try
            {
                Settlement s = Settlement.Find(id);
                if (s == null) { IA.Log("Dup: no settlement " + id); return; }
                object ms = Campaign.Current.MapSceneWrapper;
                PropertyInfo sp = ms != null ? ms.GetType().GetProperty("Scene") : null;
                var scene = (sp != null ? sp.GetValue(ms, null) : null) as TaleWorlds.Engine.Scene;
                if (scene == null) { IA.Log("Dup: no scene"); return; }
                TaleWorlds.Engine.GameEntity src = scene.GetCampaignEntityWithName(s.Party.Id);
                if (src == null) { IA.Log("Dup: no entity " + id); return; }
                TaleWorlds.Engine.GameEntity e = TaleWorlds.Engine.GameEntity.CopyFrom(scene, src, false, false);
                if (e == null) { IA.Log("Dup: copy null"); return; }
                e.SetLocalPosition(new Vec3(s.Position.X + 14f, s.Position.Y, src.GetGlobalFrame().origin.z));
                e.SetVisibilityExcludeParents(true);
                e.SetReadyToRender(true);
                e.Name = "ia_dup_" + id;
                IA.Log("Dup: " + id + " -> " + E1("copy", e));
                IA.Log("Dup flags src=" + src.EntityFlags + " copy=" + e.EntityFlags
                    + " srcVis=" + (src.IsVisibleIncludeParents() ? 1 : 0));
            }
            catch (Exception ex) { IA.LogException("Dup", ex); }
        }


        private static void DiagCurrent()
        {
            if (Campaign.Current == null) return;
            if (Targets.Count == 0) BuildTargets();
            if (_index < 0 || _index >= Targets.Count) { IA.Log("Diag: no current target"); return; }
            Diag(Targets[_index]);
        }

        private static void DiagAll()
        {
            if (Campaign.Current == null) return;
            if (Targets.Count == 0) BuildTargets();
            foreach (Settlement s in Targets) Diag(s);
            IA.Log("DiagAll: targets=" + Targets.Count + " made=" + IAMapVisual.MadeCount);
        }

        private static bool EnsureCamera()
        {
            if (_screen != null && _fastMove != null) return true;
            try
            {
                if (_screenType == null)
                {
                    foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type t = a.GetType("SandBox.View.Map.MapScreen", false);
                        if (t != null) { _screenType = t; break; }
                    }
                }
                if (_screenType == null) { IA.Log("DevJump: MapScreen type missing"); return false; }
                PropertyInfo inst = _screenType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
                _screen = inst != null ? inst.GetValue(null, null) : null;
                if (_screen == null) return false;
                _fastMove = _screenType.GetMethod("FastMoveCameraToPosition", BindingFlags.Public | BindingFlags.Instance);
                _fastMain = _screenType.GetMethod("FastMoveCameraToMainParty", BindingFlags.Public | BindingFlags.Instance);
                _viewProp = _screenType.GetProperty("MapCameraView", BindingFlags.Public | BindingFlags.Instance);
                return _fastMove != null;
            }
            catch (Exception ex) { IA.Log("DevJump camera: " + ex.Message); return false; }
        }

        internal static void JumpTo(Settlement st)
        {
            if (st == null || !EnsureCamera()) return;
            _cur = st;
            try
            {
                MethodInfo m = null;
                foreach (MethodInfo mi in _screenType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (mi.Name == "FastMoveCameraToPosition") { m = mi; break; }
                }
                if (m == null) { IA.Log("DevJump: no fast move"); return; }

                ParameterInfo[] ps = m.GetParameters();
                object[] args;
                if (ps.Length == 1) args = new object[] { st.Position };
                else if (ps.Length == 2) args = new object[] { st.Position, true };
                else { IA.Log("DevJump: fast move arity " + ps.Length); return; }
                m.Invoke(_screen, args);

                object view = _viewProp != null ? _viewProp.GetValue(_screen, null) : null;
                if (view != null) SetDistance(view, 15f);
            }
            catch (Exception ex) { IA.LogException("DevJump.jump", ex); }
        }

        /// <summary>相机距离：原版默认 38，进屋/据点复位是 15，拉太远就看不清模型。</summary>
        private static void SetDistance(object view, float dist)
        {
            if (view == null) return;
            Type vt = view.GetType();
            foreach (string n in new[] { "TargetCameraDistance", "CameraDistance" })
            {
                PropertyInfo pi = vt.GetProperty(n, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (pi != null && pi.CanWrite)
                {
                    try { pi.SetValue(view, dist, null); continue; } catch { }
                }
                FieldInfo fi = vt.GetField(n, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (fi != null) { try { fi.SetValue(view, dist); } catch { } }
            }
        }

        internal static float GetDistance(object view)
        {
            if (view == null) return -1f;
            PropertyInfo pi = view.GetType().GetProperty("CameraDistance",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (pi == null) return -1f;
            try { return Convert.ToSingle(pi.GetValue(view, null)); } catch { return -1f; }
        }

        private static void CamDist(float dist)
        {
            try
            {
                if (!EnsureCamera()) { IA.Log("cam: no screen"); return; }
                object view = _viewProp != null ? _viewProp.GetValue(_screen, null) : null;
                if (view == null) { IA.Log("cam: no view"); return; }
                SetDistance(view, dist);
                IA.Log("cam: want=" + dist.ToString("0.0") + " now=" + GetDistance(view).ToString("0.0"));
            }
            catch (Exception ex) { IA.LogException("cam", ex); }
        }

        internal static void JumpToMainParty()
        {
            if (!EnsureCamera() || _fastMain == null) return;
            try { _fastMain.Invoke(_screen, null); } catch (Exception ex) { IA.Log("DevJump main: " + ex.Message); }
        }

        private static void SetFloat(Type t, object obj, string name, float v)
        {
            try
            {
                PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (p != null && p.CanWrite) { p.SetValue(obj, v, null); return; }
                FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null) f.SetValue(obj, v);
            }
            catch { }
        }
    }
}
