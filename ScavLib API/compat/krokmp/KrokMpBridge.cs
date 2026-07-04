using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;
using KrokoshaCasualtiesMP; // 方案B：允许 using

namespace ScavLib.compat.krokmp
{
    internal static class KrokMpBridge
    {
        internal const string Guid = "KrokoshaCasualtiesMP";
        internal static bool Enabled { get; private set; }
        public static bool IsEnabled => Enabled;
        internal static void Init(Harmony harmony)
        {
            if (!Chainloader.PluginInfos.ContainsKey(Guid)) return;
            Enabled = true;

            try
            {
                harmony.PatchAll(typeof(KrokMpGoSyncPatch));
                harmony.PatchAll(typeof(KrokMpConSpawnPatch));

                // --- 新增：注册验证补丁，解决无限生成问题 ---
                harmony.PatchAll(typeof(KrokMpValidationPatch));

                save.SaveCompanionFile.SaveDirResolver = ResolveMpSaveDir;
                ScavLibPlugin.Log.LogInfo("[KrokMpBridge] Krokosha MP bridge initialized with ValidationFix.");
            }
            catch (Exception ex)
            {
                Enabled = false;
                ScavLibPlugin.Log.LogError($"[KrokMpBridge] Init failed: {ex}");
            }
        }


        private static string ResolveMpSaveDir()
        {
            // 如果联机未运行，回退到 persistentDataPath
            if (!KrokoshaScavMultiplayer.network_system_is_running)
                return Application.persistentDataPath;

            // 1. 优先尝试 Krok 的路径替换字段
            if (!string.IsNullOrEmpty(SavesystemPatch.savedatapathreplacement))
                return SavesystemPatch.savedatapathreplacement;

            // 2. 其次尝试 MP 存档文件夹
            if (SavesystemPatch.HasMultiplayerSaveFile())
                return SavesystemPatch.mpsavefolder;

            return Application.persistentDataPath;
        }
    }
}
