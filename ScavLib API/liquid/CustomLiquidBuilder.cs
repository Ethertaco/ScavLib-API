using System.Collections.Generic;
using System;
using System.Linq;
using ScavLib.compat.ccl;
using ScavLib.content;
using ScavLib.item;

namespace ScavLib.liquid
{
    /// <summary>
    /// Fluent builder for custom liquids. Terminal call Register(),
    /// matching ScavLib's existing builder/registry ergonomics.
    /// </summary>
    public class CustomLiquidBuilder
    {
        private static readonly List<CustomLiquidBuilder> _pending = new List<CustomLiquidBuilder>();
        private readonly string _id;
        private readonly string _owner;
        private LiquidType _type = new LiquidType();
        private Dictionary<string, string> _names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> _descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private bool _danger;
        private bool _includeInCans = true, _includeInBarrels = true;
        private LiquidType.OnHealthUse _onApplyToLimb;
        private LiquidType.OnHealthUse _onInject;
        private ItemUseEffect[] _drinkEffects, _healthEffects, _applyEffects, _injectEffects;

        /// <summary>The outcome of the most recent registration request.</summary>
        public ContentRegistrationResult RegistrationResult { get; private set; }

        private CustomLiquidBuilder(string id, string owner)
        {
            _id = id;
            _owner = owner;
            _type.localeName = id;
            _type.color = UnityEngine.Color.white;
            _type.valuePerLiter = 1f;
        }

        public static CustomLiquidBuilder Create(string id, string owner)
            => new CustomLiquidBuilder(id, owner);

        public CustomLiquidBuilder LocaleName(string name) => DisplayName(name);

        public CustomLiquidBuilder DisplayName(string english) { _names["EN"] = english; return this; }

        public CustomLiquidBuilder DisplayName(IReadOnlyDictionary<string, string> translations) => CopyText(_names, translations);

        public CustomLiquidBuilder Description(string english) { _descriptions["EN"] = english; return this; }

        public CustomLiquidBuilder Description(IReadOnlyDictionary<string, string> translations) => CopyText(_descriptions, translations);

        private CustomLiquidBuilder CopyText(Dictionary<string, string> target, IReadOnlyDictionary<string, string> translations)
        {
            if (translations == null) throw new ArgumentNullException(nameof(translations));
            foreach (var translation in translations) target[translation.Key] = translation.Value;
            return this;
        }

        // Renamed from Color(...) to Tint(...): a method named 'Color' taking a
        // 'Color' parameter is ambiguous with the UnityEngine.Color type (CS0119).
        public CustomLiquidBuilder Tint(UnityEngine.Color c) { _type.color = c; return this; }

        public CustomLiquidBuilder ValuePerLiter(float v) { _type.valuePerLiter = v; return this; }
        public CustomLiquidBuilder InjectionSickness(float s) { _type.injectionSickness = s; return this; }
        public CustomLiquidBuilder Injectable(bool b = true) { _type.injectable = b; return this; }
        public CustomLiquidBuilder HealthUsable(bool b = true) { _type.healthUsable = b; return this; }
        public CustomLiquidBuilder LocaleFromItem(bool b = true) { _type.localeFromItem = b; return this; }
        /// <summary>Marks the liquid in the game's local danger list.</summary>
        /// <remarks>The declaration is applied on each installation that registers this liquid.</remarks>
        public CustomLiquidBuilder MarkDangerous(bool b = true) { _danger = b; return this; }

        /// <summary>Allows this liquid in random canned food and mini-barrel contents. Enabled by default.</summary>
        /// <remarks>Explicit fills, transfers and recipes can always refer to this liquid.</remarks>
        public CustomLiquidBuilder IncludeInRandomSources(bool include = true) => IncludeInRandomCans(include).IncludeInMiniBarrels(include);

        /// <summary>Controls random canned food. The game's danger list still applies.</summary>
        public CustomLiquidBuilder IncludeInRandomCans(bool include = true) { _includeInCans = include; return this; }

        /// <summary>Controls random mini-barrel fills without changing explicit fills or recipes.</summary>
        public CustomLiquidBuilder IncludeInMiniBarrels(bool include = true) { _includeInBarrels = include; return this; }

        // Real delegate types from LiquidType.cs: OnDrink(float, Body) / OnHealthUse(float, Limb).
        public CustomLiquidBuilder OnDrink(LiquidType.OnDrink action)
        { _type.onDrink = action; _drinkEffects = null; return this; }
        /// <summary>Sets the fallback effect for topical use and injection when no route-specific effect is set.</summary>
        public CustomLiquidBuilder OnHealthUse(LiquidType.OnHealthUse action)
        { _type.onHealthUse = action; _healthEffects = null; return this; }

        /// <summary>Sets the topical effect for a liquid enabled by <see cref="HealthUsable"/>.</summary>
        public CustomLiquidBuilder OnApplyToLimb(LiquidType.OnHealthUse action)
        { _onApplyToLimb = action; _applyEffects = null; return this; }

        /// <summary>Sets the injection effect for a liquid enabled by <see cref="Injectable"/>.</summary>
        public CustomLiquidBuilder OnInject(LiquidType.OnHealthUse action)
        { _onInject = action; _injectEffects = null; return this; }

        /// <summary>Defines drinking effects that a room can share with peers missing this Mod.</summary>
        public CustomLiquidBuilder WithDrinkEffects(params ItemUseEffect[] effects)
        {
            _drinkEffects = ItemUseEffect.Validate(effects, limb: false, liquid: true);
            return this;
        }

        /// <summary>Defines the fallback treatment used by routes without their own effect.</summary>
        public CustomLiquidBuilder WithHealthUseEffects(params ItemUseEffect[] effects)
        {
            _healthEffects = ItemUseEffect.Validate(effects, limb: true, liquid: true);
            return HealthUsable();
        }

