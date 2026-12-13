using System;
using System.IO;
using System.Reflection;
using SandBox;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.SaveSystem;
using TaleWorlds.SaveSystem.Load;

namespace ImperialAutocracy
{
    // 主菜单自动载入存档。
    // 背景：TaleWorlds 自绘窗口（启动器/游戏）对一切合成输入免疫——SendInput、mouse_event、
    // PostMessage 全部被吞（实测 2026-12-06），无法用脚本点「载入游戏」。
    // 因此改为 flag 文件驱动：模块根目录放 ia_autoload.txt（内容 = 存档名），
    // 模块加载完成、主菜单就绪后，程序化复刻 SavedGameVM.StartGame 的载入链：
    //   LoadResult lr = MBSaveLoad.LoadMetaDataOfSaveFile(saveName);
    //   MBSaveLoad.OnStartGame(lr);
    //   MBGameManager.StartNewGame(new SandBoxGameManager(lr));
    // （主菜单下 Game.Current == null，SavedGameVM.StartGame 里的 CleanStates 分支不进入。）
    // 载入成功后（OnGameLoaded 由 SubModule 负责）删除 flag，防止崩溃重启后无限重入。
    public static class IAAutoload
    {
        private static bool _consumed;   // flag 已处理（成功/失败/不存在），本会话不再尝试
        private static string _saveName;
        private static double _waited;   // LoadingFinished 之后的等待秒数
        private static bool _fired;      // StartNewGame 已触发

        private static string FlagPath()
        {
            // Assembly.Location = 模块 bin/Win64_Shipping_Client/ImperialAutocracy.dll → 上两级到模块根
            string dir = Path.GetDirectoryName(typeof(IAAutoload).Assembly.Location);
            dir = Path.GetDirectoryName(Path.GetDirectoryName(dir));
            return Path.Combine(dir, "ia_autoload.txt");
        }

        private static void Consume()
        {
            _consumed = true;
            try
            {
                string p = FlagPath();
                if (File.Exists(p)) File.Delete(p);
            }
            catch { }
        }

        // dt = 引擎帧间隔（秒）
        public static void Tick(float dt)
        {
            if (_consumed || _fired) return;
            try
            {
                // 1. 读 flag
                if (_saveName == null)
                {
                    string p = FlagPath();
                    if (!File.Exists(p)) { _consumed = true; return; }
                    _saveName = File.ReadAllText(p).Trim();
                    if (string.IsNullOrEmpty(_saveName)) { _consumed = true; return; }
                    IA.Log("AutoLoad: flag found, save=" + _saveName);
                }

                // 2. 等模块加载与主菜单就绪
                TaleWorlds.MountAndBlade.Module module = TaleWorlds.MountAndBlade.Module.CurrentModule;
                if (module == null || !module.LoadingFinished) return;

                // 只在主菜单（尚无 Game 实例）时触发；已进战役说明手动载过了
                if (Game.Current != null)
                {
                    IA.Log("AutoLoad: game instance already running, abort");
                    Consume();
                    return;
                }

                // 主菜单 UI 就绪缓冲，避免在画面尚未弹出时启动加载
                _waited += dt;
                if (_waited < 5.0) return;

                // 3. 复刻 SavedGameVM.StartGame
                // LoadMetaDataOfSaveFile 是 private static，走反射；
                // GetSaveFileWithName / OnStartGame 是 public。
                SaveGameFileInfo info = MBSaveLoad.GetSaveFileWithName(_saveName);
                if (info == null)
                {
                    IA.Log("AutoLoad: save not found: " + _saveName);
                    Consume();
                    return;
                }
                // 2026-12-10 修复：LoadMetaDataOfSaveFile 在 125802 返回 MetaData 而非 LoadResult，
                // 旧代码直接强转每次读档都抛 InvalidCastException。引擎实测会自己完成读档
                // （rgl_log 的 LOAD STATISTICS + PreloadScreen 实证），这条路径本就是冗余兜底。
                // 这里改为类型安全：拿到什么就判断什么，取不到 LoadResult 就静默跳过，
                // 不再抛异常污染日志；若引擎某天真的不自动读了，再单独补正确的 API。
                MethodInfo loadMeta = typeof(MBSaveLoad).GetMethod(
                    "LoadMetaDataOfSaveFile", BindingFlags.NonPublic | BindingFlags.Static);
                object raw = loadMeta != null
                    ? loadMeta.Invoke(null, new object[] { _saveName })
                    : null;
                LoadResult lr = raw as LoadResult;
                if (lr == null)
                {
                    IA.Log("AutoLoad: engine-managed load (LoadMetaDataOfSaveFile returned "
                        + (raw == null ? "null" : raw.GetType().Name) + ", not LoadResult); skip");
                    Consume();
                    return;
                }
                if (!lr.Successful)
                {
                    IA.Log("AutoLoad: load result unsuccessful for " + _saveName);
                    Consume();
                    return;
                }
                IA.Log("AutoLoad: metadata ok, firing StartNewGame for " + _saveName);
                MBSaveLoad.OnStartGame(lr);
                MBGameManager.StartNewGame(new SandBoxGameManager(lr));
                _fired = true;
                IA.Log("AutoLoad: StartNewGame fired for " + _saveName);
                Consume();
            }
            catch (Exception ex)
            {
                IA.Log("AutoLoad: " + ex);
                Consume();
            }
        }
    }
}
