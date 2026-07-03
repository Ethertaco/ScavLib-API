using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ScavLib.shader.pipeline
{
    /// <summary>
    /// Adds a <see cref="ScavLibRenderFeature"/> to the active URP renderer at runtime.
    /// URP expects features to be authored on a <see cref="ScriptableRendererData"/>
    /// asset in the editor; a mod cannot do that, so this reflects into the pipeline
    /// asset's private renderer-data list and appends the feature there.
    /// </summary>
    /// <remarks>
    /// This is the most version-sensitive part of the library: the private field names
    /// (<c>m_RendererDataList</c>, <c>m_RendererFeatures</c>) are URP internals. Every
    /// step is guarded and reported, so a failure disables screen passes without taking
    /// the rest of the module down.
    /// </remarks>
    internal static class RenderFeatureInjector
    {
        private static ScavLibRenderFeature _feature;
        private static bool _injected;

        /// <summary>
        /// Attempts injection now, and retries on pipeline changes. Safe to call more
        /// than once; injection only happens if the feature is not already present.
        /// </summary>
        /// <returns><see langword="true"/> if the feature is present after the call.</returns>
        internal static bool TryInject(out string error)
        {
            error = null;
            try
            {
                if (_injected)
                    return true;

                var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                if (asset == null)
                {
                    error = "Active render pipeline is not URP.";
                    return false;
                }

                ScriptableRendererData[] dataList = GetRendererDataList(asset);
                if (dataList == null || dataList.Length == 0)
                {
                    error = "Could not reach the URP renderer-data list.";
                    return false;
                }

                if (_feature == null)
                {
                    _feature = ScriptableObject.CreateInstance<ScavLibRenderFeature>();
                    _feature.name = "ScavLibRenderFeature";
                    _feature.Create();
                }

                bool addedAny = false;
                foreach (ScriptableRendererData data in dataList)
                {
                    if (data == null)
                        continue;

                    List<ScriptableRendererFeature> features = GetFeatureList(data);
                    if (features == null)
                        continue;

                    if (features.Exists(f => f is ScavLibRenderFeature))
                    {
                        addedAny = true;
                        continue;
                    }

                    features.Add(_feature);
                    data.SetDirty();
                    addedAny = true;
                }

                _injected = addedAny;
                if (!addedAny)
                    error = "No renderer-data accepted the feature.";
                return addedAny;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static ScriptableRendererData[] GetRendererDataList(UniversalRenderPipelineAsset asset)
        {
            FieldInfo field = typeof(UniversalRenderPipelineAsset).GetField(
                "m_RendererDataList", BindingFlags.Instance | BindingFlags.NonPublic);
            return field?.GetValue(asset) as ScriptableRendererData[];
        }

        private static List<ScriptableRendererFeature> GetFeatureList(ScriptableRendererData data)
        {
            FieldInfo field = typeof(ScriptableRendererData).GetField(
                "m_RendererFeatures", BindingFlags.Instance | BindingFlags.NonPublic);
            return field?.GetValue(data) as List<ScriptableRendererFeature>;
        }
    }
}
