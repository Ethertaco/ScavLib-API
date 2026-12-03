using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ScavLib.status
{
    /// <summary>A snapshot of one active status instance. Editing the returned data does not change the status.</summary>
    public readonly struct StatusInstance
    {
        public float RemainingSeconds { get; }
        public bool IsPermanent => float.IsPositiveInfinity(RemainingSeconds);
        public JObject Data { get; }

        internal StatusInstance(float seconds, JObject data)
        {
            RemainingSeconds = seconds;
            Data = data == null ? new JObject() : (JObject)data.DeepClone();
        }
    }

    /// <summary>A registered timed effect with independent instances on each body and limb.</summary>
    public sealed class StatusEffect
    {
        internal StatusEffect(string id, StatusVisual<StatusMoodle> moodle, StatusVisual<WoundIcon> wound, int intensity,
            IReadOnlyDictionary<BodyStat, BodyStatAdjustment> adjustments, bool persist, bool localAuthority)
        {
            Id = id;
            IconKey = "scavlib.status." + id + "/";
            Moodle = moodle;
            Wound = wound;
            Intensity = intensity;
            Adjustments = adjustments;
            PersistsInSave = persist;
            HasLocalAuthority = localAuthority;
        }

        /// <summary>The mod-qualified identifier stored in saves and multiplayer messages.</summary>
        public string Id { get; }
        public bool PersistsInSave { get; }
        public bool HasLocalAuthority { get; }

        internal string IconKey { get; }
        internal StatusVisual<StatusMoodle> Moodle { get; }
        internal StatusVisual<WoundIcon> Wound { get; }
        internal Sprite Icon => Moodle?.Fixed.Icon;
        internal string Title => Moodle?.Fixed.Title;
        internal string Description => Moodle?.Fixed.Description;
        internal int Intensity { get; }
        internal IReadOnlyDictionary<BodyStat, BodyStatAdjustment> Adjustments { get; }

        /// <summary>Starts or extends the duration in game seconds. A shorter application keeps the longer duration.</summary>
        public bool Apply(Body body, float durationSeconds) => Apply(body, durationSeconds, null);

        /// <summary>Starts or extends a body status. A supplied object replaces the instance data. Together accepts changes on the host.</summary>
        public bool Apply(Body body, float durationSeconds, JObject data)
        {
            RequireDuration(durationSeconds);
            return CanChange(body) && StatusRuntime.Extend(body, Id, null, durationSeconds, data);
        }

        /// <summary>Starts or extends a status on this limb independently of any other limb or body status.</summary>
        public bool ApplyToLimb(Limb limb, float durationSeconds, JObject data = null)
        {
            RequireDuration(durationSeconds);
            return StatusRuntime.ValidLimb(limb) && CanChange(limb.body) &&
                StatusRuntime.Extend(limb.body, Id, limb.name, durationSeconds, data);
        }

        public bool ApplyPermanent(Body body, JObject data = null) => Apply(body, float.PositiveInfinity, data);
        public bool ApplyPermanentToLimb(Limb limb, JObject data = null) => ApplyToLimb(limb, float.PositiveInfinity, data);

        public bool Remove(Body body) => CanChange(body) && StatusRuntime.Remove(body, Id, null);

        public bool RemoveFromLimb(Limb limb) => StatusRuntime.ValidLimb(limb) && CanChange(limb.body) &&
            StatusRuntime.Remove(limb.body, Id, limb.name);

        public float RemainingSeconds(Body body) => StatusRuntime.Remaining(body, Id, null);

        public float RemainingOnLimb(Limb limb) => StatusRuntime.ValidLimb(limb) ? StatusRuntime.Remaining(limb.body, Id, limb.name) : 0f;

        public bool TryGet(Body body, out StatusInstance instance) => StatusRuntime.TryGet(body, Id, null, out instance);

        public bool TryGetLimb(Limb limb, out StatusInstance instance)
        {
            instance = default;
            return StatusRuntime.ValidLimb(limb) && StatusRuntime.TryGet(limb.body, Id, limb.name, out instance);
        }

        /// <summary>Replaces the data on an active instance without restarting or extending its timer.</summary>
        public bool SetData(Body body, JObject data) => CanChange(body) && StatusRuntime.SetData(body, Id, null, data);

        public bool SetLimbData(Limb limb, JObject data) => StatusRuntime.ValidLimb(limb) && CanChange(limb.body) &&
            StatusRuntime.SetData(limb.body, Id, limb.name, data);

        private bool CanChange(Body body) => StatusRuntime.CanChange(body, HasLocalAuthority);

        private static void RequireDuration(float seconds)
        {
            if (!(seconds > 0f)) throw new ArgumentOutOfRangeException("durationSeconds");
        }
    }
}
