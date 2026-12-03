using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.content;
using UnityEngine;

namespace ScavLib.network
{
    public enum ModBodyField
    {
        Hunger, Thirst, Stamina, LimbPain, LimbBroken, BrainHealth, BloodVolume, BloodOxygen, BloodPressure,
        HeartRate, RespiratoryRate, Temperature, Sickness, Consciousness, Energy, Happiness, RadiationSickness,
        InternalBleeding, Trauma, Wetness, HearingLoss, LimbSkin, LimbMuscle, LimbBleeding, LimbDisinfection,
        LimbDislocated, LimbInfection, LimbSplinted, LimbBandage, LimbShrapnel,
        Caffeine, BloodViscosity, BloodVesselSize, Fibrillation, Stroke, PulmonaryEmbolism,
        Venom, TotalVenom, SepticShock, Hemothorax, Adrenaline, AntidepressantHappiness,
        OpiateHappiness, AntibioticImmunityTime, BadSleep, ClawHealth, Dirt, Barotrauma,
        WeightOffset, NeuralBoosterUsed, Sleeping, Disfigured, EyeGone, BothEyesGone,
        MaxSpeed, MoveForce, JumpSpeed, LimbFurBlood, LimbInfected, LimbDismembered,
        Native = int.MaxValue
    }
    public enum ModBodyMode { Set, Add }

    /// <summary>A proposed change to one of the native fields that SLA knows how to validate.</summary>
    public readonly struct ModBodyChange
    {
        public ModBodyQuery Target { get; }
        public ModBodyField Field => Target.Field;
        public ModBodyMode Mode { get; }
        public float Value { get; }
        public int LimbIndex => Target.LimbIndex;

        public ModBodyChange(ModBodyField field, ModBodyMode mode, float value, int limbIndex = -1) :
            this(new ModBodyQuery(field, limbIndex), mode, value) { }

        public ModBodyChange(ModBodyQuery target, ModBodyMode mode, float value)
        {
            Target = target;
            Mode = mode;
            Value = value;
        }

        public static ModBodyChange SetBroken(int limbIndex, bool broken) =>
            new ModBodyChange(ModBodyField.LimbBroken, ModBodyMode.Set, broken ? 1f : 0f, limbIndex);

        internal bool IsValid => Target.CanWriteValue(Mode, Value);

        internal bool Apply(Body body)
        {
            if (!IsValid || !Target.TryFindTarget(body, out var target)) return false;
            if (Target.IsPublicField) return Target.WritePublicField(target, Mode, Value);
            if (Field == ModBodyField.LimbBroken)
            {
                var limb = (Limb)target;
                if (Value == 0f && limb.broken) limb.MendBone();
                else if (Value == 1f && !limb.broken) limb.BreakBone();
            }
            else if (Field == ModBodyField.LimbDislocated && Value == 1f)
            {
                var limb = (Limb)target;
                if (!limb.dislocated) limb.Dislocate();
            }
            else ModBodyFields.Get(Field).Write(target, Mode, Value);
            return true;
        }

        internal JArray Write() => new JArray(Target.Key, (int)Mode, Value, LimbIndex);

        internal static bool TryRead(JToken value, out ModBodyChange change)
        {
            change = default;
            if (!(value is JArray row) || row.Count != 4 || !TryInt(row[1], out int mode) ||
                !TryNumber(row[2], out float amount) || !ModBodyQuery.TryReadTarget(row[0], row[3], out var target)) return false;
            change = new ModBodyChange(target, (ModBodyMode)mode, amount);
            return change.IsValid;
        }

        internal static bool TryNumber(JToken token, out float value)
        {
            value = 0;
            return (token?.Type == JTokenType.Float || token?.Type == JTokenType.Integer) &&
                float.TryParse(((JValue)token).ToString(CultureInfo.InvariantCulture), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out value) && !float.IsNaN(value) && !float.IsInfinity(value);
        }

        internal static bool TryInt(JToken value, out int number)
        {
            number = 0;
            return value?.Type == JTokenType.Integer && int.TryParse(value.ToString(), out number);
        }
    }

