using System;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using ScavLib.assets;
using UnityEngine;

namespace ScavLib.status
{
    /// <summary>Defines a timed status with optional native moodle and wound icons.</summary>
    public sealed class StatusBuilder
    {
        private static readonly Regex IdPart = new Regex(@"\A[A-Za-z0-9_.-]+\z", RegexOptions.CultureInvariant);
        private readonly string _id;
        private StatusVisual<StatusMoodle> _moodle;
        private StatusVisual<WoundIcon> _wound;
        private int _intensity;
        private bool _persist = true, _localAuthority;
        private readonly Dictionary<BodyStat, BodyStatAdjustment> _adjustments = new Dictionary<BodyStat, BodyStatAdjustment>();

        private StatusBuilder(string id, string owner) => _id = QualifyId(id, owner);

        internal static string QualifyId(string id, string owner)
        {
            if (owner == null || !IdPart.IsMatch(owner))
                throw new ArgumentException("Use a stable mod ID containing letters, digits, dots, underscores or hyphens.", nameof(owner));
            if (id == null || !IdPart.IsMatch(id))
                throw new ArgumentException("Use a stable status ID containing letters, digits, dots, underscores or hyphens.", nameof(id));
            return owner + ":" + id;
        }

        /// <summary>Contributes to a native body stat while each instance of this status is active.</summary>
        public StatusBuilder WithStatModifier(BodyStat stat, float offset = 0f, float multiplier = 1f)
        {
            BodyStatModifiers.RequireStat(stat);
            _adjustments[stat] = new BodyStatAdjustment(offset, multiplier);
            return this;
        }

        /// <summary>Begins a definition. Both IDs must stay stable across saves and peers.</summary>
        public static StatusBuilder Create(string id, string owner) => new StatusBuilder(id, owner);

        /// <summary>Controls whether instances survive closing and reopening the saved run.</summary>
        public StatusBuilder WithPersistence(bool save = true) { _persist = save; return this; }

        /// <summary>Lets each player control their own instance. Together does not replicate these statuses.</summary>
        public StatusBuilder WithLocalAuthority(bool enabled = true) { _localAuthority = enabled; return this; }

        /// <summary>Shows this status with the supplied sprite, tooltip and native background intensity.</summary>
        public StatusBuilder WithMoodle(Sprite icon, string title, string description, int intensity = 0)
        {
            return SetMoodle(new StatusVisual<StatusMoodle>(new StatusMoodle(icon, title, description)), intensity);
        }

        /// <summary>Plays a sprite animation in the native moodle bar using unscaled UI time.</summary>
        public StatusBuilder WithAnimatedMoodle(SpriteAnimation animation, string title, string description, int intensity = 0)
        {
            return SetMoodle(new StatusVisual<StatusMoodle>(new StatusMoodle(animation, title, description)), intensity);
        }

        /// <summary>Uses one fixed presentation, including any native severity, glow or sidebar options.</summary>
        public StatusBuilder WithMoodle(StatusMoodle moodle) => WithMoodle(moodle, 0);

        public StatusBuilder WithMoodle(StatusMoodle moodle, int intensity) =>
            SetMoodle(new StatusVisual<StatusMoodle>(moodle), intensity);

        /// <summary>Resolves the active instance's moodle on each native bar refresh. Return default to hide it.</summary>
        public StatusBuilder WithDynamicMoodle(Func<StatusPresentationContext, StatusMoodle> resolve, int intensity = 0)
        {
            return SetMoodle(new StatusVisual<StatusMoodle>(_id + " moodle", resolve), intensity);
        }

        private StatusBuilder SetMoodle(StatusVisual<StatusMoodle> moodle, int intensity)
        {
            if (intensity < 0) throw new ArgumentOutOfRangeException(nameof(intensity));
            _moodle = moodle;
            _intensity = intensity;
            return this;
        }

        /// <summary>Shows an icon on each limb that has this status, with an optional native hover tooltip.</summary>
        public StatusBuilder WithWoundIcon(Sprite icon, string title = null, string description = null)
            => WithWoundIcon(new WoundIcon(icon, title, description));

        /// <summary>Shows a fixed icon and tint for each limb carrying this status.</summary>
        public StatusBuilder WithWoundIcon(WoundIcon icon)
        {
            _wound = new StatusVisual<WoundIcon>(icon);
            return this;
        }

        /// <summary>Resolves the icon for each active limb instance shown in the health panel. Return default to hide it.</summary>
        public StatusBuilder WithWoundIcon(Func<StatusPresentationContext, WoundIcon> resolve)
        {
            _wound = new StatusVisual<WoundIcon>(_id + " wound icon", resolve);
            return this;
        }

        /// <summary>Registers the definition once and returns its runtime handle.</summary>
        public StatusEffect Register()
        {
            var effect = new StatusEffect(_id, _moodle, _wound, _intensity,
                new Dictionary<BodyStat, BodyStatAdjustment>(_adjustments), _persist, _localAuthority);
            StatusRuntime.Register(effect);
            return effect;
        }
    }
}
