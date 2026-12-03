using System;
using System.Collections.Generic;
using ScavLib.world;
using TrapLib.Utilities;
using UnityEngine;

namespace TrapLib;

/// <summary>Registers custom trap prefabs and places their instances in the game world.</summary>
public static class TrapRegistry
{
    /// <summary>All registered traps, keyed by their TrapConfig.Id.</summary>
    internal static readonly Dictionary<string, (TrapConfig config, Type type)> Entries
        = new Dictionary<string, (TrapConfig, Type)>();

    /// <summary>Prefab templates (one per registered type), keyed by trap config ID.</summary>
    internal static readonly Dictionary<string, GameObject> Prefabs
        = new Dictionary<string, GameObject>();

    /// <summary>
    /// Register a trap so it is automatically distributed during world generation.
    /// The type <typeparamref name="T"/> must derive from <see cref="TrapBase"/>.
    /// </summary>
    public static void Register<T>(TrapConfig config) where T : TrapBase
    {
        if (string.IsNullOrEmpty(config.Id))
            throw new ArgumentException("TrapConfig.Id must not be null or empty.");

        if (Entries.ContainsKey(config.Id))
            throw new InvalidOperationException($"Trap '{config.Id}' is already registered.");

        Entries[config.Id] = (config, typeof(T));
        TrapLibPlugin.Log?.LogInfo($"Registered trap: {config.Id} ({typeof(T).Name})");
    }

    /// <summary>Registers a floor-mounted contact trap that uses SLA for placement, state, and synchronization.</summary>
    /// <remarks>Uses the existing contact callback, sprites, sensor dimensions, and cooldown from the configuration.</remarks>
    public static bool RegisterPlaceableContact(string owner, ContactTrapConfig config,
        out PlaceableObjectDefinition definition, out string error)
    {
        var builder = CreatePlaceableContact(owner, config);
        bool registered = builder.Register(out definition);
        error = builder.RegistrationResult.Error;
        return registered;
    }

    /// <summary>Prepares a contact trap builder for ContentPreflight and later registration.</summary>
    public static PlaceableObjectBuilder CreatePlaceableContact(string owner, ContactTrapConfig config)
    {
        if (config == null) throw new ArgumentNullException(nameof(config));
        var effect = config.OnContact;
        Func<Limb, bool> contact = effect == null ? null : limb => effect(limb, config);
        return PlaceableObjectBuilder.CreateContactTrap(config.Id, owner)
            .Display(config.FullName, config.Sprite)
            .ContactArea(config.ColliderSize)
            .ConfigureContact(contact, config.Cooldown, config.ContactSprite);
    }

    /// <summary>Prepares a timed trap for preflight, placement, save data and Together replication.</summary>
    public static PlaceableObjectBuilder CreatePlaceableTimed(string owner, TimedTrapConfig config)
    {
        if (config == null) throw new ArgumentNullException(nameof(config));
        return PlaceableObjectBuilder.Create(config.Id, owner)
            .Display(config.Name, config.Sprite)
            .OnSurfaces(config.Surfaces)
            .ContactArea(config.ContactArea)
            .ConfigureTrap(new PlaceableTrap(config.Triggers, config.DelaySeconds, config.Rearm,
                config.RecoverySeconds, config.DisarmOnUse, config.UsePrompt, config.UseReach, config.ArmedSprite,
                config.RecoverySprite, config.ContactFilter, config.OnArmed, config.OnElapsed, config.OnDisarmed));
    }

    public static bool RegisterPlaceableTimed(string owner, TimedTrapConfig config,
        out PlaceableObjectDefinition definition, out string error)
    {
        var builder = CreatePlaceableTimed(owner, config);
        bool registered = builder.Register(out definition);
        error = builder.RegistrationResult.Error;
        return registered;
    }