    /// <summary>Identifies a readable native field on the host. Boolean values read as zero or one.</summary>
    public readonly struct ModBodyQuery
    {
        private readonly FieldInfo _publicField;
        public ModBodyField Field { get; }
        public int LimbIndex { get; }
        public string NativeName => _publicField?.Name ?? ModBodyFields.Get(Field)?.Member?.Name;

        public ModBodyQuery(ModBodyField field, int limbIndex = -1)
        {
            _publicField = null;
            Field = field;
            LimbIndex = limbIndex;
        }

        private ModBodyQuery(FieldInfo field, int limbIndex)
        {
            _publicField = field;
            Field = ModBodyField.Native;
            LimbIndex = limbIndex;
        }

        /// <summary>Resolves a native name, preferring a typed SLA field where available.</summary>
        public static bool TryFromNativeName(string fieldName, out ModBodyQuery field, int limbIndex = -1)
        {
            if (!ModBodyFields.TryFind(fieldName, limbIndex >= 0, out var key))
                return TryFromPublicField(fieldName, out field, limbIndex);
            field = new ModBodyQuery(key, limbIndex);
            return field.IsValid;
        }

        /// <summary>Resolves an original public float or bool field for direct host access.</summary>
        /// <remarks>Remote requests require the registered policy's opt-in. A field is automatically
        /// replicated to the player when Together already includes it in the native health packet.</remarks>
        public static bool TryFromPublicField(string fieldName, out ModBodyQuery field, int limbIndex = -1)
        {
            field = default;
            if (limbIndex < -1 || !ContentRegistrationResult.IsSimpleId(fieldName) || fieldName.Length > 100) return false;
            var type = limbIndex < 0 ? typeof(Body) : typeof(Limb);
            var member = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public);
            if (member == null || (member.FieldType != typeof(float) && member.FieldType != typeof(bool))) return false;
            field = new ModBodyQuery(member, limbIndex);
            return true;
        }

        public bool CanWrite => IsValid && (IsPublicField ? !_publicField.IsInitOnly : ModBodyFields.Get(Field).Writable);
        internal bool IsPublicField => _publicField != null;
        internal JToken Key => IsPublicField ? new JValue(_publicField.Name) : new JValue((int)Field);

        internal bool IsValid
        {
            get
            {
                if (IsPublicField) return true;
                var definition = ModBodyFields.Get(Field);
                return definition?.Member != null && (definition.IsLimb ? LimbIndex >= 0 : LimbIndex == -1);
            }
        }

        internal bool TryFindTarget(Body body, out UnityEngine.Object target)
        {
            target = null;
            if (!body || !body.alive || !IsValid) return false;
            if (LimbIndex < 0) { target = body; return true; }
            if (body.limbs == null || LimbIndex >= body.limbs.Length) return false;
            var limb = body.limbs[LimbIndex];
            if (!limb || limb.body != body) return false;
            target = limb;
            return true;
        }

        internal bool TryRead(Body body, out float value)
        {
            value = 0f;
            if (!TryFindTarget(body, out var target)) return false;
            value = IsPublicField ? Convert.ToSingle(_publicField.GetValue(target), CultureInfo.InvariantCulture) :
                ModBodyFields.Get(Field).Read(target);
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        internal bool CanWriteValue(ModBodyMode mode, float value)
        {
            if (!CanWrite || (uint)mode > (uint)ModBodyMode.Add || float.IsNaN(value) || float.IsInfinity(value)) return false;
            if (!IsPublicField) return ModBodyFields.Get(Field).Accepts(mode, value);
            return _publicField.FieldType == typeof(float) || (mode == ModBodyMode.Set && (value == 0f || value == 1f));
        }

        internal bool WritePublicField(UnityEngine.Object target, ModBodyMode mode, float value)
        {
            if (_publicField.FieldType == typeof(bool)) _publicField.SetValue(target, value == 1f);
            else
            {
                if (mode == ModBodyMode.Add) value += (float)_publicField.GetValue(target);
                if (float.IsNaN(value) || float.IsInfinity(value)) return false;
                _publicField.SetValue(target, value);
            }
            return true;
        }

        internal JArray Write() => new JArray(Key, LimbIndex);

        internal static bool TryRead(JToken token, out ModBodyQuery query)
        {
            query = default;
            return token is JArray row && row.Count == 2 && TryReadTarget(row[0], row[1], out query);
        }

        internal static bool TryReadTarget(JToken name, JToken index, out ModBodyQuery query)
        {
            query = default;
            if (!ModBodyChange.TryInt(index, out int limb)) return false;
            if (name?.Type == JTokenType.String) return TryFromPublicField((string)name, out query, limb);
            if (!ModBodyChange.TryInt(name, out int field)) return false;
            query = new ModBodyQuery((ModBodyField)field, limb);
            return query.IsValid;
        }
    }

