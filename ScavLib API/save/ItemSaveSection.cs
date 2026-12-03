using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;
using ScavLib.status;
using ScavLib.world;

namespace ScavLib.save
{
    /// <summary>Associates SLA values with the exact item records written by the game.</summary>
    internal static class ItemSaveSection
    {
        private const string Name = "ScavLib";
        private const int Version = 1;
        private static readonly ConditionalWeakTable<SavedItem, Dictionary<string, string>> Pending =
            new ConditionalWeakTable<SavedItem, Dictionary<string, string>>();

        internal static string Write(object value, Formatting formatting, JsonSerializerSettings settings, List<Item> items)
        {
            string json = JsonConvert.SerializeObject(value, formatting, settings);
            var native = (SaveInfo)value;
            var statuses = StatusRuntime.Capture(native.body);
            var worldObjects = PlaceableRuntime.CaptureForSave(native.biome);
            var tiles = TileRuntime.CaptureForSave(native.biome);
            var structures = StructureRuntime.CaptureForSave(native.biome);
            var worldLiquids = WorldLiquidRuntime.CaptureForSave(native.biome);
            var modData = ModSave.Capture(native.body, items, native.items, TogetherWorldSave.WritesWorldFile);
            var records = new JObject();
            for (int index = 0; index < items.Count; index++)
            {
                var data = ItemSaveData.Capture(items[index]);
                if (data == null)
                    continue;
                records[IndexKey(index)] = new JObject
                {
                    ["id"] = items[index].id,
                    // The game compresses ASCII JSON and its reader can infer dates from strings.
                    ["values"] = JsonConvert.SerializeObject(data, Formatting.None,
                        new JsonSerializerSettings { StringEscapeHandling = StringEscapeHandling.EscapeNonAscii })
                };
            }
            if (!records.HasValues && !statuses.HasValues && worldObjects == null && tiles == null && structures == null &&
                worldLiquids == null && modData == null)
                return json;

            if (records.HasValues || modData?["items"] != null)
            {
                if (native.items.Length != items.Count)
                    throw new InvalidOperationException("The native save did not produce one record per captured item.");
                for (int i = 0; i < items.Count; i++)
                    if (!string.Equals(native.items[i].id, items[i].id, StringComparison.Ordinal))
                        throw new InvalidOperationException($"The native item at save index {i} changed during capture.");
            }

            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
            {
                var root = JObject.Load(reader);
                var section = new JObject { ["version"] = Version, ["items"] = records };
                if (statuses.HasValues) section["statuses"] = statuses;
                if (worldObjects != null) section["worldObjects"] = worldObjects;
                if (tiles != null) section["tiles"] = tiles;
                if (structures != null) section["structures"] = structures;
                if (worldLiquids != null) section["worldLiquids"] = worldLiquids;
                if (modData != null) section["modData"] = ModData.Encode(modData);
                root[Name] = section;
                return root.ToString(formatting);
            }
        }

