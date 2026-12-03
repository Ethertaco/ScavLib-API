using System;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using UnityEngine;

namespace ScavLib.status
{
    /// <summary>The body, optional limb, and detached data of an active status being displayed.</summary>
    public readonly struct StatusPresentationContext
    {
        internal StatusPresentationContext(Body body, Limb limb, StatusInstance instance)
        {
            Body = body;
            Limb = limb;
            Instance = instance;
        }

        public Body Body { get; }
        public Limb Limb { get; }
        public StatusInstance Instance { get; }
    }

    /// <summary>A native moodle with a static sprite or sprite animation. The default value hides the moodle.</summary>
    public readonly struct StatusMoodle
    {
        public StatusMoodle(Sprite icon, string title, string description = null)
            : this(icon != null ? icon : throw new ArgumentNullException(nameof(icon)), null, title, description, null, false, false, false) { }

        public StatusMoodle(SpriteAnimation animation, string title, string description = null)
            : this(null, animation ?? throw new ArgumentNullException(nameof(animation)), title, description, null, false, false, false) { }

        private StatusMoodle(Sprite icon, SpriteAnimation animation, string title, string description,
            int? severity, bool glow, bool sidebar, bool chippedOnly)
        {
            if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A moodle title is required.", nameof(title));
            Icon = icon;
            Animation = animation;
            Title = title;
            Description = description ?? string.Empty;
            Severity = severity;
            Glow = glow;
            Sidebar = sidebar;
            ChippedOnly = chippedOnly;
        }

        public Sprite Icon { get; }
        public SpriteAnimation Animation { get; }
        public string Title { get; }
        public string Description { get; }
        public int? Severity { get; }
        public bool Glow { get; }
        public bool Sidebar { get; }
        public bool ChippedOnly { get; }

        /// <summary>Chooses a native severity background, critical flash and placement among secondary moodles.</summary>
        public StatusMoodle WithStyle(int? severity = null, bool glow = false, bool sidebar = false, bool chippedOnly = false)
        {
            if (!Icon && Animation == null) return default;
            if (severity < 0) throw new ArgumentOutOfRangeException(nameof(severity));
            return new StatusMoodle(Icon, Animation, Title, Description, severity, glow, sidebar, chippedOnly);
        }
    }

    /// <summary>An icon with an optional hover tooltip in the native wound panel. The default value hides the icon.</summary>
    public readonly struct WoundIcon
    {
        public WoundIcon(Sprite icon, string title = null, string description = null)
            : this(icon, Color.white, title, description) { }

        public WoundIcon(Sprite icon, Color color, string title = null, string description = null)
        {
            if (icon == null) throw new ArgumentNullException(nameof(icon));
            Icon = icon;
            Title = title;
            Description = description ?? string.Empty;
            Color = color;
        }

        public Sprite Icon { get; }
        public Color Color { get; }
        public string Title { get; }
        public string Description { get; }
    }

    internal sealed class StatusVisual<T>
    {
        private readonly T _value;
        private readonly string _source;
        private readonly Func<StatusPresentationContext, T> _resolve;
        private bool _loggedError;

        internal StatusVisual(T value) => _value = value;

        internal T Fixed => _value;

        internal StatusVisual(string source, Func<StatusPresentationContext, T> resolve)
        {
            _source = source;
            _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
        }

        internal T Resolve(Body body, Limb limb, float seconds = 0f, JObject data = null)
        {
            if (_resolve == null) return _value;
            try
            {
                return _resolve(new StatusPresentationContext(body, limb, new StatusInstance(seconds, data)));
            }
            catch (Exception error)
            {
                if (!_loggedError)
                {
                    _loggedError = true;
                    ScavLibPlugin.Log?.LogError($"[ScavLib] Status presentation '{_source}' failed: {error}");
                }
                return default;
            }
        }
    }
}
