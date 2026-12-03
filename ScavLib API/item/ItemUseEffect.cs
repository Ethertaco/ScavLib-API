using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using ScavLib.content;
using ScavLib.network;
using UnityEngine;

namespace ScavLib.item
{
    public enum ItemUseComparison { Below, AtMost, Equal, AtLeast, Above }
    public enum ItemUseMedicine { Painkillers, SleepingPills, Antidepressants }

    /// <summary>Asks the optional SLA source generator to translate this use callback into a room use effect.</summary>
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class CompileUseEffectAttribute : Attribute { }

    /// <summary>A comparison evaluated by the same use action on any installation.</summary>
    public readonly struct ItemUseCondition
    {
        private readonly ModBodyField? _field;
        private readonly ItemUseComparison _comparison;
        private readonly float _threshold;

        private ItemUseCondition(ModBodyField? field, ItemUseComparison comparison, float threshold)
        { _field = field; _comparison = comparison; _threshold = threshold; }

        public static ItemUseCondition Durability(ItemUseComparison comparison, float threshold) =>
            new ItemUseCondition(null, comparison, threshold);

        public static ItemUseCondition BodyField(ModBodyField field, ItemUseComparison comparison, float threshold) =>
            new ItemUseCondition(field, comparison, threshold);

        internal bool Valid(bool limb, bool liquid = false)
        {
            if (!Enum.IsDefined(typeof(ItemUseComparison), _comparison) || float.IsNaN(_threshold) || float.IsInfinity(_threshold))
                return false;
            if (!_field.HasValue) return !liquid && _threshold >= 0f && _threshold <= 1f;
            var field = ModBodyFields.Get(_field.Value);
            return field?.Member != null && (!field.IsLimb || limb);
        }

        internal bool Matches(Body body, Item item, Limb limb)
        {
            float value;
            if (_field.HasValue)
            {
                int index = ModBodyFields.Get(_field.Value).IsLimb ? Array.IndexOf(body.limbs, limb) : -1;
                if (!new ModBodyQuery(_field.Value, index).TryRead(body, out value)) return false;
            }
            else value = item.condition;
            switch (_comparison)
            {
                case ItemUseComparison.Below: return value < _threshold;
                case ItemUseComparison.AtMost: return value <= _threshold;
                case ItemUseComparison.Equal: return value == _threshold;
                case ItemUseComparison.AtLeast: return value >= _threshold;
                case ItemUseComparison.Above: return value > _threshold;
                default: return false;
            }
        }

        internal JArray Encode() => new JArray(_field.HasValue ? (int)_field.Value : -1, (int)_comparison, _threshold);

        internal static ItemUseCondition Decode(JToken token, string field, bool limb, bool liquid)
        {
            if (!(token is JArray row) || row.Count != 3 || !ModBodyChange.TryInt(row[0], out int target) ||
                !ModBodyChange.TryInt(row[1], out int comparison) || !ModBodyChange.TryNumber(row[2], out float threshold))
                throw RoomFields.Invalid(field);
            var condition = new ItemUseCondition(target == -1 ? (ModBodyField?)null : (ModBodyField)target,
                (ItemUseComparison)comparison, threshold);
            return condition.Valid(limb, liquid) ? condition : throw RoomFields.Invalid(field);
        }
    }

