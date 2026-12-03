using System;
using System.Collections.Generic;
using ScavLib.compat.casmp;
using ScavLib.compat.ccl;
using ScavLib.content;
using ScavLib.i18n;

namespace ScavLib.liquid
{
    /// <summary>Registers mod liquids before the game initializes item contents.</summary>
    /// <remarks>
    /// Registrations after item setup update the native liquid registry immediately
    /// so inventory tooltips can resolve the new liquid ID.
    /// </remarks>
    public static class CustomLiquidRegistry
    {
        private static readonly Dictionary<string, (string id, string owner, bool danger, LiquidUseProfile effects, LiquidType roomType)> _entries
            = new Dictionary<string, (string, string, bool, LiquidUseProfile, LiquidType)>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> CanExclusions = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> BarrelExclusions = new HashSet<string>(StringComparer.Ordinal);

        internal static void CaptureReload(ContentReloadTransaction transaction)
        {
            transaction.Capture(_entries);
            transaction.Capture(CanExclusions);
            transaction.Capture(BarrelExclusions);
        }

        internal static bool TryRegister(string id, LiquidType type, string owner, bool danger, bool includeInCans, bool includeInBarrels,
            LiquidType.OnHealthUse onApplyToLimb, LiquidType.OnHealthUse onInject,
            IReadOnlyDictionary<string, string> names, IReadOnlyDictionary<string, string> descriptions, LiquidUseProfile profile,
            out string error, out string path, out string code)
        {
            error = null;
            path = "id";
            code = "IdConflict";
            bool known = _entries.TryGetValue(id, out var existing);
            if (known && !string.Equals(existing.owner, owner, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Liquid id '{id}' is already registered by '{existing.owner ?? "<unknown>"}'.";
                return false;
            }
            if (known && existing.id != id)
            {
                error = $"Use the original ID casing '{existing.id}'.";
                return false;
            }
            if (!known && Liquids.Registry.ContainsKey(id))
            {
                error = "The ID is already present in the game liquid registry.";
                return false;
            }

            var dangerList = Liquids.DangerList;
            if (danger && dangerList == null)
            {
                error = "The game liquid danger list is unavailable.";
                path = "danger";
                code = "MissingDangerList";
                return false;
            }

            onApplyToLimb = LiquidUseProfile.Treatment(owner, profile?.Apply) ?? onApplyToLimb;
            onInject = LiquidUseProfile.Treatment(owner, profile?.Inject) ?? onInject;
            if (!ContainerLiquidPatches.CanPublish(includeInCans, includeInBarrels, onApplyToLimb, onInject, out path))
            {
                code = "NativePatchUnavailable";
                error = $"The game patch required by '{path}' did not load.";
                return false;
            }

            names.TryGetValue("EN", out var defaultName);
            descriptions.TryGetValue("EN", out var defaultDescription);
            type.onDrink = profile?.DrinkHandler(owner) ?? type.onDrink;
            type.onHealthUse = LiquidUseProfile.Treatment(owner, profile?.Health) ?? type.onHealthUse;
            if (CclContentBackend.Selected)
            {
                if (!CclContentBackend.TryRegisterLiquid(id, type, owner, defaultName ?? id, defaultDescription,
                    includeInCans, includeInBarrels, danger, onApplyToLimb, onInject, out error))
                {
                    path = "backend";
                    code = "BackendRejected";
                    return false;
                }
            }
            else
            {
                // Native containers invoke these delegates even when no effect was supplied.
                if (type.onDrink == null) type.onDrink = delegate { };
                if (type.onHealthUse == null) type.onHealthUse = delegate { };
                ContainerLiquidPatches.SetMedicalEffects(type, onApplyToLimb, onInject);
                Liquids.Registry[id] = type;
            }

            if (danger && !dangerList.Contains(id))
                dangerList.Add(id);
            else if (!danger && existing.danger && (!CclContentBackend.Selected || includeInCans))
                dangerList?.Remove(id);

            _entries[id] = (id, owner, danger, profile, null);
            if (includeInCans) CanExclusions.Remove(id);
            else CanExclusions.Add(id);
            if (includeInBarrels) BarrelExclusions.Remove(id);
            else BarrelExclusions.Add(id);
            NativeTogetherContent.RefreshLobbyLiquids();
            LocaleManager.RegisterLiquid(owner, id, type.localeFromItem, names, descriptions, defaultName ?? id, defaultDescription ?? "");
            ScavLibPlugin.Log?.LogInfo($"[CustomLiquidRegistry] Registered liquid '{id}' (owner: {owner ?? "<none>"}).");
            return true;
        }

        public static bool Contains(string id)
            => !string.IsNullOrEmpty(id) && _entries.ContainsKey(id);

        /// <summary>Returns the owner of a liquid registered through SLA.</summary>
        public static string GetOwner(string id) => _entries.TryGetValue(id ?? "", out var entry) ? entry.owner : null;

        internal static void RetireReloadLiquid(string owner, string id)
        {
            if (!_entries.TryGetValue(id, out var entry) || !string.Equals(owner, entry.owner, StringComparison.OrdinalIgnoreCase)) return;
            Liquids.Registry.Remove(id);
            _entries.Remove(id);
            CanExclusions.Remove(id);
            BarrelExclusions.Remove(id);
            if (entry.danger) Liquids.DangerList?.Remove(id);
            LocaleManager.RetireReloadText(owner, "other", id);
            LocaleManager.RetireReloadText(owner, "other", id + "dsc");
            if (!item.CustomItemRegistry.Contains(id)) LocaleManager.RetireReloadText(owner, "items", id);
        }

        internal static void InstallRoom(string id, string owner, LiquidType type, bool danger)
        {
            Liquids.Registry.Add(id, type);
            _entries.Add(id, (id, owner, danger, null, type));
            CanExclusions.Add(id);
            BarrelExclusions.Add(id);
            if (danger && Liquids.DangerList != null && !Liquids.DangerList.Contains(id)) Liquids.DangerList.Add(id);
        }

        internal static void RemoveRoom(string id, LiquidType type, bool danger)
        {
            if (!_entries.TryGetValue(id, out var entry) || !ReferenceEquals(entry.roomType, type)) return;
            if (Liquids.Registry.TryGetValue(id, out var current) && ReferenceEquals(current, type))
            {
                Liquids.Registry.Remove(id);
                if (danger) Liquids.DangerList?.Remove(id);
            }
            _entries.Remove(id);
            CanExclusions.Remove(id);
            BarrelExclusions.Remove(id);
        }

        internal static KeyValuePair<string, LiquidType> PickCan(Dictionary<string, LiquidType> source) => PickRandom(source, CanExclusions);
        internal static KeyValuePair<string, LiquidType> PickBarrel(Dictionary<string, LiquidType> source) => PickRandom(source, BarrelExclusions);

        private static KeyValuePair<string, LiquidType> PickRandom(Dictionary<string, LiquidType> source, HashSet<string> exclusions)
        {
            if (exclusions.Count == 0) return source.PickRandom();

            // Select from the eligible IDs without changing the live registry or its order.
            var eligible = new List<KeyValuePair<string, LiquidType>>(source.Count);
            foreach (var entry in source)
            {
                if (!exclusions.Contains(entry.Key)) eligible.Add(entry);
            }
            return eligible.PickRandom();
        }

        internal static bool TryGetIdentity(string id,
            out (string id, string owner, bool danger, LiquidUseProfile effects, LiquidType roomType) identity) =>
            _entries.TryGetValue(id, out identity);
    }
}
