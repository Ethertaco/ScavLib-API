using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using UnityEngine;

namespace ScavLib.world
{
    /// <summary>Converts SLA's versioned structure format into the regular structure builder.</summary>
    internal sealed class WorldStructureJson
    {
        private const int MaxBytes = 128 * 1024;
        private readonly WorldStructureBuilder _builder;
        private readonly string _owner, _source;
        private readonly List<(string Code, string Path, string Message)> _issues =
            new List<(string, string, string)>();

        private WorldStructureJson(string id, string owner, string source)
        {
            _owner = owner;
            _source = source;
            _builder = WorldStructureBuilder.Create(id, owner);
        }

        internal static WorldStructureBuilder Read(string id, string owner, AssetBytes source)
        {
            var import = new WorldStructureJson(id, owner, source.Name);
            try
            {
                source.Identify(out string path);
                using (var stream = source.Open(path))
                using (var bytes = new BinaryReader(stream))
                {
                    var contents = bytes.ReadBytes(MaxBytes + 1);
                    if (contents.Length > MaxBytes) throw new InvalidDataException("Structure JSON is limited to 128 KiB.");
                    int start = contents.Length >= 3 && contents[0] == 0xef && contents[1] == 0xbb && contents[2] == 0xbf ? 3 : 0;
                    string json = new UTF8Encoding(false, true).GetString(contents, start, contents.Length - start);
                    using (var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = 16, DateParseHandling = DateParseHandling.None })
                    {
                        var root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                        if (reader.Read()) throw new InvalidDataException("Expected one JSON object.");
                        import.ReadTemplate(root);
                    }
                }
            }
            catch (AssetIssue ex) { import.Issue(ex.Path, ex.Message, ex.Code); }
            catch (JsonReaderException ex) { import.Issue(string.IsNullOrEmpty(ex.Path) ? source.Field : ex.Path, ex.Message, "InvalidJson"); }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is DecoderFallbackException)
            {
                import.Issue(source.Field, ex.Message, "InvalidJson");
            }
            return import._builder.WithImportIssues(import._issues.ToArray());
        }

        private void ReadTemplate(JObject root)
        {
            CheckFields(root, "", "version", "layout", "legend", "background", "liquids", "mounts", "prefabs", "loot", "generation");
            if (!Integer(root["version"], "version", 1, 1, out _)) return;

            ReadGrid(root, "", _builder.Layout, _builder.Block, _builder.Tile);
            if (root["background"] != null && Object(root["background"], "background", out var background))
            {
                CheckFields(background, "background", "layout", "legend");
                ReadGrid(background, "background.", _builder.BackgroundLayout, _builder.BackgroundBlock, _builder.BackgroundTile);
            }
            if (root["liquids"] != null) ReadLiquids(root["liquids"]);
            if (root["mounts"] != null) ReadMounts(root["mounts"]);
            if (root["prefabs"] != null) ReadPrefabs(root["prefabs"]);
            if (root["loot"] != null) ReadLoot(root["loot"]);
            if (root["generation"] != null) ReadGeneration(root["generation"]);
        }

        private void ReadLayout(JToken token, string path, Func<string[], WorldStructureBuilder> useLayout)
        {
            if (!Array(token, path, WorldStructureBuilder.MaxSide, out var rows)) return;
            var layout = new string[rows.Count];
            for (int i = 0; i < layout.Length; i++) Text(rows[i], $"{path}[{i}]", out layout[i]);
            useLayout(layout);
        }

        private void ReadGrid(JObject root, string prefix, Func<string[], WorldStructureBuilder> layout,
            Func<char, ushort, WorldStructureBuilder> block, Func<char, string, WorldStructureBuilder> tile)
        {
            ReadLayout(root["layout"], prefix + "layout", layout);
            if (Object(root["legend"], prefix + "legend", out var legend))
            {
                foreach (var entry in legend.Properties())
                {
                    string path = $"{prefix}legend[{entry.Name}]";
                    if (entry.Name.Length != 1) { Issue(path, "Use a one-character layout symbol."); continue; }
                    if (entry.Value.Type == JTokenType.Integer)
                    {
                        if (Integer(entry.Value, path, 0, TileRuntime.NativeTileCount - 1, out int index))
                            block(entry.Name[0], (ushort)index);
                    }
                    else if (Text(entry.Value, path, out string id)) tile(entry.Name[0], WorldId(id));
                }
            }
        }

        private void ReadLiquids(JToken token)
        {
            const string path = "liquids";
            if (!Object(token, path, out var layer)) return;
            CheckFields(layer, path, "layout", "legend");
            ReadLayout(layer["layout"], path + ".layout", _builder.LiquidLayout);
            if (!Object(layer["legend"], path + ".legend", out var legend)) return;
            foreach (var entry in legend.Properties())
            {
                string field = $"{path}.legend[{entry.Name}]";
                if (entry.Name.Length != 1) { Issue(field, "Use a one-character layout symbol."); continue; }
                char marker = entry.Name[0];
                if (entry.Value.Type == JTokenType.Integer)
                {
                    if (Integer(entry.Value, field, 0, NativeFluidRuntime.StockMaximum, out int index))
                        _builder.NativeLiquid(marker, (byte)index);
                }
                else if (entry.Value.Type == JTokenType.String)
                    _builder.Liquid(marker, WorldId((string)entry.Value));
                else if (Object(entry.Value, field, out var pool))
                {
                    CheckFields(pool, field, "id", "amount");
                    bool valid = Text(pool["id"], field + ".id", out string id);
                    float? volume = null;
                    if (pool["amount"] != null)
                    {
                        valid &= Number(pool["amount"], field + ".amount", 0f, 100000f, out float amount, exclusiveMinimum: true);
                        volume = amount;
                    }
                    if (valid) _builder.Liquid(marker, WorldId(id), volume);
                }
            }
        }

        private void ReadMounts(JToken value)
        {
            if (!Array(value, "mounts", WorldStructureBuilder.MaxSockets, out var mounts)) return;
            for (int i = 0; i < mounts.Count; i++)
            {
                string path = $"mounts[{i}]";
                if (!Object(mounts[i], path, out var mount)) continue;
                CheckFields(mount, path, "cell", "face", "id", "pose", "freeStanding", "native", "health");
                bool valid = Cell(mount["cell"], path + ".cell", out var cell);
                valid &= Flag(mount["freeStanding"], path + ".freeStanding", out bool freeStanding);
                valid &= Flag(mount["native"], path + ".native", out bool native);
                var face = PlaceableSurface.Floor;
                if ((!freeStanding && !native) || mount["face"] != null)
                    valid &= Choice(mount["face"], path + ".face", out face);
                valid &= Text(mount["id"], path + ".id", out string id);
                valid &= ReadPose(mount["pose"], path + ".pose", out var pose);
                float? health = null;
                if (mount["health"] is JToken valueToken)
                {
                    valid &= Number(valueToken, path + ".health", .5f, float.MaxValue, out float initialHealth);
                    health = initialHealth;
                }
                if (!valid) continue;
                if (native) _builder.NativeBuilding(cell, id, pose, health);
                else if (freeStanding) _builder.Building(cell, WorldId(id), pose, face, health);
                else if (health.HasValue) Issue(path + ".health", "Initial health is supported for free-standing buildings.");
                else _builder.Mount(cell, face, WorldId(id), pose);
            }
        }

        private void ReadPrefabs(JToken value)
        {
            if (!Array(value, "prefabs", WorldStructureBuilder.MaxSockets, out var prefabs)) return;
            for (int i = 0; i < prefabs.Count; i++)
            {
                string path = $"prefabs[{i}]";
                if (!Object(prefabs[i], path, out var prefab)) continue;
                CheckFields(prefab, path, "cell", "id", "pose");
                bool valid = Cell(prefab["cell"], path + ".cell", out var cell);
                valid &= Text(prefab["id"], path + ".id", out string id);
                valid &= ReadPose(prefab["pose"], path + ".pose", out var pose);
                if (valid) _builder.Prefab(cell, id, pose);
            }
        }

        private void ReadLoot(JToken value)
        {
            if (!Array(value, "loot", WorldStructureBuilder.MaxSockets, out var loot)) return;
            for (int i = 0; i < loot.Count; i++)
            {
                string path = $"loot[{i}]";
                if (!Object(loot[i], path, out var socket)) continue;
                CheckFields(socket, path, "cell", "rolls", "chance", "entries");
                bool valid = Cell(socket["cell"], path + ".cell", out var cell);
                valid &= ReadRolls(socket["rolls"], path + ".rolls", out int minRolls, out int maxRolls);
                float chance = 1f;
                if (socket["chance"] is JToken chanceToken) valid &= Number(chanceToken, path + ".chance", 0f, 1f, out chance);
                valid &= Array(socket["entries"], path + ".entries", 32, out var entries);
                var items = new List<StructureLootEntry>();
                if (entries != null)
                    for (int j = 0; j < entries.Count; j++)
                        valid &= ReadLootEntry(entries[j], $"{path}.entries[{j}]", items);
                if (valid) _builder.Loot(cell, minRolls, maxRolls, chance, items.ToArray());
            }
        }

        private bool ReadRolls(JToken token, string path, out int min, out int max)
        {
            if (!(token is JArray range))
            {
                bool valid = Integer(token, path, 0, 16, out min, fallback: 1);
                max = min;
                return valid;
            }
            min = max = 0;
            if (range.Count != 2) { Issue(path, "Provide the minimum and maximum roll counts."); return false; }
            bool validRange = Integer(range[0], path + "[0]", 0, 16, out min);
            return Integer(range[1], path + "[1]", min, 16, out max) && validRange;
        }

        private bool ReadLootEntry(JToken value, string path, List<StructureLootEntry> items)
        {
            if (!Object(value, path, out var entry)) return false;
            CheckFields(entry, path, "id", "weight", "count", "maxCount", "condition", "pose", "chance");
            bool valid = Text(entry["id"], path + ".id", out string id);
            valid &= Integer(entry["weight"], path + ".weight", 1, 10000, out int weight, fallback: 1);
            valid &= Integer(entry["count"], path + ".count", 1, 16, out int count, fallback: 1);
            valid &= Integer(entry["maxCount"], path + ".maxCount", count, 16, out int maximum, fallback: count);
            valid &= ReadPose(entry["pose"], path + ".pose", out var pose);
            float condition = 1f;
            if (entry["condition"] is JToken token)
                valid &= Number(token, path + ".condition", 0f, 1f, out condition);
            float chance = 1f;
            if (entry["chance"] is JToken chanceToken) valid &= Number(chanceToken, path + ".chance", 0f, 1f, out chance);
            if (valid) items.Add(new StructureLootEntry(id, pose, weight, count, condition, chance, maximum));
            return valid;
        }

        private bool ReadPose(JToken token, string path, out StructurePose pose)
        {
            pose = default;
            if (token == null) return true;
            if (!Object(token, path, out var value)) return false;
            CheckFields(value, path, "offset", "rotation", "scale", "flipX", "flipY");
            bool valid = true;
            float x = 0f, y = 0f, rotation = 0f, scale = 1f;
            if (value["offset"] is JToken offset)
            {
                if (offset is JArray pair && pair.Count == 2)
                {
                    valid &= Number(pair[0], path + ".offset[0]", -.5f, .5f, out x);
                    valid &= Number(pair[1], path + ".offset[1]", -.5f, .5f, out y);
                }
                else { Issue(path + ".offset", "Use a two-element [x, y] subcell offset."); valid = false; }
            }
            if (value["rotation"] is JToken angle) valid &= Number(angle, path + ".rotation", -360f, 360f, out rotation);
            if (value["scale"] is JToken size) valid &= Number(size, path + ".scale", .01f, 10f, out scale);
            valid &= Flag(value["flipX"], path + ".flipX", out bool flipX);
            valid &= Flag(value["flipY"], path + ".flipY", out bool flipY);
            pose = new StructurePose(new Vector2(x, y), rotation, scale, flipX, flipY);
            return valid;
        }

        private void ReadGeneration(JToken value)
        {
            const string path = "generation";
            if (!Object(value, path, out var rule)) return;
            CheckFields(rule, path, "count", "counts", "placement", "randomOrientation", "randomVerticalFlip", "depths");
            bool valid = true;
            var placement = StructurePlacement.EmptyFootprint;
            if (rule["placement"] != null)
                valid &= Choice(rule["placement"], path + ".placement", out placement);
            bool random = false;
            if (rule["randomOrientation"] is JToken flag)
            {
                if (flag.Type == JTokenType.Boolean) random = (bool)flag;
                else { Issue(path + ".randomOrientation", "Use true or false."); valid = false; }
            }
            if (rule["randomVerticalFlip"] is JToken vertical)
            {
                if (vertical.Type == JTokenType.Boolean) _builder.WithRandomVerticalFlip((bool)vertical);
                else { Issue(path + ".randomVerticalFlip", "Use true or false."); valid = false; }
            }
            if (rule["counts"] is JToken specifiedCounts)
            {
                if (rule["count"] != null) { Issue(path + ".count", "Choose either count or per-depth counts."); valid = false; }
                if (rule["depths"] != null) { Issue(path + ".depths", "List the depths as keys in counts."); valid = false; }
                if (ReadCounts(specifiedCounts, path + ".counts", out var counts) && valid)
                    _builder.GenerateByDepth(counts, placement, random);
                return;
            }
            valid &= Integer(rule["count"], path + ".count", 1, WorldStructureBuilder.MaxSpawnCount, out int count);
            int[] depths = System.Array.Empty<int>();
            if (rule["depths"] != null)
            {
                if (Array(rule["depths"], path + ".depths", WorldStructureBuilder.MaxDepthRules, out var values))
                {
                    depths = new int[values.Count];
                    for (int i = 0; i < depths.Length; i++)
                        valid &= Integer(values[i], $"{path}.depths[{i}]", 0, int.MaxValue, out depths[i]);
                }
                else valid = false;
            }
            if (valid) _builder.Generate(count, placement, random, depths);
        }

        private bool ReadCounts(JToken token, string path, out Dictionary<int, int> counts)
        {
            counts = new Dictionary<int, int>();
            if (!Object(token, path, out var data)) return false;
            if (data.Count > WorldStructureBuilder.MaxDepthRules)
            {
                Issue(path, "List at most 128 depths.");
                return false;
            }
            bool valid = true;
            foreach (var entry in data.Properties())
            {
                string field = $"{path}[{entry.Name}]";
                if (!int.TryParse(entry.Name, NumberStyles.None, CultureInfo.InvariantCulture, out int depth) ||
                    entry.Name != depth.ToString(CultureInfo.InvariantCulture))
                {
                    Issue(field, "Use a zero-based depth without leading zeroes.");
                    valid = false;
                }
                else if (Integer(entry.Value, field, 0, WorldStructureBuilder.MaxSpawnCount, out int count)) counts.Add(depth, count);
                else valid = false;
            }
            return valid;
        }

        private string WorldId(string id) => TileRuntime.ValidKey(id) ? _owner + ":" + id : id;

        private void CheckFields(JObject obj, string path, params string[] allowed)
        {
            foreach (var entry in obj.Properties())
                if (!allowed.Contains(entry.Name))
                    Issue(path.Length == 0 ? entry.Name : path + "." + entry.Name, "Unknown field.");
        }

        private bool Cell(JToken token, string path, out Vector2Int cell)
        {
            cell = default;
            if (!(token is JArray pair) || pair.Count != 2) { Issue(path, "Use a two-element [x, y] cell."); return false; }
            bool valid = Integer(pair[0], path + "[0]", 0, WorldStructureBuilder.MaxSide - 1, out int x);
            valid &= Integer(pair[1], path + "[1]", 0, WorldStructureBuilder.MaxSide - 1, out int y);
            cell = new Vector2Int(x, y);
            return valid;
        }

        private bool Integer(JToken token, string path, int min, int max, out int number, int? fallback = null)
        {
            number = fallback ?? 0;
            if (token == null && fallback.HasValue) return true;
            if (token?.Type == JTokenType.Integer && int.TryParse(token.ToString(), out number) && number >= min && number <= max) return true;
            Issue(path, min == max ? $"Use the integer {min}." : $"Use an integer from {min} to {max}.");
            return false;
        }

        private bool Number(JToken token, string path, float min, float max, out float number, bool exclusiveMinimum = false)
        {
            number = 0f;
            if ((token?.Type == JTokenType.Integer || token?.Type == JTokenType.Float) &&
                float.TryParse(token.ToString(Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
                (exclusiveMinimum ? number > min : number >= min) && number <= max) return true;
            Issue(path, exclusiveMinimum ? $"Use a number above {min} and at most {max}." : $"Use a number between {min} and {max}.");
            return false;
        }

        private bool Flag(JToken token, string path, out bool value)
        {
            value = token?.Type == JTokenType.Boolean && (bool)token;
            if (token == null || token.Type == JTokenType.Boolean) return true;
            Issue(path, "Use true or false.");
            return false;
        }

        private bool Text(JToken token, string path, out string text)
        {
            text = token?.Type == JTokenType.String ? (string)token : null;
            if (text != null) return true;
            Issue(path, "Use a string.");
            return false;
        }

        private bool Choice<T>(JToken token, string path, out T result) where T : struct
        {
            result = default;
            if (token?.Type == JTokenType.String && Enum.TryParse((string)token, true, out result) &&
                Enum.IsDefined(typeof(T), result) && string.Equals(result.ToString(), (string)token, StringComparison.OrdinalIgnoreCase)) return true;
            Issue(path, $"Choose one of {string.Join(", ", Enum.GetNames(typeof(T)))}.");
            return false;
        }

        private bool Object(JToken value, string path, out JObject result)
        {
            result = value as JObject;
            if (result != null) return true;
            Issue(path, "Use an object.");
            return false;
        }

        private bool Array(JToken value, string path, int max, out JArray result)
        {
            result = value as JArray;
            if (result != null && result.Count <= max) return true;
            result = null;
            Issue(path, $"Use an array of at most {max} entries.");
            return false;
        }

        private void Issue(string path, string message, string code = "InvalidStructureJson") =>
            _issues.Add((code, path, $"'{_source}': {message}"));
    }
}
