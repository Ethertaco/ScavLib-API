using System.Reflection;
using ScavLib.event_bus.events;
using ScavLib.mods;
using UnityEngine;

namespace TrapLib;

/// <summary>Distributes registered traps when <see cref="LayerLoadedEvent"/> reports a playable layer.</summary>
internal sealed class TrapDistributor : ModLifecycleBase
{
    // Include inherited static members when reading or resetting each trap type's spawn counter.
    private const BindingFlags MemberFlags =
        BindingFlags.Static | BindingFlags.NonPublic |
        BindingFlags.Public | BindingFlags.FlattenHierarchy;

    /// <summary>
    /// Distribute every registered trap into the layer that just became playable.
    ///
    /// <para>Reacquires the <see cref="WorldGeneration"/> MonoBehaviour via
    /// <c>FindObjectOfType</c> because <see cref="LayerLoadedEvent"/> intentionally
    /// carries only <c>BiomeDepth</c>/<c>IsFirstLoad</c>, while
    /// <c>biomeDepth</c>/<c>totalTrapRarity</c>/<c>DistributeEntities</c> are all
    /// instance members. <c>WorldGeneration.world</c> is the grid object, not this
    /// MonoBehaviour, so it cannot stand in.</para>
    /// </summary>
    public override void OnLayerLoaded(LayerLoadedEvent e)
    {
        var wg = Object.FindObjectOfType<WorldGeneration>();
        if (wg == null || !wg.worldExists) return;

        TrapLibPlugin.Log?.LogInfo(
            $"[TrapDistributor] Layer ready (depth={wg.biomeDepth}, " +
            $"trapRarity={wg.totalTrapRarity}, firstLoad={e.IsFirstLoad}). Distributing traps.");

        foreach (var kv in TrapRegistry.Entries)
        {
            var config = kv.Value.config;
            var type   = kv.Value.type;

            if (wg.biomeDepth < config.MinBiomeDepth) continue;
            if (config.MaxBiomeDepth > 0 && wg.biomeDepth > config.MaxBiomeDepth) continue;

            float min = config.SpawnRateMin * wg.totalTrapRarity;
            float max = config.SpawnRateMax * wg.totalTrapRarity;

            var prefab = TrapRegistry.GetOrCreatePrefab(type, config);
            if (prefab == null) continue;

            type.GetMethod("ResetSpawnCount", MemberFlags)?.Invoke(null, null);

            // Pass true for the native isTrap parameter so trap placement rules apply.
            wg.DistributeEntities(prefab, min, max, config.SpawnYOffset, 0f,
                config.SpawnYOffsetDeviation, config.SpawnInGround, false, null, true);

            var countField = type.GetField("SpawnCount", MemberFlags);
            int count = countField != null ? (int)countField.GetValue(null) : -1;
            TrapLibPlugin.Log?.LogInfo($"[TrapDistributor] {config.Id}: spawned={count}");
        }
    }

    /// <summary>Clears the session-wide trap cache and spawn counters on scene unload.</summary>
    public override void OnWorldDestroyed(WorldDestroyedEvent e)
    {
        TrapBase.TrapBuildings.Clear();
        TrapBase.ResetSpawnCount();
    }
}
