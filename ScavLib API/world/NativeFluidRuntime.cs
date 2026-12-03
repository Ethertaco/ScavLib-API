using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;
using ScavLib.compat.ccl;
using UnityEngine;

namespace ScavLib.world
{
    internal static class NativeFluidRuntime
    {
        private const string CclPrefix = "ccl:";
        private static readonly string[] StockIds = { null, "groundwater", "lumalgae", "oil", "sap", "dirtywater", "magma", "redsludge" };
        private static readonly HashSet<Vector2Int> Edited = new HashSet<Vector2Int>();
        private static readonly HashSet<Vector2Int> Moving = new HashSet<Vector2Int>();
        private static readonly Dictionary<string, byte> PoolIndices = new Dictionary<string, byte>(StringComparer.Ordinal);
        private static readonly Dictionary<byte, string> PoolIds = new Dictionary<byte, string>();
        private static readonly Dictionary<byte, string> FillIds = new Dictionary<byte, string>();
        private static readonly Dictionary<Vector2Int, byte> Mirrors = new Dictionary<Vector2Int, byte>();
        private static byte[,] _mirrorGrid;
        private static int _maskDepth;
        internal static bool GridMirrorReady, NetworkMirrorReady;
        private delegate bool ResolveId(byte index, out string id);
        private delegate bool ResolveIndex(string id, out byte index);
        private static ResolveId _cclId;
        private static ResolveIndex _cclIndex;
        private static bool _bound;

        internal static int StockMaximum => TileRuntime.NativeTileCount == 43 ? 7 : 6;

        private static void Bind()
        {
            if (_bound || CclContentBackend.ApiAssembly == null) return;
            _bound = true;
            var type = CclContentBackend.ApiAssembly.GetType("CUCoreLib.Registries.LiquidTileRegistry");
            if (type == null) return;
            var id = AccessTools.Method(type, "TryGetTileId", new[] { typeof(byte), typeof(string).MakeByRefType() });
            var index = AccessTools.Method(type, "TryGetWorldByte", new[] { typeof(string), typeof(byte).MakeByRefType() });
            _cclId = id == null ? null : (ResolveId)id.CreateDelegate(typeof(ResolveId));
            _cclIndex = index == null ? null : (ResolveIndex)index.CreateDelegate(typeof(ResolveIndex));
        }

        internal static bool TryGetId(byte index, out string id)
        {
            id = null;
            if (index == 0) return false;
            if (index <= StockMaximum)
            {
                id = StockIds[index];
                return true;
            }
            Bind();
            if (_cclId != null && _cclId(index, out string custom))
            {
                id = CclPrefix + custom;
                return true;
            }
            if (!PoolIds.TryGetValue(index, out string pool) || !WorldLiquidRuntime.TryGetDefinition(pool, out _)) return false;
            id = pool;
            return true;
        }

        internal static bool TryGetIndex(string id, out byte index)
        {
            index = 0;
            if (string.IsNullOrWhiteSpace(id)) return false;
            for (byte candidate = 1; candidate <= StockMaximum; candidate++)
            {
                if (!string.Equals(StockIds[candidate], id, StringComparison.OrdinalIgnoreCase)) continue;
                index = candidate;
                return true;
            }
            Bind();
            string foreignId = id.StartsWith(CclPrefix, StringComparison.OrdinalIgnoreCase) ? id.Substring(CclPrefix.Length) : id;
            if (_cclIndex != null && _cclIndex(foreignId, out byte custom) && custom > StockMaximum)
            {
                index = custom;
                return true;
            }
            return WorldLiquidRuntime.TryGetDefinition(id, out _) && TryGetPoolIndex(id, out index);
        }

        internal static bool TryGetPoolIndex(string id, out byte index)
        {
            Bind();
            bool reassign = false;
            if (PoolIndices.TryGetValue(id, out index))
            {
                if (_cclId == null || !_cclId(index, out _))
                {
                    PublishFillId(id, index);
                    return true;
                }
                reassign = true;
                ForgetPool(id);
            }
            for (int value = byte.MaxValue; value > StockMaximum; value--)
            {
                byte candidate = (byte)value;
                if (PoolIds.ContainsKey(candidate) || FluidManager.WorldFluidToLiquidID.ContainsKey(candidate) ||
                    (_cclId != null && _cclId(candidate, out _))) continue;
                PoolIds.Add(candidate, id);
                PoolIndices.Add(id, candidate);
                index = candidate;
                PublishFillId(id, index);
                if (reassign) WorldLiquidRuntime.RemapNativeCells(id, index);
                return true;
            }
            index = 0;
            return false;
        }

