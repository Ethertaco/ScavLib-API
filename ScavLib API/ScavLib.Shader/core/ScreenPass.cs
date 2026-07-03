using System.Collections.Generic;
using UnityEngine;
using ScavLib.shader.uniform;

namespace ScavLib.shader.core
{
    /// <summary>
    /// A single full-screen effect: one <see cref="Material"/> plus the uniform
    /// bindings that feed it. Passes are ordered and individually toggleable, mirroring
    /// the game's split into its main / damage / blur / bonus screen materials.
    /// </summary>
    public sealed class ScreenPass
    {
        private readonly List<UniformBinding> _bindings = new List<UniformBinding>();
        private readonly List<SmoothedValue> _smoothed = new List<SmoothedValue>();

        /// <summary>Stable identifier, unique across the registry.</summary>
        public string Id { get; }

        /// <summary>The material blitted onto the camera color target.</summary>
        public Material Material { get; }

        /// <summary>Lower runs earlier in the blit chain.</summary>
        public int Order { get; }

        /// <summary>When <see langword="false"/> the pass is skipped by the blit chain.</summary>
        public bool Enabled { get; set; } = true;

        internal ScreenPass(string id, Material material, int order,
                            List<UniformBinding> bindings, List<SmoothedValue> smoothed)
        {
            Id = id;
            Material = material;
            Order = order;
            _bindings.AddRange(bindings);
            _smoothed.AddRange(smoothed);
        }

        /// <summary>
        /// Advances smoothed values and writes every binding into the material. Called
        /// once per frame by the driver, before rendering issues the blit.
        /// </summary>
        /// <param name="deltaTime">Frame delta for the smoothed values.</param>
        public void Apply(float deltaTime)
        {
            if (Material == null)
                return;

            for (int i = 0; i < _smoothed.Count; i++)
                _smoothed[i].Tick(deltaTime);

            for (int i = 0; i < _bindings.Count; i++)
                _bindings[i].Apply(Material);
        }
    }
}