        internal static SavedItem[] Read(JToken token)
        {
            var items = token.ToObject<SavedItem[]>();
            var body = PlayerCamera.main?.body;
            StatusRuntime.Clear(body);
            if (items == null || !(token.Parent?.Parent is JObject root)) return items;
            var section = ReadEnvelope(root);
            if (section == null) return items;

            StatusRuntime.Restore(body, section["statuses"] as JObject);
            ModSave.StageLoad(items, body, section["modData"]);
            if (!TogetherSession.IsRunning)
            {
                PlaceableRuntime.StageSave(WorldGeneration.world, section["worldObjects"]);
                TileRuntime.StageSave(WorldGeneration.world, section["tiles"]);
                WorldLiquidRuntime.StageSave(WorldGeneration.world, section["worldLiquids"]);
                StructureRuntime.StageSave(WorldGeneration.world, section["structures"]);
            }

            if (!(section["items"] is JObject records))
            {
                if (section["items"] != null)
                    ScavLibPlugin.Log.LogWarning("[ItemSaveData] Ignored ScavLib.items because it is not an object.");
                return items;
            }

            foreach (var entry in records.Properties())
            {
                if (!int.TryParse(entry.Name, NumberStyles.None, CultureInfo.InvariantCulture, out int index) ||
                    entry.Name != IndexKey(index) || index >= items.Length || items[index] == null ||
                    !(entry.Value is JObject record) || record["id"]?.Type != JTokenType.String ||
                    !string.Equals((string)record["id"], items[index].id, StringComparison.Ordinal) ||
                    record["values"]?.Type != JTokenType.String)
                {
                    ScavLibPlugin.Log.LogWarning($"[ItemSaveData] Could not match saved item record '{entry.Name}'.");
                    continue;
                }

                try
                {
                    var data = JsonConvert.DeserializeObject<Dictionary<string, string>>((string)record["values"],
                        new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
                    if (data != null && data.Count > 0)
                        Pending.Add(items[index], data);
                }
                catch (JsonException ex)
                {
                    ScavLibPlugin.Log.LogWarning($"[ItemSaveData] Could not read data for '{items[index].id}': {ex.Message}");
                }
            }
            return items;
        }

        internal static JObject ReadEnvelope(JObject root)
        {
            var candidate = root[Name];
            if (candidate == null) return null;
            if (candidate is JObject section && section["version"]?.Type == JTokenType.Integer &&
                string.Equals(section["version"].ToString(), IndexKey(Version), StringComparison.Ordinal))
                return section;

            ScavLibPlugin.Log.LogWarning("[ScavLib] Ignored an unsupported or invalid save section version.");
            return null;
        }

        // Together copies the host player file to the world file during periodic checkpoints.
        // Add run data at that destination. Layer data only describes a same-layer checkpoint.
        internal static void CopyWorldCheckpoint(string source, string destination, bool overwrite)
        {
            string temporary = null;
            try
            {
                var depth = WorldGeneration.world == null ? (int?)null : WorldGeneration.world.biomeDepth;
                var objects = depth.HasValue ? PlaceableRuntime.CaptureForSave(depth.Value, isWorldCheckpoint: true) : null;
                var tiles = depth.HasValue ? TileRuntime.CaptureForSave(depth.Value, isWorldCheckpoint: true) : null;
                var structures = depth.HasValue ? StructureRuntime.CaptureForSave(depth.Value, checkpoint: true) : null;
                var worldLiquids = depth.HasValue ? WorldLiquidRuntime.CaptureForSave(depth.Value, checkpoint: true) : null;
                var modWorld = depth.HasValue ? ModSave.CaptureWorld(WorldGeneration.world) : null;
                var modGlobal = ModSave.CaptureGlobal(WorldGeneration.world);
                if (objects == null && tiles == null && structures == null && worldLiquids == null &&
                    modWorld == null && modGlobal == null)
                {
                    File.Copy(source, destination, overwrite);
                    return;
                }

                var root = JObject.Parse(SaveSystem.Unzip(File.ReadAllBytes(source)));
                bool sameLayer = (int?)root["biome"] == depth;
                if (!sameLayer && modGlobal == null)
                {
                    File.Copy(source, destination, overwrite);
                    return;
                }
                if (!(root[Name] is JObject section))
                {
                    section = new JObject { ["version"] = Version, ["items"] = new JObject() };
                    root[Name] = section;
                }
                if (sameLayer)
                {
                    if (objects != null) section["worldObjects"] = objects;
                    if (tiles != null) section["tiles"] = tiles;
                    if (structures != null) section["structures"] = structures;
                    if (worldLiquids != null) section["worldLiquids"] = worldLiquids;
                }
                if ((sameLayer && modWorld != null) || modGlobal != null)
                {
                    var modData = ModSave.ReadDocument(section["modData"]) ?? new JObject();
                    ModSave.WriteRunSections(modData, sameLayer ? modWorld : null, modGlobal);
                    section["modData"] = ModData.Encode(modData);
                }
                temporary = Path.Combine(Path.GetDirectoryName(destination), "." + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllBytes(temporary, SaveSystem.Zip(root.ToString(Formatting.None)));
                if (overwrite && File.Exists(destination)) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
            }
            finally
            {
                if (temporary != null && File.Exists(temporary)) File.Delete(temporary);
            }
        }

        internal static void Restore(Item item, SavedItem record)
        {
            if (item == null || record == null || !string.Equals(item.id, record.id, StringComparison.Ordinal))
                return;
            ModSave.BindItem(record, item);
            if (Pending.TryGetValue(record, out var data))
            {
                Pending.Remove(record);
                ItemSaveData.Apply(item, data);
            }
        }

        private static string IndexKey(int index) => index.ToString(CultureInfo.InvariantCulture);
    }
}
