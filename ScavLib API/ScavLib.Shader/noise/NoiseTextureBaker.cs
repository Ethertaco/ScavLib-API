using System;
using UnityEngine;

namespace ScavLib.shader.noise
{
    /// <summary>
    /// Bakes CPU noise into a <see cref="Texture2D"/> that can be fed to a screen pass
    /// via <see cref="core.ScreenPassBuilder.BindTexture"/>. Wraps the game's
    /// <see cref="FastNoiseLite"/> so effects such as distortion, clouds, dissolve, or
    /// water can sample coherent noise without generating it in the shader.
    /// </summary>
    /// <remarks>
    /// This is a pure baking utility: it neither registers passes nor loads assets. The
    /// caller decides when to bake and where the result goes. A fixed
    /// <see cref="NoiseConfig.Seed"/> yields a reproducible texture, mirroring how the
    /// game seeds its own random shader inputs.
    /// </remarks>
    public static class NoiseTextureBaker
    {
        /// <summary>Parameters controlling a single bake.</summary>
        public struct NoiseConfig
        {
            /// <summary>Texture width in pixels.</summary>
            public int Width;

            /// <summary>Texture height in pixels.</summary>
            public int Height;

            /// <summary>Seed for the underlying generator; equal seeds bake equal textures.</summary>
            public int Seed;

            /// <summary>Base sampling frequency; larger values pack more detail per pixel.</summary>
            public float Frequency;

            /// <summary>Noise algorithm.</summary>
            public FastNoiseLite.NoiseType NoiseType;

            /// <summary>Fractal layering applied on top of the base noise.</summary>
            public FastNoiseLite.FractalType FractalType;

            /// <summary>Octave count when <see cref="FractalType"/> is a fractal mode.</summary>
            public int Octaves;

            /// <summary>
            /// When <see langword="true"/>, the texture tiles seamlessly by sampling the
            /// noise on a torus, at some extra cost. Useful for scrolling effects.
            /// </summary>
            public bool Seamless;

            /// <summary>A reasonable starting configuration for a 256×256 tiling fBm texture.</summary>
            public static NoiseConfig Default => new NoiseConfig
            {
                Width = 256,
                Height = 256,
                Seed = 1337,
                Frequency = 0.02f,
                NoiseType = FastNoiseLite.NoiseType.OpenSimplex2,
                FractalType = FastNoiseLite.FractalType.FBm,
                Octaves = 3,
                Seamless = true
            };
        }

        /// <summary>
        /// Bakes a single-channel noise texture. Values are mapped from the generator's
        /// [-1, 1] range into a grayscale [0, 1] texture.
        /// </summary>
        /// <param name="config">Bake parameters.</param>
        /// <returns>A new readable <see cref="Texture2D"/> owned by the caller.</returns>
        public static Texture2D Bake(NoiseConfig config)
        {
            if (config.Width <= 0 || config.Height <= 0)
                throw new ArgumentException("Noise texture dimensions must be positive.");

            var noise = new FastNoiseLite(config.Seed);
            noise.SetFrequency(config.Frequency);
            noise.SetNoiseType(config.NoiseType);
            noise.SetFractalType(config.FractalType);
            noise.SetFractalOctaves(Mathf.Max(1, config.Octaves));

            var texture = new Texture2D(config.Width, config.Height, TextureFormat.R8, false)
            {
                wrapMode = config.Seamless ? TextureWrapMode.Repeat : TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            var pixels = new Color32[config.Width * config.Height];
            for (int y = 0; y < config.Height; y++)
            {
                for (int x = 0; x < config.Width; x++)
                {
                    float value = config.Seamless
                        ? SampleSeamless(noise, x, y, config.Width, config.Height)
                        : noise.GetNoise(x, y);

                    // FastNoiseLite returns roughly [-1, 1]; remap to a 0-255 gray byte.
                    byte g = (byte)Mathf.Clamp(Mathf.RoundToInt((value * 0.5f + 0.5f) * 255f), 0, 255);
                    pixels[y * config.Width + x] = new Color32(g, g, g, 255);
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            return texture;
        }

        /// <summary>
        /// Samples noise on a torus so opposite edges match, by treating the pixel grid
        /// as two circles and feeding 4D-equivalent coordinates through the 2D generator.
        /// </summary>
        private static float SampleSeamless(FastNoiseLite noise, int x, int y, int width, int height)
        {
            float u = (float)x / width;
            float v = (float)y / height;

            // Map to angles and sample on the circumference of two circles; the radius
            // keeps the frequency comparable to the non-tiling path.
            const float radius = 8f;
            float nx = Mathf.Cos(u * Mathf.PI * 2f) * radius;
            float ny = Mathf.Sin(u * Mathf.PI * 2f) * radius;
            float nz = Mathf.Cos(v * Mathf.PI * 2f) * radius;
            float nw = Mathf.Sin(v * Mathf.PI * 2f) * radius;

            // Combine the two circular coordinates into a single 2D lookup so the result
            // wraps on both axes. Averaging two offset samples keeps it isotropic enough.
            float a = noise.GetNoise(nx + nz, ny + nw);
            float b = noise.GetNoise(nx - nz, ny - nw);
            return (a + b) * 0.5f;
        }
    }
}
