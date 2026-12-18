using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Steamworks;

namespace BoomerangFuOnline.Runtime
{
    // 只检查原版已加载的运行时，不创建 SteamManager、测试监听或第二套回调循环。
    internal static class SteamNetProbe
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetModuleFileName(IntPtr module, StringBuilder path, int size);

        private const uint Game = 965680;
        private static bool? _supported;
        private static bool _verifiedPath;
        private static SteamManager _manager;
        internal static string Unavailable()
        {
            if (!_supported.HasValue)
            {
                var handle = GetModuleHandle("steam_api64.dll");
                if (handle == IntPtr.Zero) return "等待游戏加载 Steam";
                var path = new StringBuilder(1024);
                if (GetModuleFileName(handle, path, path.Capacity) == 0) return "无法识别 Steam 运行库";
                var info = FileVersionInfo.GetVersionInfo(path.ToString());
                _supported = info.ProductName == "Steam Client API" && info.CompanyName == "Valve Corporation";
                Plugin.Log.LogInfo(_supported.Value ? "[Steam] 检测到 Steam 客户端接口" :
                    "[Steam] 当前运行库不支持真实好友联机，保留 UDP 入口");
            }
            if (!_supported.Value) return "请使用原版 Steam 运行库，从已登录的 Steam 启动游戏。";
            // 仅启动 Steam 客户端不足以表明本次游戏由 Steam 启动。
            if (Environment.GetEnvironmentVariable("SteamAppId") != "965680" ||
                Environment.GetEnvironmentVariable("SteamGameId") != "965680")
                return "请从 Steam 库启动 Boomerang Fu";
            if (_manager == null) _manager = UnityEngine.Object.FindObjectOfType<SteamManager>();
            if (_manager == null || !_manager.isActiveAndEnabled || !SteamManager.Initialized)
                return "等待原版游戏初始化 Steam";
            if (!SteamUser.BLoggedOn() || !SteamUser.GetSteamID().IsValid()) return "等待 Steam 登录或恢复网络";
            var app = SteamUtils.GetAppID();
            if (app.m_AppId != Game) return "Steam 游戏编号不匹配";
            if (!_verifiedPath)
            {
                if (SteamApps.GetAppInstallDir(app, out string dir, 2048) == 0 || string.IsNullOrEmpty(dir))
                    return "未找到 Steam 库中的游戏";
                string data = Path.GetFullPath(Path.Combine(dir, "Boomerang Fu_Data"));
                if (!string.Equals(data, Path.GetFullPath(UnityEngine.Application.dataPath), StringComparison.OrdinalIgnoreCase))
                    return "请从 Steam 库启动已安装的游戏";
                _verifiedPath = true;
            }
            if (!SteamApps.BIsSubscribedApp(app)) return "当前 Steam 账号没有可用的游戏许可";
            return null;
        }
    }
}