    /// <summary>Adapts the legacy display, durability, fuse and native game effect to a persisted placeable trap.</summary>
    /// <remarks>Use the returned builder to customize mounting or collision. Use TimedTrapConfig for custom placeable callbacks.</remarks>
    public static PlaceableObjectBuilder CreatePlaceableExplosive(string owner, ExplosiveTrapConfig config,
        PlaceableTrapTrigger triggers = PlaceableTrapTrigger.Contact)
    {
        if (config == null) throw new ArgumentNullException(nameof(config));
        if (config.ExplosionParams != null &&
            (!PlaceableRuntime.IsFinite(config.ExplosionRange) || config.ExplosionRange <= 0f))
            throw new ArgumentOutOfRangeException(nameof(config), "ExplosionRange must be finite and positive.");

        var effect = config.ExplosionParams == null ? null :
            TrapExplosion.Copy(config.ExplosionParams, default, config.ExplosionRange);
        var burst = config.OnBurst;
        var sound = config.FuseSound;
        return CreatePlaceableTimed(owner, new TimedTrapConfig
        {
            Id = config.Id,
            Name = config.FullName,
            Sprite = config.Sprite,
            ArmedSprite = config.PressedSprite,
            Triggers = triggers,
            DelaySeconds = config.FuseTime,
            ContactArea = config.ColliderSize,
            OnArmed = string.IsNullOrEmpty(sound) || config.FuseTime == 0f ? null :
                (instance, _) => Sound.Play(sound, instance.transform.position),
            OnElapsed = effect == null && burst == null ? null : instance =>
            {
                Vector3 center = instance.transform.position;
                if (effect != null)
                {
                    var collider = instance.GetComponent<BoxCollider2D>();
                    if (collider != null) collider.enabled = false;
                    WorldGeneration.CreateExplosion(TrapExplosion.Copy(effect, center + (Vector3)instance.SurfaceNormal, effect.range));
                }
                burst?.Invoke(center, config);
            }
        }).WithDurability(config.Health);
    }

    public static bool RegisterPlaceableExplosive(string owner, ExplosiveTrapConfig config,
        out PlaceableObjectDefinition definition, out string error, PlaceableTrapTrigger triggers = PlaceableTrapTrigger.Contact)
    {
        var builder = CreatePlaceableExplosive(owner, config, triggers);
        bool registered = builder.Register(out definition);
        error = builder.RegistrationResult.Error;
        return registered;
    }

    /// <summary>
    /// Look up the <see cref="TrapConfig"/> for a given trap type. Returns null if not registered.
    /// Used by traps to recover Config after Unity Instantiate drops plain-C# references.
    /// </summary>
    public static TrapConfig GetConfig(Type type)
    {
        foreach (var entry in Entries.Values)
            if (entry.type == type) return entry.config;
        return null;
    }

    /// <summary>
    /// Spawn a registered trap at a given world position. Returns the <see cref="TrapBase"/>
    /// component, or null if the id is not registered or instantiation fails.
    /// World generation must be complete for proper placement (Place() needs the world).
    /// </summary>
    public static TrapBase Spawn(string id, Vector3 position)
    {
        if (!Entries.TryGetValue(id, out var entry))
        {
            TrapLibPlugin.Log?.LogWarning($"TrapRegistry.Spawn: '{id}' is not registered.");
            return null;
        }

        var prefab = GetOrCreatePrefab(entry.type, entry.config);
        if (prefab == null) return null;

        var go = UnityEngine.Object.Instantiate(prefab, position, Quaternion.identity);
        go.transform.position = position; // re-assert after Awake/Place snap-to-surface
        return go.GetComponent<TrapBase>();
    }

    internal static GameObject GetOrCreatePrefab(Type type, TrapConfig config)
    {
        // Use config ID as key to avoid conflicts between different namespaces with same class name
        var key = config.Id;
        if (Prefabs.TryGetValue(key, out var existing))
            return existing;

        var go = new GameObject(type.Name);
        UnityEngine.Object.DontDestroyOnLoad(go);
        go.AddComponent(type);

        // Strip render/collision/physics from the template
        foreach (var sr in go.GetComponentsInChildren<SpriteRenderer>()) UnityEngine.Object.DestroyImmediate(sr);
        foreach (var c  in go.GetComponentsInChildren<Collider2D>())     UnityEngine.Object.DestroyImmediate(c);
        var rb  = go.GetComponent<Rigidbody2D>();    if (rb)  UnityEngine.Object.DestroyImmediate(rb);
        var be  = go.GetComponent<BuildingEntity>(); if (be)  UnityEngine.Object.DestroyImmediate(be);

        var trap = go.GetComponent<TrapBase>();
        if (trap != null) trap.Config = config;

        Prefabs[key] = go;
        return go;
    }
}
