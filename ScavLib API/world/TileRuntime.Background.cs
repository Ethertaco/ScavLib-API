using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace ScavLib.world
{
    internal static partial class TileRuntime
    {
        private static Tilemap _background;
        private static readonly Dictionary<Tile, Tile> BackgroundTiles = new Dictionary<Tile, Tile>();

        internal static bool TryReadBackground(Vector2Int cell, out ushort index)
        {
            index = 0;
            if (!Ready || !Cells.TryGetValue(cell, out var row) || !row.Background.HasValue) return false;
            index = BackgroundIndex(row);
            return true;
        }

        private static ushort BackgroundIndex(TileCell row) => TryGetDefinition(row.BackgroundId, out var tile)
            ? tile.Index : row.Background.GetValueOrDefault();

        private static void PaintBackground(Vector2Int cell, TileCell row)
        {
            var position = new Vector3Int(cell.x, cell.y, 0);
            ushort index = BackgroundIndex(row);
            if (index == 0 || _world.tiles == null || index >= _world.tiles.Length || !(_world.tiles[index] is Tile source))
            {
                if (_background) _background.SetTile(position, null);
                return;
            }
            if (!_background)
            {
                var grid = new GameObject("SLA Structure Backgrounds", typeof(Grid));
                grid.transform.SetParent(_world.transform, false);
                grid.transform.position = _world.BlockToWorldPos(Vector2Int.zero) - Vector2.one * .5f;
                var map = new GameObject("Background", typeof(Tilemap), typeof(TilemapRenderer));
                map.transform.SetParent(grid.transform, false);
                var renderer = map.GetComponent<TilemapRenderer>();
                renderer.sortingOrder = -9900;
                renderer.sharedMaterial = _world.defaultMat;
                _background = map.GetComponent<Tilemap>();
                RefreshBackgroundColor(_world);
            }
            if (!BackgroundTiles.TryGetValue(source, out var tile))
            {
                tile = ScriptableObject.CreateInstance<Tile>();
                tile.sprite = source.sprite;
                tile.color = TryGetSlot(index, out var custom) ? custom.Tint : Color.white;
                tile.colliderType = Tile.ColliderType.None;
                BackgroundTiles.Add(source, tile);
            }
            _background.SetTile(position, tile);
        }

        internal static void RefreshBackgroundColor(WorldGeneration world)
        {
            if (_background && _world == world) _background.color = world.GetBackgroundColor();
        }

        private static void ForgetBackgroundTile(Tile source)
        {
            if (!BackgroundTiles.TryGetValue(source, out var tile)) return;
            BackgroundTiles.Remove(source);
            Object.Destroy(tile);
        }

        private static void ResetBackground()
        {
            if (_background) Object.Destroy(_background.transform.parent.gameObject);
            _background = null;
            foreach (var tile in BackgroundTiles.Values) Object.Destroy(tile);
            BackgroundTiles.Clear();
        }
    }
}
