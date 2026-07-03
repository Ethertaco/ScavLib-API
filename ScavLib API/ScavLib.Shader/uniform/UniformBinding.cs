using System;
using UnityEngine;

namespace ScavLib.shader.uniform
{
    /// <summary>The material property type a <see cref="UniformBinding"/> writes.</summary>
    public enum UniformKind
    {
        /// <summary>A single float.</summary>
        Float,

        /// <summary>A four-component vector.</summary>
        Vector,

        /// <summary>An RGBA color.</summary>
        Color,

        /// <summary>A texture reference (bound once, not per frame).</summary>
        Texture
    }

    /// <summary>
    /// One shader property fed from a delegate. The property name is resolved to an
    /// id once via <see cref="Shader.PropertyToID"/> so the per-frame path avoids the
    /// string lookups the game's <c>SetFloat("_Name", ...)</c> calls pay every frame.
    /// </summary>
    public sealed class UniformBinding
    {
        /// <summary>Cached <see cref="Shader.PropertyToID"/> for the target property.</summary>
        public int PropertyId { get; }

        /// <summary>Which typed setter to use when applying.</summary>
        public UniformKind Kind { get; }

        private readonly Func<float> _float;
        private readonly Func<Vector4> _vector;
        private readonly Func<Color> _color;
        private readonly Texture _texture;

        private UniformBinding(string property, UniformKind kind,
                               Func<float> f, Func<Vector4> v, Func<Color> c, Texture t)
        {
            PropertyId = Shader.PropertyToID(property);
            Kind = kind;
            _float = f;
            _vector = v;
            _color = c;
            _texture = t;
        }

        /// <summary>Creates a per-frame float binding.</summary>
        public static UniformBinding Float(string property, Func<float> getter) =>
            new UniformBinding(property, UniformKind.Float, getter, null, null, null);

        /// <summary>Creates a per-frame vector binding.</summary>
        public static UniformBinding Vector(string property, Func<Vector4> getter) =>
            new UniformBinding(property, UniformKind.Vector, null, getter, null, null);

        /// <summary>Creates a per-frame color binding.</summary>
        public static UniformBinding Color(string property, Func<Color> getter) =>
            new UniformBinding(property, UniformKind.Color, null, null, getter, null);

        /// <summary>Creates a one-shot texture binding.</summary>
        public static UniformBinding Texture(string property, Texture texture) =>
            new UniformBinding(property, UniformKind.Texture, null, null, null, texture);

        /// <summary>Writes the current value into <paramref name="material"/>.</summary>
        public void Apply(Material material)
        {
            switch (Kind)
            {
                case UniformKind.Float:
                    material.SetFloat(PropertyId, _float());
                    break;
                case UniformKind.Vector:
                    material.SetVector(PropertyId, _vector());
                    break;
                case UniformKind.Color:
                    material.SetColor(PropertyId, _color());
                    break;
                case UniformKind.Texture:
                    if (_texture != null)
                        material.SetTexture(PropertyId, _texture);
                    break;
            }
        }
    }
}