    /// <summary>A native item or liquid effect that can also be described in a Together room definition.</summary>
    public readonly struct ItemUseEffect
    {
        private enum Operation { Eat = 1, Drink, SpendCondition, ChangeField, Sequence, When, ChangeSprite, PlaySound, Medicine, PerVolume }
        private readonly Operation _operation;
        private readonly float _amount, _weight;
        private readonly ModBodyField _field;
        private readonly ModBodyMode _mode;
        private readonly ItemUseEffect[] _children;
        private readonly ItemUseCondition _condition;
        private readonly string _asset;
        private readonly ItemUseMedicine _medicine;

        private ItemUseEffect(Operation operation, float amount, float weight = 0f,
            ModBodyField field = default, ModBodyMode mode = default,
            ItemUseEffect[] children = null, ItemUseCondition condition = default, string asset = null,
            ItemUseMedicine medicine = default)
        {
            _operation = operation;
            _amount = amount;
            _weight = weight;
            _field = field;
            _mode = mode;
            _children = children;
            _condition = condition;
            _asset = asset;
            _medicine = medicine;
        }

        public static ItemUseEffect Eat(float satiety, float weightGain = 0f) =>
            new ItemUseEffect(Operation.Eat, satiety, weightGain);

        public static ItemUseEffect Drink(float hydration) => new ItemUseEffect(Operation.Drink, hydration);

        public static ItemUseEffect SpendCondition(float amount) => new ItemUseEffect(Operation.SpendCondition, amount);

        public static ItemUseEffect ChangeField(ModBodyField field, ModBodyMode mode, float amount) =>
            new ItemUseEffect(Operation.ChangeField, amount, field: field, mode: mode);

        /// <summary>Replaces the item's loose sprite and inventory icon with a sprite shared by the owning Mod.</summary>
        public static ItemUseEffect ChangeSprite(string imageKey) => new ItemUseEffect(Operation.ChangeSprite, 0f, asset: imageKey);

        /// <summary>Plays a stock sound from the game's Sounds resources at the actor's position.</summary>
        public static ItemUseEffect PlaySound(string sound, float volume = 1f, float pitch = 1f) =>
            new ItemUseEffect(Operation.PlaySound, volume, pitch, asset: sound);

        /// <summary>Applies a dose through the game's native medicine component.</summary>
        public static ItemUseEffect Medicine(ItemUseMedicine medicine, float amount) =>
            new ItemUseEffect(Operation.Medicine, amount, medicine: medicine);

        /// <summary>Scales this liquid effect by the actual dose divided by the reference volume in milliliters.</summary>
        public ItemUseEffect PerVolume(float referenceMilliliters) =>
            new ItemUseEffect(Operation.PerVolume, referenceMilliliters, children: new[] { this });

        /// <summary>Runs the effects in order, including when used as the result of a condition.</summary>
        public static ItemUseEffect Sequence(params ItemUseEffect[] effects)
        {
            if (effects == null) throw new ArgumentNullException(nameof(effects));
            return new ItemUseEffect(Operation.Sequence, 0f, children: (ItemUseEffect[])effects.Clone());
        }

        /// <summary>Chooses one branch at the time the item is used.</summary>
        public static ItemUseEffect When(ItemUseCondition condition, ItemUseEffect then, ItemUseEffect otherwise = default) =>
            new ItemUseEffect(Operation.When, 0f,
                children: otherwise._operation == 0 ? new[] { then } : new[] { then, otherwise }, condition: condition);

        internal const int MaxEffects = 16;
        private const int MaxDepth = 6;

        internal static ItemUseEffect[] Validate(ItemUseEffect[] effects, bool limb, bool liquid = false)
        {
            int budget = MaxEffects;
            if (effects == null || effects.Length == 0 || effects.Any(effect => !effect.Valid(limb, liquid, 0, ref budget)))
                throw new ArgumentException($"Provide one to {MaxEffects} supported effects with at most {MaxDepth} levels.", nameof(effects));
            return (ItemUseEffect[])effects.Clone();
        }

        internal static void Install(ItemInfo info, string owner, ItemUseEffect[] use, ItemUseEffect[] limb)
        {
            if (use != null)
            {
                info.usable = true;
                info.useAction = (body, item) => Apply(use, owner, body, item);
            }
            if (limb != null)
            {
                info.usableOnLimb = true;
                info.useLimbAction = (part, item) => Apply(limb, owner, part ? part.body : null, item, part);
            }
        }

        private static void Apply(ItemUseEffect[] effects, string owner, Body body, Item item, Limb limb = null)
        {
            if (!body || !body.alive || !item) return;
            foreach (var effect in effects) effect.Apply(owner, body, item, limb, 0f, 1f);
        }

        internal static void ApplyLiquid(ItemUseEffect[] effects, string owner, float milliliters, Body body, Limb limb = null)
        {
            if (!body || !body.alive || !(milliliters > 0f) || float.IsInfinity(milliliters)) return;
            foreach (var effect in effects) effect.Apply(owner, body, null, limb, milliliters, 1f);
        }

        private void Apply(string owner, Body body, Item item, Limb limb, float milliliters, float scale)
        {
            switch (_operation)
            {
                case Operation.Eat: body.Eat(_amount * scale, _weight * scale); break;
                case Operation.Drink: body.Drink(_amount * scale); break;
                case Operation.SpendCondition: item.condition = Mathf.Clamp01(item.condition - _amount); break;
                case Operation.ChangeField:
                    int index = ModBodyFields.Get(_field).IsLimb ? Array.IndexOf(body.limbs, limb) : -1;
                    new ModBodyChange(_field, _mode, _amount * scale, index).Apply(body);
                    break;
                case Operation.Sequence:
                    foreach (var child in _children) child.Apply(owner, body, item, limb, milliliters, scale);
                    break;
                case Operation.When:
                    int branch = _condition.Matches(body, item, limb) ? 0 : 1;
                    if (branch < _children.Length) _children[branch].Apply(owner, body, item, limb, milliliters, scale);
                    break;
                case Operation.ChangeSprite:
                    if (RoomContent.TryGetSprite(owner, _asset, out var sprite) || assets.ModAssets.TryGet(owner, _asset, out sprite))
                    {
                        ItemVisuals.SetSprite(item, sprite);
                        ItemVisuals.SetIcon(item, sprite);
                    }
                    break;
                case Operation.PlaySound:
                    Sound.Play(_asset, body.transform.position, pitchShift: false, volume: Mathf.Clamp01(_amount * scale), pitch: _weight);
                    break;
                case Operation.Medicine:
                    ApplyMedicine(body, _amount * scale);
                    break;
                case Operation.PerVolume:
                    float ratio = scale * (milliliters / _amount);
                    if (ratio > 0f && ratio <= float.MaxValue / 1000f)
                        _children[0].Apply(owner, body, item, limb, milliliters, ratio);
                    break;
            }
        }

        private void ApplyMedicine(Body body, float amount)
        {
            switch (_medicine)
            {
                case ItemUseMedicine.Painkillers: MedicineComponent<Painkillers>().opiateAmount += amount; break;
                case ItemUseMedicine.SleepingPills: MedicineComponent<SleepingPills>().amount += amount; break;
                case ItemUseMedicine.Antidepressants: MedicineComponent<Antidepressants>().TakeDose(amount); break;
            }
            T MedicineComponent<T>() where T : MonoBehaviour =>
                body.TryGetComponent<T>(out var component) ? component : body.gameObject.AddComponent<T>();
        }

        private bool Valid(bool limb, bool liquid, int depth, ref int budget)
        {
            if (depth >= MaxDepth || --budget < 0) return false;
            switch (_operation)
            {
                case Operation.Eat: return Between(_amount, 125f) && Between(_weight, 100f);
                case Operation.Drink: return Between(_amount, 250f);
                case Operation.SpendCondition: return !liquid && Between(_amount, 1f);
                case Operation.ChangeSprite: return !liquid && ValidAsset(_asset);
                case Operation.PlaySound: return ValidAsset(_asset) && Between(_amount, 1f) && _weight >= .1f && _weight <= 3f;
                case Operation.Medicine: return Enum.IsDefined(typeof(ItemUseMedicine), _medicine) && _amount > 0f && _amount <= 150f;
                case Operation.ChangeField:
                    var field = ModBodyFields.Get(_field);
                    return field?.Member != null && (!field.IsLimb || limb) && field.Accepts(_mode, _amount);
                case Operation.When:
                    if (!_condition.Valid(limb, liquid)) return false;
                    goto case Operation.Sequence;
                case Operation.Sequence:
                    if (_children == null || _children.Length == 0) return false;
                    foreach (var child in _children)
                        if (!child.Valid(limb, liquid, depth + 1, ref budget)) return false;
                    return true;
                case Operation.PerVolume:
                    return liquid && _amount > 0f && _amount <= 100000f && _children.Length == 1 &&
                        _children[0].Valid(limb, true, depth + 1, ref budget);
                default: return false;
            }
        }

        private static bool Between(float amount, float max) => amount >= 0f && amount <= max;
        private static bool ValidAsset(string key) => ContentRegistrationResult.IsSimpleId(key) && key.Length <= 100;

        internal JArray Encode()
        {
            if (_operation == Operation.Sequence) return new JArray((int)_operation, new JArray(_children.Select(child => child.Encode())));
            if (_operation == Operation.When) return new JArray((int)_operation, _condition.Encode(), _children[0].Encode(),
                _children.Length == 2 ? (JToken)_children[1].Encode() : JValue.CreateNull());
            if (_operation == Operation.ChangeSprite) return new JArray((int)_operation, _asset);
            if (_operation == Operation.PlaySound) return new JArray((int)_operation, _asset, _amount, _weight);
            if (_operation == Operation.Medicine) return new JArray((int)_operation, (int)_medicine, _amount);
            if (_operation == Operation.PerVolume) return new JArray((int)_operation, _amount, _children[0].Encode());
            return new JArray((int)_operation, _amount, _weight, (int)_field, (int)_mode);
        }

        internal static ItemUseEffect Decode(JToken token, string field, bool limb, bool liquid = false, int depth = 0)
        {
            if (depth >= MaxDepth || !(token is JArray row) || row.Count == 0 || !ModBodyChange.TryInt(row[0], out int operation))
                throw RoomFields.Invalid(field);
            if (operation == (int)Operation.Sequence && row.Count == 2 && row[1] is JArray children && children.Count <= MaxEffects)
                return Sequence(children.Select(child => Decode(child, field, limb, liquid, depth + 1)).ToArray());
            if (operation == (int)Operation.When && row.Count == 4)
                return When(ItemUseCondition.Decode(row[1], field, limb, liquid), Decode(row[2], field, limb, liquid, depth + 1),
                    row[3].Type == JTokenType.Null ? default : Decode(row[3], field, limb, liquid, depth + 1));
            if (operation == (int)Operation.PerVolume && liquid && row.Count == 3 &&
                ModBodyChange.TryNumber(row[1], out float basis))
                return Decode(row[2], field, limb, liquid, depth + 1).PerVolume(basis);
            if (operation == (int)Operation.ChangeSprite && row.Count == 2 && row[1].Type == JTokenType.String)
                return ChangeSprite((string)row[1]);
            if (operation == (int)Operation.PlaySound && row.Count == 4 && row[1].Type == JTokenType.String &&
                ModBodyChange.TryNumber(row[2], out float volume) && ModBodyChange.TryNumber(row[3], out float pitch))
                return PlaySound((string)row[1], volume, pitch);
            if (operation == (int)Operation.Medicine && row.Count == 3 && ModBodyChange.TryInt(row[1], out int medicine) &&
                ModBodyChange.TryNumber(row[2], out float dose)) return Medicine((ItemUseMedicine)medicine, dose);
            if (operation >= (int)Operation.Sequence || row.Count != 5 ||
                !ModBodyChange.TryNumber(row[1], out float amount) || !ModBodyChange.TryNumber(row[2], out float weight) ||
                !ModBodyChange.TryInt(row[3], out int target) || !ModBodyChange.TryInt(row[4], out int mode))
                throw RoomFields.Invalid(field);
            var effect = new ItemUseEffect((Operation)operation, amount, weight, (ModBodyField)target, (ModBodyMode)mode);
            return effect;
        }
    }
}
