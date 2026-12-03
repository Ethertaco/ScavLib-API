using System.Collections.Generic;
using UnityEngine;

namespace ScavLib.item
{
    /// <summary>
    /// Attached to a spawned custom item to carry per-instance data,
    /// REPLACING RshLib's "id$param" string-splitting scheme.
    ///
    /// RshLib encoded instance params inside the id string ("myitem$param") and
    /// then had to patch every game method that touches an id (Item.Stats,
    /// Body.GetWearable, Recipe getters, CorpseScript, SaveSystem, MP sync...)
    /// to split on '$'. That huge patch surface is exactly what made it conflict
    /// with other frameworks. By riding instance data on a MonoBehaviour, the id
    /// stays clean and the ONLY spawn-side patch we need is Utils.Create.
    /// </summary>
    public class CustomItemTag : MonoBehaviour
    {
        /// <summary>The registered custom item id this instance was spawned from.</summary>
        public string CustomItemId;

        /// <summary>Owning mod name, copied from the CustomItem at spawn time.</summary>
        public string Owner;

        internal ItemInfo RoomItemInfo;

        /// <summary>Free-form per-instance data bag for mods to read/write.</summary>
        public readonly Dictionary<string, object> InstanceData
            = new Dictionary<string, object>();

        public bool TryGet<T>(string key, out T value)
        {
            value = default;
            if (InstanceData.TryGetValue(key, out var raw) && raw is T t)
            {
                value = t;
                return true;
            }
            return false;
        }

        public void Set(string key, object value) => InstanceData[key] = value;
    }
}