        /// <summary>Enables topical treatment with a shareable effect for the actual dose.</summary>
        public CustomLiquidBuilder WithApplyEffects(params ItemUseEffect[] effects)
        {
            _applyEffects = ItemUseEffect.Validate(effects, limb: true, liquid: true);
            return HealthUsable();
        }

        /// <summary>Enables injection with a shareable effect for the actual dose.</summary>
        public CustomLiquidBuilder WithInjectionEffects(params ItemUseEffect[] effects)
        {
            _injectEffects = ItemUseEffect.Validate(effects, limb: true, liquid: true);
            return Injectable();
        }

        public CustomLiquidBuilder Quality(string id, float amount = 1f)
        {
            if (_type.qualities == null) _type.qualities = new List<CraftingQuality>();
            _type.qualities.Add(new CraftingQuality(id, amount));
            return this;
        }

        internal ContentPreflightDefinition SnapshotForPreflight() => new ContentPreflightDefinition("liquid", _id, _owner)
        {
            Dangerous = _danger,
            Qualities = _type.qualities?.Select(x => x?.id).ToArray() ?? Array.Empty<string>()
        };

        internal CustomLiquidBuilder CopyForBatch()
        {
            var copy = (CustomLiquidBuilder)MemberwiseClone();
            copy.RegistrationResult = default;
            copy._type = new LiquidType
            {
                localeName = _type.localeName,
                color = _type.color,
                valuePerLiter = _type.valuePerLiter,
                onDrink = _type.onDrink,
                onHealthUse = _type.onHealthUse,
                healthUsable = _type.healthUsable,
                injectable = _type.injectable,
                localeFromItem = _type.localeFromItem,
                injectionSickness = _type.injectionSickness,
                qualities = _type.qualities?.Select(x => new CraftingQuality(x.id, x.amount)).ToList() ?? new List<CraftingQuality>()
            };
            copy._names = new Dictionary<string, string>(_names, _names.Comparer);
            copy._descriptions = new Dictionary<string, string>(_descriptions, _descriptions.Comparer);
            return copy;
        }

        public bool Register() => Register(out _);

        public bool Register(out string error)
        {
            if (ContentReloadTransaction.RegistrationBatch is ContentReloadBatch batch)
            {
                batch.Add(this);
                RegistrationResult = ContentRegistrationResult.Pending.ForContent("liquid", _id, batch.Owner);
                error = null;
                return true;
            }
            ContentReloadTransaction.RequirePublication();
            if (RegistrationResult.Status != ContentRegistrationStatus.Pending)
            {
                if (!ContentRegistrationResult.IsValidId(_id))
                    RegistrationResult = Failed("Liquid IDs must be non-empty and have no surrounding whitespace.", "id", "InvalidId");
                else if (string.IsNullOrWhiteSpace(_owner))
                    RegistrationResult = Failed(ContentRegistrationResult.MissingOwnerError, "owner", "MissingOwner");
                else if (CclContentBackend.UnavailableReason is string reason)
                    RegistrationResult = Failed(reason, "backend", "BackendUnavailable");
                else if (!CclContentBackend.Initialized || Liquids.Registry == null)
                {
                    _pending.Add(this);
                    RegistrationResult = ContentRegistrationResult.Pending.ForContent("liquid", _id, _owner);
                }
                else
                    Publish();
            }
            error = RegistrationResult.Error;
            return RegistrationResult.Accepted;
        }

        internal void ValidateReloadValues()
        {
            if (float.IsNaN(_type.valuePerLiter) || float.IsInfinity(_type.valuePerLiter) || _type.valuePerLiter < 0f)
                throw new InvalidOperationException($"liquid.{_id}.valuePerLiter: Use a finite nonnegative value.");
            if (float.IsNaN(_type.injectionSickness) || float.IsInfinity(_type.injectionSickness))
                throw new InvalidOperationException($"liquid.{_id}.injectionSickness: Use a finite value.");
            var color = _type.color;
            if (!(color.r >= 0 && color.r <= 1 && color.g >= 0 && color.g <= 1 &&
                color.b >= 0 && color.b <= 1 && color.a >= 0 && color.a <= 1))
                throw new InvalidOperationException($"liquid.{_id}.color: Use color channels between zero and one.");
        }

        private ContentRegistrationResult Failed(string reason, string path = "registration", string code = "RegistrationFailed") =>
            ContentRegistrationResult.Failed("liquid", _id, _owner, reason, path, code);

        private void Publish()
        {
            try
            {
                if (CclContentBackend.UnavailableReason is string reason)
                {
                    RegistrationResult = Failed(reason, "backend", "BackendUnavailable");
                    return;
                }
                string owner = ContentRegistrationResult.ResolveOwner(_owner);
                var profile = new LiquidUseProfile(_drinkEffects, _healthEffects, _applyEffects, _injectEffects);
                RegistrationResult = CustomLiquidRegistry.TryRegister(_id, _type, owner, _danger, _includeInCans, _includeInBarrels,
                    _onApplyToLimb, _onInject, _names, _descriptions, profile.HasEffects ? profile : null,
                    out var error, out var path, out var code)
                    ? ContentRegistrationResult.Registered.ForContent("liquid", _id, owner) : Failed(error, path, code);
            }
            catch (Exception ex)
            {
                RegistrationResult = Failed(ex.GetBaseException().Message);
            }
        }

        internal static void FlushPending()
        {
            if (_pending.Count == 0 || Liquids.Registry == null) return;
            var pending = _pending.ToArray();
            _pending.Clear();
            foreach (var builder in pending)
                builder.Publish();
        }
    }
}