        internal static void ForgetPool(string id)
        {
            if (!PoolIndices.TryGetValue(id, out byte index)) return;
            foreach (var entry in Mirrors.Where(entry => entry.Value == index).ToArray()) ClearMirror(entry.Key);
            if (FillIds.TryGetValue(index, out var published))
            {
                if ((_cclId == null || !_cclId(index, out _)) &&
                    FluidManager.WorldFluidToLiquidID.TryGetValue(index, out var current) && current == published)
                    FluidManager.WorldFluidToLiquidID.Remove(index);
                FillIds.Remove(index);
            }
            PoolIds.Remove(index);
            PoolIndices.Remove(id);
        }

        private static void PublishFillId(string id, byte index)
        {
            if (WorldLiquidRuntime.TryGetDefinition(id, out var pool) && pool.Options.Fill)
            {
                string liquid = pool.Options.FillLiquidId ?? pool.LiquidId;
                if (!FluidManager.WorldFluidToLiquidID.TryGetValue(index, out string current) || current != liquid)
                    FluidManager.WorldFluidToLiquidID[index] = liquid;
                FillIds[index] = liquid;
            }
        }

        internal static void MirrorPool(Vector2Int cell, string id)
        {
            if (id != null && WorldLiquidRuntime.TryGetDefinition(id, out _) && TryGetPoolIndex(id, out byte index))
                MirrorPool(cell, index);
            else ClearMirror(cell);
        }

        internal static void MirrorPool(Vector2Int cell, byte index)
        {
            if (!GridMirrorReady || (TogetherSession.IsRunning && !NetworkMirrorReady)) return;
            var grid = FluidManager.main?.fluid;
            if (grid == null || !Inside(grid, cell)) return;
            if (!ReferenceEquals(_mirrorGrid, grid))
            {
                ClearMirrors();
                _mirrorGrid = grid;
            }
            Mirrors[cell] = index;
            if (_maskDepth == 0) grid[cell.x, cell.y] = index;
        }

        private static bool Inside(byte[,] grid, Vector2Int cell) =>
            cell.x >= 0 && cell.x < grid.GetLength(0) && cell.y >= 0 && cell.y < grid.GetLength(1);

        private static void ClearMirror(Vector2Int cell)
        {
            if (!Mirrors.TryGetValue(cell, out byte index)) return;
            if (_mirrorGrid[cell.x, cell.y] == index) _mirrorGrid[cell.x, cell.y] = 0;
            Mirrors.Remove(cell);
        }

        internal static void ClearMirrors()
        {
            foreach (var entry in Mirrors)
                if (_mirrorGrid[entry.Key.x, entry.Key.y] == entry.Value)
                    _mirrorGrid[entry.Key.x, entry.Key.y] = 0;
            Mirrors.Clear();
            _mirrorGrid = null;
        }

        internal static void HideMirrors()
        {
            if (++_maskDepth != 1) return;
            foreach (var entry in Mirrors)
                if (_mirrorGrid[entry.Key.x, entry.Key.y] == entry.Value)
                    _mirrorGrid[entry.Key.x, entry.Key.y] = 0;
        }

        internal static void ShowMirrors()
        {
            if (--_maskDepth == 0) RestoreMirrors();
        }

        internal static void RestoreMirrors()
        {
            if (_maskDepth != 0 || !ReferenceEquals(_mirrorGrid, FluidManager.main?.fluid)) return;
            foreach (var entry in Mirrors)
                if (_mirrorGrid[entry.Key.x, entry.Key.y] == 0)
                    _mirrorGrid[entry.Key.x, entry.Key.y] = entry.Value;
        }

        internal static byte ReadUnderlying(byte[,] grid, Vector2Int cell)
        {
            byte value = grid[cell.x, cell.y];
            return ReferenceEquals(_mirrorGrid, grid) && Mirrors.TryGetValue(cell, out byte mirror) && mirror == value
                ? (byte)0 : value;
        }

        internal static bool MatchesPool(byte index, string id) =>
            PoolIds.TryGetValue(index, out string current) && current == id;

        internal static byte ReadSimulationCell(byte[,] grid, int x, int y)
        {
            byte value = grid[x, y];
            return value != 0 && ReferenceEquals(_mirrorGrid, grid) && value > StockMaximum &&
                Mirrors.TryGetValue(new Vector2Int(x, y), out byte mirror) && mirror == value &&
                PoolIds.TryGetValue(value, out string id) && !WorldLiquidRuntime.CanFlow(id) ? (byte)0 : value;
        }

        internal static bool TryGetPool(byte index, out WorldLiquidDefinition pool)
        {
            pool = null;
            return PoolIds.TryGetValue(index, out var id) && (_cclId == null || !_cclId(index, out _)) &&
                WorldLiquidRuntime.TryGetDefinition(id, out pool);
        }

        internal static bool TryGetFillId(byte index, out string id)
        {
            id = null;
            if (TryGetPool(index, out var pool))
            {
                if (!pool.Options.Fill) return false;
                id = pool.Options.FillLiquidId ?? pool.LiquidId;
                return true;
            }
            return index != 0 && FluidManager.WorldFluidToLiquidID.TryGetValue(index, out id) && !string.IsNullOrEmpty(id);
        }

