using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.save;
using ScavLib.world;

namespace ScavLib.compat.casmp
{
    /// <summary>Persists SLA world sections in Together's room file.</summary>
    internal static class TogetherWorldSave
    {
        private static Func<string> _worldSavePath;
        private static FieldInfo _currentSavePath;

        internal static bool WritesWorldFile => !TogetherSession.IsRunning ||
            (_currentSavePath != null && _worldSavePath != null &&
             string.Equals((string)_currentSavePath.GetValue(null), _worldSavePath(), StringComparison.OrdinalIgnoreCase));

        internal static void Initialize()
        {
            if (!TogetherSession.IsAvailable) return;
            var harmony = new Harmony("com.kanisuko.scavlib.together.worldsave");
            try
            {
                var assembly = TogetherSession.Assembly;
                var saves = assembly.GetType("Together.SavesystemPatch", true);
                _worldSavePath = TogetherSession.Bind<Func<string>>(AccessTools.PropertyGetter(saves, "mpsavefolder"));
                _currentSavePath = AccessTools.Field(saves, "savedatapathreplacement") ??
                    throw new MissingFieldException(saves.FullName, "savedatapathreplacement");
                harmony.Patch(AccessTools.DeclaredMethod(saves, "ApplyPeekedWorldState"),
                    postfix: new HarmonyMethod(typeof(TogetherWorldSave), nameof(ReadTogetherSave)));
                var checkpoint = assembly.GetType("Together.PlayerCheckpoint", true);
                harmony.Patch(AccessTools.DeclaredMethod(checkpoint, "CopyHostFlag"),
                    transpiler: new HarmonyMethod(typeof(TogetherWorldSave), nameof(WriteCheckpointWorldSections)));
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                _worldSavePath = null;
                _currentSavePath = null;
                ScavLibPlugin.Log.LogError($"[ScavLib] Together world save support could not start: {ex.GetBaseException().Message}");
            }
        }

        private static void ReadTogetherSave(WorldGeneration __0)
        {
            if (!TogetherSession.IsRunning || TogetherSession.IsRemoteClient) return;
            string file = Path.Combine(_worldSavePath(), "save.sv");
            if (!File.Exists(file)) return;
            try
            {
                var save = JObject.Parse(SaveSystem.Unzip(File.ReadAllBytes(file)));
                var section = ItemSaveSection.ReadEnvelope(save);
                if (section == null) return;
                var modData = ModSave.ReadDocument(section["modData"]);
                ModSave.StageGlobal(__0, modData);
                PlaceableRuntime.StageSave(__0, section["worldObjects"]);
                TileRuntime.StageSave(__0, section["tiles"]);
                WorldLiquidRuntime.StageSave(__0, section["worldLiquids"]);
                StructureRuntime.StageSave(__0, section["structures"]);
                ModSave.RestoreWorld(__0, modData);
            }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogWarning($"[ScavLib] Could not read SLA data from the Together world save: {ex.Message}");
            }
        }

        private static IEnumerable<CodeInstruction> WriteCheckpointWorldSections(IEnumerable<CodeInstruction> instructions)
        {
            var copy = AccessTools.DeclaredMethod(typeof(File), nameof(File.Copy), new[] { typeof(string), typeof(string), typeof(bool) });
            var replacement = AccessTools.DeclaredMethod(typeof(ItemSaveSection), nameof(ItemSaveSection.CopyWorldCheckpoint));
            int replaced = 0;
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(copy))
                {
                    instruction.operand = replacement;
                    replaced++;
                }
                yield return instruction;
            }
            if (replaced != 1) throw new InvalidOperationException("Together's host checkpoint has no unique world file copy.");
        }
    }
}
