using System.Collections.Generic;
using UnityEngine;

namespace ScavLib.world
{
    internal static class BuildingGenerationRuntime
    {
        internal static void Generate(WorldGeneration world, PlaceableObjectDefinition definition, BuildingGeneration rule)
        {
            int seed = world.biomeDepth;
            foreach (char ch in definition.Id) seed = unchecked(seed * 31 + ch);
            var random = new System.Random(seed);
            int width = (int)world.width;
            int height = (int)world.height;
            if (rule.CraterRadius is int radius)
            {
                DropPods(world, definition, rule.LayerCount.Value, radius, random);
                return;
            }
            if (rule.LayerCount is int count)
            {
                Fill(definition, rule.Faces, new RectInt(0, 0, width, height), count, random);
                return;
            }

            int size = WorldGeneration.CHUNKSIZE;
            for (int y = 0; y < height; y += size)
            for (int x = 0; x < width; x += size)
            {
                var chunk = new RectInt(x, y, Mathf.Min(size, width - x), Mathf.Min(size, height - y));
                double min = rule.Min.Value;
                double density = System.Math.Min(chunk.width * chunk.height * PlaceableRuntime.Faces.Count,
                    min + (rule.Max.Value - min) * random.NextDouble());
                int amount = (int)density;
                if (random.NextDouble() < density - amount) amount++;
                if (amount > 0) Fill(definition, rule.Faces, chunk, amount, random);
            }
        }

        private static void Fill(PlaceableObjectDefinition definition, PlaceableSurface faces, RectInt area, int count,
            System.Random random)
        {
            int length = area.width * area.height;
            if (length <= 0) return;
            int index = random.Next(length);
            int stride = random.Next(1, length + 1);
            // A coprime stride visits every cell without allocating or shuffling a world-sized array.
            while (Gcd(stride, length) != 1) stride--;
            var order = PlaceableRuntime.Faces;
            int firstFace = random.Next(order.Count);
            for (int visited = 0; visited < length; visited++)
            {
                var anchor = new Vector2Int(area.x + index % area.width, area.y + index / area.width);
                for (int i = 0; i < order.Count; i++)
                {
                    var face = order[(firstFace + i) % order.Count];
                    bool flip = (faces & face) != 0 && definition.Building.RandomVerticalFlip && random.Next(2) == 0;
                    if ((faces & face) != 0 && PlaceableRuntime.TryMountGenerated(definition, anchor, face, flip) && --count == 0)
                        return;
                }
                index = (index + stride) % length;
            }
        }

        private static void DropPods(WorldGeneration world, PlaceableObjectDefinition definition, int count, int radius, System.Random random)
        {
            int margin = radius + 2;
            int width = (int)world.width, height = (int)world.height;
            if (width <= 2 * margin || height <= 2 * margin) return;
            long attempts = 48L * count;
            for (long attempt = 0; attempt < attempts && count > 0; attempt++)
            {
                var impact = new Vector2Int(random.Next(margin, width - margin), random.Next(margin, height - margin));
                // Find the exposed face below the pod's approach through empty cells.
                if (TileRuntime.IsSolid(world.GetBlock(impact))) continue;
                while (impact.y > margin && !TileRuntime.IsSolid(world.GetBlock(impact + Vector2Int.down))) impact.y--;
                if (impact.y <= margin) continue;
                var bounds = new RectInt(impact.x - radius, impact.y - radius, 2 * radius + 1, 2 * radius + 1);
                if (PlaceableRuntime.Intersects(bounds)) continue;
                var crater = new Dictionary<Vector2Int, ushort>();
                foreach (var cell in bounds.allPositionsWithin)
                    // Persist the entire void because the game can regenerate a different base tile here.
                    if ((cell - impact).sqrMagnitude <= radius * radius) crater.Add(cell, 0);
                var pose = new MountPlacement
                {
                    FreeStanding = true, ScaleX = 1f,
                    ScaleY = definition.Building.RandomVerticalFlip && random.Next(2) == 0 ? -1f : 1f,
                    Angle = random.Next(-20, 21)
                };
                if (PlaceableRuntime.TryDropPod(definition, impact, crater, pose)) count--;
            }
        }

        private static int Gcd(int a, int b)
        {
            while (b != 0)
            {
                int remainder = a % b;
                a = b;
                b = remainder;
            }
            return a;
        }
    }
}
