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

            AssetBundle bundle = LoadBundle(bundlePath);
            if (bundle == null)
                return null;

            Shader shader = bundle.LoadAsset<Shader>(shaderName);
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
