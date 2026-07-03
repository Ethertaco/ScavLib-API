using System;
using UnityEngine;

namespace ScavLib.shader.visibility
{
    /// <summary>
    /// Ties a <see cref="LineOfSightBaker"/> to a <see cref="VisibilityMaskRenderer"/>
    /// and refreshes the mask each frame from a caller-supplied viewpoint. This is the
    /// visibility analogue of a screen pass: a self-contained module a consumer mod can
    /// spawn and point at whatever origin and world query it owns.
    /// </summary>
    public sealed class VisibilityPass
    {
        private readonly LineOfSightBaker _baker;
        private readonly VisibilityMaskRenderer _renderer;
        private readonly Func<Vector2> _origin;

        /// <summary>Whether the mask is refreshed on <see cref="Tick"/>.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Ray count forwarded to the baker.</summary>
        public int Resolution
        {
            get => _baker.Resolution;
            set => _baker.Resolution = value;
        }

        /// <summary>Maximum unobstructed ray length forwarded to the baker.</summary>
        public float FarDistance
        {
            get => _baker.FarDistance;
            set => _baker.FarDistance = value;
        }

        /// <summary>
        /// Creates a visibility pass.
        /// </summary>
        /// <param name="linecast">World obstruction test used by the baker.</param>
        /// <param name="renderer">Mask renderer that draws the result.</param>
        /// <param name="origin">Supplies the viewpoint each frame.</param>
        public VisibilityPass(LineOfSightBaker.LinecastFn linecast,
                              VisibilityMaskRenderer renderer,
                              Func<Vector2> origin)
        {
            _baker = new LineOfSightBaker(linecast);
            _renderer = renderer != null ? renderer : throw new ArgumentNullException(nameof(renderer));
            _origin = origin ?? throw new ArgumentNullException(nameof(origin));
        }

        /// <summary>Rebuilds the mask for this frame, or clears it when disabled.</summary>
        public void Tick()
        {
            if (!Enabled)
            {
                _renderer.Clear();
                return;
            }

            Vector2 origin = _origin();
            var boundary = _baker.Bake(origin);
            _renderer.UpdateMask(origin, boundary);
        }
    }
}
