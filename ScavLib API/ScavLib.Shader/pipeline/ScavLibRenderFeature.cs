using UnityEngine.Rendering.Universal;
using ScavLib.shader.core;

namespace ScavLib.shader.pipeline
{
    /// <summary>
    /// The renderer feature that hosts <see cref="ScreenBlitPass"/>. It is instantiated
    /// and injected at runtime by <see cref="RenderFeatureInjector"/> rather than being
    /// authored on a renderer-data asset, since a mod has no editor asset to edit.
    /// </summary>
    public sealed class ScavLibRenderFeature : ScriptableRendererFeature
    {
        private ScreenBlitPass _pass;

        /// <inheritdoc/>
        public override void Create()
        {
            _pass = new ScreenBlitPass
            {
                // After post so screen effects sit on the final image, matching where
                // the game's own screen materials run.
                renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing
            };
        }

        /// <inheritdoc/>
        public override void AddRenderPasses(ScriptableRenderer renderer,
            ref RenderingData renderingData)
        {
            if (!ScreenPassRegistry.HasEnabledPasses)
                return;

            // The source is read from renderingData inside Execute via the RTHandle path,
            // so no ConfigureInput/target wiring is needed here.
            renderer.EnqueuePass(_pass);
        }

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            _pass?.Dispose();
        }
    }
}