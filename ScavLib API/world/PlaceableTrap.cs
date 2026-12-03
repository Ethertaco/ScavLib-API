using System;
using UnityEngine;

namespace ScavLib.world
{
    /// <summary>Allowed activation sources for a placeable trap.</summary>
    [Flags]
    public enum PlaceableTrapTrigger
    {
        Manual = 1,
        Contact = 2,
        Use = 4
    }

    /// <summary>The current phase of a placeable trap.</summary>
    public enum PlaceableTrapPhase
    {
        Ready,
        Armed,
        Recovering,
        Spent
    }

    internal sealed class PlaceableTrap
    {
        internal readonly PlaceableTrapTrigger Triggers;
        internal readonly float Delay;
        internal readonly bool Rearm;
        internal readonly float Recovery;
        internal readonly bool DisarmOnUse;
        internal readonly string Prompt;
        internal readonly float Reach;
        internal readonly Sprite ArmedSprite;
        internal readonly Sprite RecoverySprite;
        internal readonly Func<Limb, bool> ContactFilter;
        internal readonly Action<PlacedWorldObject, Body> Armed;
        internal readonly Action<PlacedWorldObject> Elapsed;
        internal readonly Action<PlacedWorldObject> Disarmed;

        internal PlaceableTrap(PlaceableTrapTrigger triggers, float delay, bool rearm, float recovery, bool disarmOnUse,
            string prompt, float reach, Sprite armedSprite, Sprite recoverySprite, Func<Limb, bool> contactFilter,
            Action<PlacedWorldObject, Body> armed, Action<PlacedWorldObject> elapsed, Action<PlacedWorldObject> disarmed)
        {
            Triggers = triggers;
            Delay = delay;
            Rearm = rearm;
            Recovery = recovery;
            DisarmOnUse = disarmOnUse;
            Prompt = prompt;
            Reach = reach;
            ArmedSprite = armedSprite;
            RecoverySprite = recoverySprite;
            ContactFilter = contactFilter;
            Armed = armed;
            Elapsed = elapsed;
            Disarmed = disarmed;
        }

        internal bool Allows(PlaceableTrapTrigger trigger) => (Triggers & trigger) != 0;
        internal bool HasInteraction => Allows(PlaceableTrapTrigger.Use) || DisarmOnUse;
    }
}
