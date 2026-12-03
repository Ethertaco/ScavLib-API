using System;

namespace ScavLib.status
{
    /// <summary>Native body formula results or targets that mods can adjust.</summary>
    public enum BodyStat
    {
        MovementSpeed, JumpSpeed, CarryCapacity, CarriedWeight, BloodPressure,
        HeartRate, RespiratoryRate, Immunity, AveragePain
    }

    /// <summary>Independent contributions combine as (native value + sum of offsets) × product of multipliers.</summary>
    public readonly struct BodyStatAdjustment
    {
        public float Offset { get; }
        public float Multiplier { get; }

        public BodyStatAdjustment(float offset, float multiplier)
        {
            if (float.IsNaN(offset) || float.IsInfinity(offset)) throw new ArgumentOutOfRangeException(nameof(offset));
            if (!(multiplier >= 0f) || float.IsInfinity(multiplier)) throw new ArgumentOutOfRangeException(nameof(multiplier));
            Offset = offset;
            Multiplier = multiplier;
        }
    }

    /// <summary>Stores one contribution per body, mod, source key and stat.</summary>
    public static class BodyStatModifiers
    {
        /// <summary>Sets or replaces this source's contribution. Together mutations run on the host.</summary>
        public static bool Set(Body body, string owner, string source, BodyStat stat, float offset = 0f, float multiplier = 1f)
        {
            RequireStat(stat);
            var key = ModData.Address(owner, source);
            var adjustment = new BodyStatAdjustment(offset, multiplier);
            return StatusRuntime.CanChange(body) && StatusRuntime.SetModifier(body, key, stat, adjustment);
        }

        /// <summary>Removes only the named source's contribution for this stat.</summary>
        public static bool Remove(Body body, string owner, string source, BodyStat stat)
        {
            RequireStat(stat);
            var key = ModData.Address(owner, source);
            return StatusRuntime.CanChange(body) && StatusRuntime.RemoveModifier(body, key, stat);
        }

        /// <summary>Gets the combined adjustment, including contributions from active statuses.</summary>
        public static BodyStatAdjustment GetAdjustment(Body body, BodyStat stat)
        {
            RequireStat(stat);
            StatusRuntime.GetAdjustment(body, stat, out var offset, out var multiplier);
            return new BodyStatAdjustment(StatusRuntime.FiniteFloat(offset), StatusRuntime.FiniteFloat(multiplier));
        }

        internal static void RequireStat(BodyStat stat)
        {
            if ((uint)stat > (uint)BodyStat.AveragePain) throw new ArgumentOutOfRangeException(nameof(stat));
        }
    }
}
