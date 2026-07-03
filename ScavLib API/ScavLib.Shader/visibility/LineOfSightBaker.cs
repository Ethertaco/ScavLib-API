using System;
using System.Collections.Generic;
using UnityEngine;

namespace ScavLib.shader.visibility
{
    /// <summary>
    /// Builds a fan mesh describing what is visible from a point, by casting rays in a
    /// full circle and stopping each at the first obstruction. This generalizes the
    /// game's line-of-sight approach — rays around the player, hits fed to a mask mesh —
    /// into a reusable baker that knows nothing about the world it queries.
    /// </summary>
    /// <remarks>
    /// The obstruction test is injected as a delegate, so the caller supplies whatever
    /// linecast their game exposes. The baker only turns hit points into geometry; it
    /// does not render, so the same result can drive a mask, a light volume, or a
    /// stencil.
    /// </remarks>
    public sealed class LineOfSightBaker
    {
        /// <summary>
        /// Tests a ray from <paramref name="from"/> toward <paramref name="to"/>. Returns
        /// <see langword="true"/> and sets <paramref name="hit"/> when something blocks
        /// the ray; returns <see langword="false"/> when the ray reaches <paramref name="to"/>.
        /// </summary>
        public delegate bool LinecastFn(Vector2 from, Vector2 to, out Vector2 hit);

        private readonly LinecastFn _linecast;
        private readonly List<Vector2> _points = new List<Vector2>();

        /// <summary>Number of rays cast around the circle. Higher is smoother and costlier.</summary>
        public int Resolution { get; set; } = 120;

        /// <summary>Maximum ray length when nothing is hit.</summary>
        public float FarDistance { get; set; } = 50f;

        /// <summary>Creates a baker driven by the supplied obstruction test.</summary>
        /// <param name="linecast">The world query used for every ray.</param>
        public LineOfSightBaker(LinecastFn linecast)
        {
            _linecast = linecast ?? throw new ArgumentNullException(nameof(linecast));
        }

        /// <summary>
        /// Recomputes the visible hit points around <paramref name="origin"/>. The
        /// returned list is reused between calls, so callers must consume it before the
        /// next bake.
        /// </summary>
        /// <param name="origin">The viewpoint to cast from.</param>
        /// <returns>Ordered boundary points, one per ray.</returns>
        public IReadOnlyList<Vector2> Bake(Vector2 origin)
        {
            _points.Clear();
            int rays = Mathf.Max(3, Resolution);

            for (int i = 0; i < rays; i++)
            {
                float angle = (float)i / rays * Mathf.PI * 2f;
                var dir = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                Vector2 target = origin + dir * FarDistance;

                _points.Add(_linecast(origin, target, out Vector2 hit) ? hit : target);
            }

            return _points;
        }
    }
}