        internal static bool TryReadWithPool(Vector2Int cell, out byte index)
        {
            if (!TryRead(cell, out index)) return false;
            if (WorldLiquidRuntime.TryGetAt(cell, out var state))
                return TryGetPoolIndex(state.Definition.Id, out index);
            return true;
        }

        internal static bool TryRead(Vector2Int cell, out byte index)
        {
            index = 0;
            var fluid = FluidManager.main?.fluid;
            if (!TileRuntime.Ready || fluid == null || cell.x < 0 || cell.y < 0 ||
                cell.x >= fluid.GetLength(0) || cell.y >= fluid.GetLength(1)) return false;
            index = ReadUnderlying(fluid, cell);
            return true;
        }

        internal static bool TryWrite(Vector2Int cell, byte index, out string error)
        {
            error = null;
            var world = WorldGeneration.world;
            if (!TileRuntime.IsAuthority) error = "The Together host edits native fluid blocks.";
            else if (!TryRead(cell, out _)) error = "Choose a cell in a loaded layer.";
            else if (cell.x < 1 || cell.y < 1 || cell.x >= world.width - 1 || cell.y >= world.height - 1)
                error = "Choose an interior cell.";
            else if (TryGetPool(index, out var pool))
                return pool.TryPlace(cell, out error);
            else if (index != 0 && !TryGetId(index, out _)) error = "Choose zero or a known native fluid block index.";
            else if (index != 0 && (world.GetBlock(cell) != 0 || WorldLiquidRuntime.ContainsCell(cell)))
                error = "The cell has terrain or a registered SLA pool.";
            if (error != null) return false;
            if (index == 0 && WorldLiquidRuntime.TryGetAt(cell, out var state))
                return state.Definition.TryRemove(cell);
            Write(cell, index);
            return true;
        }

        internal static void Write(Vector2Int cell, byte index)
        {
            FluidManager.main.fluid[cell.x, cell.y] = index;
            if (index == 0) Moving.Remove(cell);
            else Moving.Add(cell);
            Edited.Add(cell);
        }

        internal static (byte Index, bool Edited, bool Moving) GetStructureCell(Vector2Int cell) =>
            (ReadUnderlying(FluidManager.main.fluid, cell), Edited.Contains(cell), Moving.Contains(cell));

        internal static void RestoreStructureCell(Vector2Int cell, (byte Index, bool Edited, bool Moving) prior)
        {
            FluidManager.main.fluid[cell.x, cell.y] = prior.Index;
            if (!prior.Edited) Edited.Remove(cell);
            if (prior.Moving) Moving.Add(cell);
            else Moving.Remove(cell);
        }

        internal static void OnSwap(FluidManager manager, Vector2Int one, Vector2Int two)
        {
            if ((Moving.Count == 0 && Mirrors.Count == 0) || manager != FluidManager.main ||
                !TileRuntime.Ready || !TileRuntime.IsAuthority || one == two) return;
            bool fromOne = Moving.Remove(one);
            bool fromTwo = Moving.Remove(two);
            if (Mirrors.ContainsKey(one) || Mirrors.ContainsKey(two))
                WorldLiquidRuntime.FollowFluidSwap(one, two, manager.fluid[one.x, one.y], manager.fluid[two.x, two.y]);
            if (fromOne && manager.fluid[two.x, two.y] != 0) Moving.Add(two);
            if (fromTwo && manager.fluid[one.x, one.y] != 0) Moving.Add(one);
        }

        internal static void Reset()
        {
            Edited.Clear();
            Moving.Clear();
        }

        internal static JArray Capture()
        {
            var rows = new JArray();
            foreach (var cell in Edited.Union(Moving).OrderBy(cell => cell.x).ThenBy(cell => cell.y))
            {
                bool edited = Edited.Contains(cell);
                if (!TryRead(cell, out byte index) || index == 0 && !edited) continue;
                JArray row;
                if (index <= StockMaximum) row = new JArray(cell.x, cell.y, index);
                else if (TryGetId(index, out var id)) row = new JArray(cell.x, cell.y, id);
                else continue;
                if (!edited) row.Add(false);
                rows.Add(row);
            }
            return rows;
        }

        internal static void Restore(JArray rows)
        {
            if (rows == null) return;
            foreach (var value in rows)
            {
                if (!(value is JArray row) || row.Count < 3 || row.Count > 4 ||
                    !WorldLiquidRuntime.TryPosition(row, 0, out var cell)) continue;
                bool edited = row.Count == 3;
                if (!edited && (row[3].Type != JTokenType.Boolean || (bool)row[3])) continue;
                byte index;
                if (WorldLiquidRuntime.Integer(row[2], out long native) && native >= 0 && native <= StockMaximum)
                    index = (byte)native;
                else if (row[2].Type != JTokenType.String || !TryGetIndex((string)row[2], out index)) continue;
                if (TryWrite(cell, index, out _) && !edited) Edited.Remove(cell);
            }
        }
    }
}
