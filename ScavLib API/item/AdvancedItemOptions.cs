using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace ScavLib.item
{
    /// <summary>Configures a device's native battery holder when the item is first created.</summary>
    public sealed class DeviceBatteryOptions
    {
        public BatteryItem.BatteryPreset? Preset { get; set; }
        public bool? SpawnWithBattery { get; set; }
        /// <summary>An optional fraction of full charge between zero and one.</summary>
        public float? InitialCharge { get; set; }

        internal DeviceBatteryOptions Snapshot() => (DeviceBatteryOptions)MemberwiseClone();
    }

    /// <summary>State shared between the callbacks for a single native swing or trigger shot.</summary>
    public sealed class ItemAttackContext
    {
        public Body Body { get; }
        public Item Item { get; }
        public object State { get; set; }

        internal ItemAttackContext(Body body, Item item) { Body = body; Item = item; }
    }

    /// <summary>Overrides the native flashlight beam. Unset values inherit the stock flashlight.</summary>
    public sealed class FlashlightLightOptions
    {
        internal const float DefaultItemIntensity = .75f;
        internal const float DefaultItemRadius = 5f;
        internal const float FullAngle = 360f;

        /// <summary>Brightness when fully on. The original dim, flash and off states scale this value.</summary>
        public float? Intensity { get; set; }
        public Color? Color { get; set; }
        public float? InnerRadius { get; set; }
        public float? OuterRadius { get; set; }
        public float? InnerAngle { get; set; }
        public float? OuterAngle { get; set; }
        public float? Falloff { get; set; }
        public Vector2? Offset { get; set; }
        public float? Rotation { get; set; }

        internal FlashlightLightOptions Snapshot() => (FlashlightLightOptions)MemberwiseClone();

        internal static Light2D FindLight(GameObject instance) =>
            instance.transform.childCount == 0 ? null : instance.transform.GetChild(0).GetComponent<Light2D>();

        internal static Light2D FindItemLight(GameObject instance) =>
            instance.TryGetComponent<LightItem>(out var native) && native.light
                ? native.light : instance.GetComponentInChildren<Light2D>(true);

        internal IEnumerable<(string Path, string Message)> Validate(string template, GameObject prefab, bool attachItemLight)
        {
            string prefix = attachItemLight ? "itemLight" : "flashlight.light";
            var light = attachItemLight ? FindItemLight(prefab) :
                template == "flashlight" && prefab.GetComponent<BatteryItem>() && prefab.GetComponent<CustomItemBehaviour>()
                ? FindLight(prefab) : null;
            if ((!attachItemLight && !light) || (light && light.lightType != Light2D.LightType.Point))
            {
                yield return (prefix, "Choose a template compatible with a native point light.");
                yield break;
            }
            foreach (var (path, value, maximum) in new[]
            {
                ("intensity", Intensity, float.MaxValue), ("innerRadius", InnerRadius, float.MaxValue),
                ("outerRadius", OuterRadius, float.MaxValue), ("innerAngle", InnerAngle, 360f),
                ("outerAngle", OuterAngle, 360f), ("falloff", Falloff, 1f)
            })
                if (value is float configured && !InRange(configured, maximum))
                    yield return ($"{prefix}.{path}", $"Provide a finite value between zero and {maximum}.");
            if (Color is Color color && (!InRange(color.r, 1f) || !InRange(color.g, 1f) ||
                !InRange(color.b, 1f) || !InRange(color.a, 1f)))
                yield return (prefix + ".color", "Provide color channels between zero and one.");
            if (Offset is Vector2 offset && (!Finite(offset.x) || !Finite(offset.y)))
                yield return (prefix + ".offset", "Provide a finite local position.");
            if (Rotation is float rotation && !Finite(rotation))
                yield return (prefix + ".rotation", "Provide a finite rotation in degrees.");
            if ((InnerRadius ?? light?.pointLightInnerRadius ?? 0f) > (OuterRadius ?? light?.pointLightOuterRadius ?? DefaultItemRadius))
                yield return (prefix + ".outerRadius", "The outer radius must be at least the inner radius.");
            if ((InnerAngle ?? light?.pointLightInnerAngle ?? FullAngle) > (OuterAngle ?? light?.pointLightOuterAngle ?? FullAngle))
                yield return (prefix + ".outerAngle", "The outer angle must be at least the inner angle.");
        }

        private static bool InRange(float value, float max) => value >= 0f && value <= max;
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }

    /// <summary>Overrides a firearm template. Unset values inherit its original settings.</summary>
    public sealed class GunItemOptions
    {
        public GunScript.FiringMode? FiringMode { get; set; }
        public GunScript.FeedType? FeedType { get; set; }
        public int? MagazineCapacity { get; set; }
        public int? ProjectilesPerShot { get; set; }
        public float? StructureDamage { get; set; }
        public float? AnimalDamage { get; set; }
        public float? Recoil { get; set; }
        public float? Loudness { get; set; }
        public float? CycleTime { get; set; }
        public float? Spread { get; set; }
        /// <summary>Condition lost per shot as a fraction of full item condition.</summary>
        public float? ConditionPerShot { get; set; }
        public AudioClip FireSound { get; set; }
        public AudioClip RackSound { get; set; }
        public AudioClip UnrackSound { get; set; }
        public Sprite ReadyWithMagazine { get; set; }
        public Sprite RackedWithMagazine { get; set; }
        public Sprite ReadyWithoutMagazine { get; set; }
        public Sprite RackedWithoutMagazine { get; set; }
        public Vector2? BarrelPosition { get; set; }
        public Vector2? MuzzlePosition { get; set; }
        /// <summary>Return false to cancel a trigger shot before the game and Together process it.</summary>
        public Func<GunScript, Body, bool> BeforeShot { get; set; }
        /// <summary>Runs on the firing peer after the original shot. This callback is local to that peer.</summary>
        public Action<GunScript, Body> AfterShot { get; set; }
        public Func<GunScript, ItemAttackContext, bool> BeforeShotWithState { get; set; }
        public Action<GunScript, ItemAttackContext> AfterShotWithState { get; set; }

        internal bool HasShotCallbacks => BeforeShot != null || AfterShot != null || BeforeShotWithState != null || AfterShotWithState != null;

        internal GunItemOptions Snapshot() => (GunItemOptions)MemberwiseClone();
    }

    /// <summary>Effects of a full turn of the original bandage minigame.</summary>
    public sealed class BandageItemOptions
    {
        public float ConditionPerWrap { get; set; } = 1f / 12f;
        public float SkinHealing { get; set; } = 2.5f;
        public float MuscleHealing { get; set; }
        public float MuscleHealingSeconds { get; set; } = 20f;
        public float BleedSlowdown { get; set; } = 3.75f;
        public float PainRelief { get; set; } = 5f;
        public float BoneTimerReduction { get; set; } = 20f / 12f;
        public float DislocationTimerReduction { get; set; } = 20f / 12f;
        public Color MinigameColor { get; set; } = Color.white;
        public bool ShowWrap { get; set; } = true;
        public Sprite WrapSprite { get; set; }
        public Color WrapColor { get; set; } = Color.white;

        internal BandageItemOptions Snapshot() => (BandageItemOptions)MemberwiseClone();
    }

    /// <summary>Describes a tool swing performed through the native attack action.</summary>
    public sealed class ToolAttackOptions
    {
        public float Damage { get; set; } = 15f;
        public float StructureDamage { get; set; } = 25f;
        public float Reach { get; set; } = 4.75f;
        public float Recoil { get; set; } = 70f;
        public float Cooldown { get; set; } = .2f;
        public float CooldownMultiplier { get; set; } = 1f;
        public float Stamina { get; set; } = 1f;
        public float Volume { get; set; } = .5f;
        public float Rotation { get; set; } = 10f;
        public bool Piercing { get; set; }
        public bool PhysicalSwing { get; set; } = true;
        public bool Animate { get; set; } = true;
        public bool ExtraDamageToMetal { get; set; }
        public GameObject Effect { get; set; }
        public string[] Sounds { get; set; } = new[] { "BSSwing1", "BSSwing2", "BSSwing3", "BSSwing4" };
        public float ConditionPerHit { get; set; } = .00125f;
        public Func<Body, Item, AttackInfo, bool> BeforeAttack { get; set; }
        public Action<Body, Item, AttackInfo, bool> AfterAttack { get; set; }
        public Func<ItemAttackContext, AttackInfo, bool> BeforeAttackWithState { get; set; }
        public Action<ItemAttackContext, AttackInfo, bool> AfterAttackWithState { get; set; }

        internal ToolAttackOptions Snapshot()
        {
            var copy = (ToolAttackOptions)MemberwiseClone();
            copy.Sounds = Sounds == null ? null : (string[])Sounds.Clone();
            return copy;
        }
    }
}
