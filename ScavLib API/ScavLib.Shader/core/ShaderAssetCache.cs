using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;


namespace ScavLib.shader.core
{
    /// <summary>
    /// Loads and caches shaders from AssetBundles. Custom URP shaders cannot be found
    /// with <see cref="Shader.Find"/> in a shipped build — they get stripped unless a
    /// bundle keeps them and their keyword variants — so bundle loading is the only
    /// reliable path for a modder's own effect shaders.
    /// </summary>
    public static class ShaderAssetCache
    {
        private static readonly Dictionary<string, AssetBundle> Bundles =
            new Dictionary<string, AssetBundle>();

        private static readonly Dictionary<string, Shader> Shaders =
            new Dictionary<string, Shader>();

        /// <summary>
        /// Loads a shader from an AssetBundle, caching both the bundle and the shader.
        /// </summary>
        /// <param name="bundlePath">Absolute or plugin-relative path to the bundle.</param>
        /// <param name="shaderName">
        /// The shader's declared name (its <c>Shader "Path/Name"</c> string), which is
        /// the asset name used to load it out of the bundle.
        /// </param>
        /// <returns>The shader, or <see langword="null"/> if it could not be loaded.</returns>
        public static Shader Load(string bundlePath, string shaderName)
        {
            string key = bundlePath + "::" + shaderName;
            if (Shaders.TryGetValue(key, out Shader cached))
                return cached;

            if (!File.Exists(bundlePath))
                throw new FileNotFoundException($"AssetBundle file not found: '{bundlePath}'.");

            AssetBundle bundle = LoadBundle(bundlePath);
            if (bundle == null)
                throw new InvalidOperationException(
                    $"AssetBundle.LoadFromFile returned null for '{bundlePath}'. " +
                    $"Was it built for a different Unity/URP version, or already loaded by another mod?");

            Shader shader = null;

            // Primary path: match by the shader's declared name (its `Shader "Path/Name"` string),
            // which is what a manifest author naturally writes.
            Shader[] all = bundle.LoadAllAssets<Shader>();
            foreach (Shader s in all)
            {
                if (s != null && s.name == shaderName)
                {
                    shader = s;
                    break;
                }
            }

            // Fallback: treat the argument as an asset name / path instead.
            if (shader == null)
                shader = bundle.LoadAsset<Shader>(shaderName);

            if (shader == null)
            {
                var declared = new List<string>();
                foreach (Shader s in all)
                    if (s != null) declared.Add(s.name);
                throw new InvalidOperationException(
                    $"Shader '{shaderName}' not found in bundle '{Path.GetFileName(bundlePath)}'. " +
                    $"Declared shader names present: [{string.Join(", ", declared)}].");
            }

            Shaders[key] = shader;
            return shader;
        }

        private static AssetBundle LoadBundle(string bundlePath)
        {
            if (Bundles.TryGetValue(bundlePath, out AssetBundle cached))
                return cached;

            if (!File.Exists(bundlePath))
                return null;

            AssetBundle bundle = AssetBundle.LoadFromFile(bundlePath);
            if (bundle != null)
                Bundles[bundlePath] = bundle;
            return bundle;
        }
    }
}
