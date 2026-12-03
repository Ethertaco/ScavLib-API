using System;
using System.Collections.Generic;
using UnityEngine;

namespace ScavLib.item
{
    /// <summary>A mod-defined item's data, template, sprites, and behavior.</summary>
    /// <remarks><see cref="CustomItemBuilder"/> applies overrides to a copy of the selected template's item data.</remarks>
    public sealed class CustomItem
    {
        public string Id { get; }
        public string Owner { get; }
        public ItemInfo Info { get; }
        public Sprite Sprite { get; }
        public string TemplateId { get; }
        public Sprite LiquidFillSprite { get; }
        public Action<GameObject> OnSpawn { get; }

        internal ItemContainerSettings ContainerSettings { get; }
        internal AdvancedItemSettings Advanced { get; }
        internal NativeItemArt Art { get; }
        internal IReadOnlyDictionary<string, string> InstanceDefaults { get; }
        internal bool? MetamorphicDrop { get; }
        internal ItemUseEffect[] UseEffects { get; }
        internal ItemUseEffect[] LimbUseEffects { get; }
        internal IReadOnlyList<Type> SpawnComponents { get; }
        public IReadOnlyDictionary<string, string> DisplayNames { get; }
        public IReadOnlyDictionary<string, string> Descriptions { get; }

        internal CustomItem(
            string id, string owner, ItemInfo info, Sprite sprite,
            string templateId, Sprite liquidFillSprite,
            Action<GameObject> onSpawn,
            Dictionary<string, string> displayNames,
            Dictionary<string, string> descriptions,
            ItemContainerSettings containerSettings = null,
            Type[] spawnComponents = null, AdvancedItemSettings advanced = null, NativeItemArt itemArt = null,
            IReadOnlyDictionary<string, string> instanceDefaults = null, bool? metamorphicDrop = null,
            ItemUseEffect[] useEffects = null, ItemUseEffect[] limbUseEffects = null)
        {
            Id = id;
            Owner = owner;
            Info = info;
            Sprite = sprite;
            TemplateId = templateId;
            LiquidFillSprite = liquidFillSprite;
            OnSpawn = onSpawn;
            ContainerSettings = containerSettings;
            Advanced = advanced;
            Art = itemArt;
            InstanceDefaults = instanceDefaults;
            MetamorphicDrop = metamorphicDrop;
            UseEffects = useEffects;
            LimbUseEffects = limbUseEffects;
            SpawnComponents = spawnComponents ?? Array.Empty<Type>();
            DisplayNames = displayNames ?? new Dictionary<string, string>();
            Descriptions = descriptions ?? new Dictionary<string, string>();
        }

        internal void RunSpawnHook(GameObject instance)
        {
            try { OnSpawn?.Invoke(instance); }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogError($"[CustomItem] OnSpawn hook threw for '{Id}': {ex}");
            }
        }

        public override string ToString()
            => $"{Id} (owner: {Owner ?? "<none>"}, template: {TemplateId})";
    }
}