    internal static class ModBodyFields
    {
        // These fields have a corresponding value in Together's body or limb health packet.
        private static readonly Dictionary<ModBodyField, Definition> Fields = new Dictionary<ModBodyField, Definition>
        {
            [ModBodyField.Hunger] = BodyField("hunger", -50, 125),
            [ModBodyField.Thirst] = BodyField("thirst", -50, 250),
            [ModBodyField.Stamina] = BodyField("stamina"),
            [ModBodyField.BrainHealth] = BodyField("brainHealth"),
            [ModBodyField.BloodVolume] = BodyField("bloodVolume", 0, 200),
            [ModBodyField.BloodOxygen] = BodyField("bloodOxygen"),
            [ModBodyField.BloodPressure] = BodyField("bloodPressure", 0, 300),
            [ModBodyField.HeartRate] = BodyField("heartRate", 0, 300),
            [ModBodyField.RespiratoryRate] = BodyField("respiratoryRate"),
            [ModBodyField.Temperature] = BodyField("temperature", -100, 100),
            [ModBodyField.Sickness] = BodyField("sicknessAmount"),
            [ModBodyField.Consciousness] = BodyField("consciousness"),
            [ModBodyField.Energy] = BodyField("energy"),
            [ModBodyField.Happiness] = BodyField("happiness", -100, 100),
            [ModBodyField.RadiationSickness] = BodyField("radiationSickness"),
            [ModBodyField.InternalBleeding] = BodyField("internalBleeding"),
            [ModBodyField.Trauma] = BodyField("traumaAmount"),
            [ModBodyField.Wetness] = BodyField("wetness"),
            [ModBodyField.HearingLoss] = BodyField("hearingLoss"),
            [ModBodyField.LimbPain] = LimbField("pain"),
            [ModBodyField.LimbBroken] = LimbField("broken"),
            [ModBodyField.LimbSkin] = LimbField("skinHealth"),
            [ModBodyField.LimbMuscle] = LimbField("muscleHealth"),
            [ModBodyField.LimbBleeding] = LimbField("bleedAmount"),
            [ModBodyField.LimbDisinfection] = LimbField("disinfectionTime", ushort.MaxValue),
            [ModBodyField.LimbDislocated] = LimbField("dislocated"),
            [ModBodyField.LimbInfection] = LimbField("infectionAmount"),
            [ModBodyField.LimbSplinted] = LimbField("splinted"),
            [ModBodyField.LimbBandage] = LimbField("bandageSlowAmount", byte.MaxValue),
            [ModBodyField.LimbShrapnel] = LimbField("shrapnel", byte.MaxValue),
            [ModBodyField.Caffeine] = BodyField("caffeinated", 0, 1000),
            [ModBodyField.BloodViscosity] = BodyField("bloodViscosity", -100, 100),
            [ModBodyField.BloodVesselSize] = BodyField("bloodVesselSize", 0, 4),
            [ModBodyField.Fibrillation] = BodyField("fibrillationProgress", 0, 100),
            [ModBodyField.Stroke] = BodyField("strokeAmount", 0, 100),
            [ModBodyField.PulmonaryEmbolism] = BodyField("hasPulmonaryEmbolism"),
            [ModBodyField.Venom] = BodyField("venomCurrent", 0, 1000),
            [ModBodyField.TotalVenom] = BodyField("venomTotal", 0, 1000),
            [ModBodyField.SepticShock] = BodyField("septicShock", 0, 100),
            [ModBodyField.Hemothorax] = BodyField("hemothorax", 0, 100),
            [ModBodyField.Adrenaline] = BodyField("adrenaline", 0, 1000),
            [ModBodyField.AntidepressantHappiness] = BodyField("antidepressantHappiness", -100, 100),
            [ModBodyField.OpiateHappiness] = BodyField("opiateHappiness", -100, 100),
            [ModBodyField.AntibioticImmunityTime] = BodyField("antibioticImmunityTime", 0, 3600),
            [ModBodyField.BadSleep] = BodyField("badSleepAmount", 0, 100),
            [ModBodyField.ClawHealth] = BodyField("clawHealth"),
            [ModBodyField.Dirt] = BodyField("dirtyness"),
            [ModBodyField.Barotrauma] = BodyField("barotrauma"),
            [ModBodyField.WeightOffset] = BodyField("weightOffset", -100, 100),
            [ModBodyField.NeuralBoosterUsed] = BodyField("usedNeuralBooster"),
            [ModBodyField.Sleeping] = BodyField("sleeping", 0, 1, writable: false),
            [ModBodyField.Disfigured] = BodyField("disfigured", 0, 1, writable: false),
            [ModBodyField.EyeGone] = BodyField("eyeGone", 0, 1, writable: false),
            [ModBodyField.BothEyesGone] = BodyField("bothEyesGone", 0, 1, writable: false),
            [ModBodyField.MaxSpeed] = BodyField("maxSpeed", 0, 100, writable: false),
            [ModBodyField.MoveForce] = BodyField("moveForce", 0, 100, writable: false),
            [ModBodyField.JumpSpeed] = BodyField("jumpSpeed", 0, 100, writable: false),
            [ModBodyField.LimbFurBlood] = LimbField("furBloodAmount"),
            [ModBodyField.LimbInfected] = LimbField("infected"),
            [ModBodyField.LimbDismembered] = LimbField("dismembered", writable: false),
        };

