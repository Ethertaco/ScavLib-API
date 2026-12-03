using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Random = System.Random;

namespace ScavLib.world
{
    internal static partial class TileRuntime
    {
        private static readonly Vector2Int[] Directions = { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };

        private static void Generate(HashSet<Vector2Int> changed)
        {
            if (_world.width <= 4 || _world.height <= 4) return;
            foreach (var definition in Definitions.Values.OrderBy(value => value.Id, StringComparer.Ordinal))
            {
                int seed = _depth;
                foreach (char ch in definition.Id) seed = unchecked(seed * 31 + ch);
                var random = new Random(seed);
                foreach (var rule in definition.Generation)
                {
                    if (rule.Layers.Length != 0 && !rule.Layers.Contains(_depth)) continue;
                    int groups = rule.GroupsPerChunk is float density
                        ? (int)Math.Round(Math.Min(1024d, (double)_world.chunkWidth * _world.chunkHeight * density))
                        : rule.Groups;
                    for (int group = 0; group < groups; group++)
                    {
                        if (!TrySampleOrigin(rule, random, out var origin)) continue;
                        switch (rule.Pattern)
                        {
                            case WorldTilePattern.DenseVein: GrowCluster(definition, rule, origin, random, changed); break;
                            case WorldTilePattern.Stripe: DrawStripe(definition, rule, origin, random, changed); break;
                            // One step gives Scatter the same sequence as a one-cell legacy generation rule.
                            default: WalkVein(definition, rule, origin, random, changed); break;
                        }
                    }
                }
            }
        }

        private static bool TrySampleOrigin(TileGeneration rule, Random random, out Vector2Int origin)
        {
            for (int attempt = 0; attempt < 48; attempt++)
            {
                var candidate = new Vector2Int(random.Next(2, (int)_world.width - 2), random.Next(2, (int)_world.height - 2));
                if (!MatchesGeneration(candidate, rule)) continue;
                origin = candidate;
                return true;
            }
            origin = default;
            return false;
        }

        private static bool MatchesGeneration(Vector2Int cell, TileGeneration rule)
        {
            if (!InBounds(_world, cell) || _world.GetBlock(cell) != rule.Replace) return false;
            if (rule.Region == WorldTileRegion.Anywhere) return true;
            int marginX = (int)_world.width / 4, marginY = (int)_world.height / 4;
            bool inside = cell.x >= marginX && cell.x < _world.width - marginX &&
                cell.y >= marginY && cell.y < _world.height - marginY;
            return inside == (rule.Region == WorldTileRegion.Interior);
        }

        private static void WalkVein(WorldTileDefinition definition, TileGeneration rule, Vector2Int cell, Random random, HashSet<Vector2Int> changed)
        {
            for (int step = 0; step < rule.Cells; step++)
            {
                if (MatchesGeneration(cell, rule)) PlaceGenerated(definition, cell, changed);
                cell += Directions[random.Next(Directions.Length)];
            }
        }

        private static void GrowCluster(WorldTileDefinition definition, TileGeneration rule, Vector2Int origin, Random random, HashSet<Vector2Int> changed)
        {
            var frontier = new List<Vector2Int> { origin };
            var seen = new HashSet<Vector2Int> { origin };
            for (int count = 0; count < rule.Cells && frontier.Count != 0; count++)
            {
                int index = random.Next(frontier.Count);
                Vector2Int cell = frontier[index];
                frontier.RemoveAt(index);
                PlaceGenerated(definition, cell, changed);
                foreach (var direction in Directions)
                {
                    var next = cell + direction;
                    if (seen.Add(next) && MatchesGeneration(next, rule)) frontier.Add(next);
                }
            }
        }

        private static void DrawStripe(WorldTileDefinition definition, TileGeneration rule, Vector2Int origin, Random random, HashSet<Vector2Int> changed)
        {
            Vector2Int axis = Directions[random.Next(Directions.Length)];
            PlaceGenerated(definition, origin, changed);
            int remaining = rule.Cells - 1;
            foreach (var direction in new[] { axis, -axis })
            {
                for (var cell = origin + direction; remaining > 0 && MatchesGeneration(cell, rule); cell += direction)
                {
                    PlaceGenerated(definition, cell, changed);
                    remaining--;
                }
            }
        }

        private static void PlaceGenerated(WorldTileDefinition definition, Vector2Int cell, HashSet<Vector2Int> changed)
        {
            Place(definition, cell);
            changed.Add(ChunkOf(cell));
        }
    }
}
