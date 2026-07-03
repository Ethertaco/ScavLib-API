using System;
using UnityEngine;

namespace ScavLib.shader.uniform
{
    /// <summary>
    /// A scalar that eases toward a delegate-supplied target every frame, mirroring
    /// the <c>xxxSmooth = Mathf.Lerp(...)</c> pattern the game uses so shader uniforms
    /// never jump between frames.
    /// </summary>
    /// <remarks>
    /// The value is decoupled from any game type: the target is a plain
    /// <see cref="Func{Single}"/>, so a modder feeds it from whatever state they own.
    /// </remarks>
    public sealed class SmoothedValue
    {
        /// <summary>How the current value approaches its target.</summary>
        public enum Mode
        {
            /// <summary>Framerate-scaled exponential ease (<see cref="Mathf.Lerp"/>).</summary>
            Lerp,

            /// <summary>Constant-speed approach (<see cref="Mathf.MoveTowards"/>).</summary>
            MoveTowards
        }

        private readonly Func<float> _target;
        private readonly float _rate;
        private readonly Mode _mode;
        private readonly bool _unscaledTime;
        private bool _seeded;

        /// <summary>The eased value as of the last <see cref="Tick"/>.</summary>
        public float Current { get; private set; }

        /// <summary>
        /// Creates a smoothed scalar.
        /// </summary>
        /// <param name="target">Supplies the value to ease toward each frame.</param>
        /// <param name="rate">Ease speed; interpreted per <paramref name="mode"/>.</param>
        /// <param name="mode">Easing style.</param>
        /// <param name="unscaledTime">
        /// When <see langword="true"/> the ease uses unscaled delta time so it keeps
        /// moving while the game is time-scaled or paused.
        /// </param>
        public SmoothedValue(Func<float> target, float rate, Mode mode = Mode.Lerp,
                             bool unscaledTime = false)
        {
            _target = target ?? throw new ArgumentNullException(nameof(target));
            _rate = rate;
            _mode = mode;
            _unscaledTime = unscaledTime;
        }

        /// <summary>Advances the eased value by one frame.</summary>
        /// <param name="deltaTime">Frame delta supplied by the driver.</param>
        public void Tick(float deltaTime)
        {
            float target = _target();

            // First tick snaps to target so effects don't visibly ramp up on spawn.
            if (!_seeded)
            {
                Current = target;
                _seeded = true;
                return;
            }

            if (_unscaledTime)
                deltaTime = Time.unscaledDeltaTime;

            Current = _mode == Mode.MoveTowards
                ? Mathf.MoveTowards(Current, target, _rate * deltaTime)
                : Mathf.Lerp(Current, target, Mathf.Clamp01(_rate * deltaTime));
        }
    }
}