        internal static Definition Get(ModBodyField field) => Fields.TryGetValue(field, out var definition) ? definition : null;

        internal static bool TryFind(string fieldName, bool limb, out ModBodyField field)
        {
            foreach (var candidate in Fields)
                if (candidate.Value.IsLimb == limb && candidate.Value.Member?.Name == fieldName)
                {
                    field = candidate.Key;
                    return true;
                }
            field = default;
            return false;
        }

        private static Definition BodyField(string name, float min = 0f, float max = 100f, bool writable = true) =>
            new Definition(typeof(Body), name, min, max, writable);

        private static Definition LimbField(string name, float max = 100f, bool writable = true) =>
            new Definition(typeof(Limb), name, 0f, max, writable);

        internal sealed class Definition
        {
            internal readonly FieldInfo Member;
            internal readonly bool IsLimb;
            internal readonly bool Writable;
            private readonly float _min, _max;

            internal Definition(Type type, string name, float min, float max, bool writable)
            {
                var match = AccessTools.Field(type, name);
                if (match != null && (match.FieldType == typeof(float) || match.FieldType == typeof(int) || match.FieldType == typeof(bool)))
                    Member = match;
                IsLimb = type == typeof(Limb);
                Writable = writable;
                _min = min;
                _max = max;
            }

            internal bool Accepts(ModBodyMode mode, float value)
            {
                if (!Writable || (uint)mode > (uint)ModBodyMode.Add || float.IsNaN(value) || float.IsInfinity(value)) return false;
                if (Member.FieldType == typeof(bool)) return mode == ModBodyMode.Set && (value == 0f || value == 1f);
                return Member.FieldType != typeof(int) || Math.Truncate(value) == value;
            }

            internal float Read(UnityEngine.Object target) => Convert.ToSingle(Member.GetValue(target), CultureInfo.InvariantCulture);

            internal void Write(UnityEngine.Object target, ModBodyMode mode, float value)
            {
                float next = Mathf.Clamp(mode == ModBodyMode.Add ? Read(target) + value : value, _min, _max);
                if (Member.FieldType == typeof(bool)) Member.SetValue(target, next == 1f);
                else if (Member.FieldType == typeof(int)) Member.SetValue(target, (int)next);
                else Member.SetValue(target, next);
            }
        }
    }
}
