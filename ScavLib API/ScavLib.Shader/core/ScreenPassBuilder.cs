using System;
using System.Collections.Generic;
using UnityEngine;
using ScavLib.shader.uniform;

namespace ScavLib.shader.core
{
    /// <summary>
    /// Fluent builder for a <see cref="ScreenPass"/>, in the same declarative style as
    /// the library's other builders. A pass is defined by its shader/material source,
    /// its order in the chain, and its uniform bindings, then committed with
    /// <see cref="Register"/>.
    /// </summary>
    public sealed class ScreenPassBuilder
    {
        private readonly string _id;
        private Material _material;
        private int _order;
        private readonly List<UniformBinding> _bindings = new List<UniformBinding>();
        private readonly List<SmoothedValue> _smoothed = new List<SmoothedValue>();

        private ScreenPassBuilder(string id)
        {
            _id = id;
        }

        /// <summary>Starts a new pass definition under a unique id.</summary>
        public static ScreenPassBuilder Create(string id)
        {
            if (string.IsNullOrEmpty(id))
                throw new ArgumentException("Pass id must be non-empty.", nameof(id));
            return new ScreenPassBuilder(id);
        }

        /// <summary>Sets the blit order; lower runs earlier. Defaults to 0.</summary>
        public ScreenPassBuilder Order(int order)
        {
            _order = order;
            return this;
        }

        /// <summary>
        /// Loads the pass shader from an AssetBundle and wraps it in a fresh material.
        /// This is the recommended path for a modder's own effect shaders.
        /// </summary>
        /// <param name="bundlePath">Path to the bundle holding the shader.</param>
        /// <param name="shaderName">The shader's declared name.</param>
        public ScreenPassBuilder WithShaderFromBundle(string bundlePath, string shaderName)
        {
            Shader shader = ShaderAssetCache.Load(bundlePath, shaderName);
            if (shader == null)
                throw new InvalidOperationException(
                    $"Shader '{shaderName}' could not be loaded from bundle '{bundlePath}'.");
            _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            return this;
        }

        /// <summary>
        /// Uses a material the modder already owns — e.g. one built from a game shader
        /// they only want to re-parameterize rather than replace.
        /// </summary>
        public ScreenPassBuilder WithExistingMaterial(Material material)
        {
            _material = material ?? throw new ArgumentNullException(nameof(material));
            return this;
        }

        /// <summary>Binds a float property fed from <paramref name="getter"/> each frame.</summary>
        public ScreenPassBuilder Bind(string property, Func<float> getter)
        {
            _bindings.Add(UniformBinding.Float(property, getter));
            return this;
        }

        /// <summary>Binds a vector property fed from <paramref name="getter"/> each frame.</summary>
        public ScreenPassBuilder BindVector(string property, Func<Vector4> getter)
        {
            _bindings.Add(UniformBinding.Vector(property, getter));
            return this;
        }

        /// <summary>Binds a color property fed from <paramref name="getter"/> each frame.</summary>
        public ScreenPassBuilder BindColor(string property, Func<Color> getter)
        {
            _bindings.Add(UniformBinding.Color(property, getter));
            return this;
        }

        /// <summary>Binds a texture once at registration time.</summary>
        public ScreenPassBuilder BindTexture(string property, Texture texture)
        {
            _bindings.Add(UniformBinding.Texture(property, texture));
            return this;
        }

        /// <summary>
        /// Binds a float property to a <see cref="SmoothedValue"/> so it eases toward
        /// <paramref name="getter"/> instead of snapping. Reproduces the game's
        /// per-uniform smoothing without the caller managing the state field.
        /// </summary>
        /// <param name="property">Target shader property.</param>
        /// <param name="getter">Supplies the raw target value.</param>
        /// <param name="rate">Ease speed.</param>
        /// <param name="mode">Easing style.</param>
        /// <param name="unscaledTime">Ease on unscaled time when true.</param>
        public ScreenPassBuilder BindSmoothed(string property, Func<float> getter, float rate,
                                              SmoothedValue.Mode mode = SmoothedValue.Mode.Lerp,
                                              bool unscaledTime = false)
        {
            var sv = new SmoothedValue(getter, rate, mode, unscaledTime);
            _smoothed.Add(sv);
            _bindings.Add(UniformBinding.Float(property, () => sv.Current));
            return this;
        }

        /// <summary>Applies an <see cref="IUniformProvider"/>'s bindings to this pass.</summary>
        public ScreenPassBuilder Use(IUniformProvider provider)
        {
            provider?.Contribute(this);
            return this;
        }

        /// <summary>
        /// Finalizes the pass and adds it to <see cref="ScreenPassRegistry"/>.
        /// </summary>
        /// <returns>The built pass, so the caller can toggle it later.</returns>
        public ScreenPass Register()
        {
            if (_material == null)
                throw new InvalidOperationException(
                    $"Pass '{_id}' has no material; call WithShaderFromBundle or WithExistingMaterial.");

            var pass = new ScreenPass(_id, _material, _order, _bindings, _smoothed);
            ScreenPassRegistry.Register(pass);
            return pass;
        }
    }
}
