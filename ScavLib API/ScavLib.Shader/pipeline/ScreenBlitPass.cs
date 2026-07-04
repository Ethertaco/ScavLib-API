using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using ScavLib.shader.core;

namespace ScavLib.shader.pipeline
{
    /// <summary>
    /// The render pass that blits every enabled <see cref="ScreenPass"/> onto the
    /// camera color target, in order. Uses a single persistent temporary
    /// <see cref="RTHandle"/> and ping-pongs source → temp → source per pass, keeping
    /// allocation flat regardless of how many passes are registered.
    /// </summary>
    /// <remarks>
    /// Built on the RTHandle blit path (<see cref="Blitter"/> plus
    /// <see cref="RenderingUtils.ReAllocateIfNeeded"/>) rather than the older
    /// <c>RenderTargetIdentifier</c> overloads, so it stays on URP's supported surface.
    /// </remarks>
    internal sealed class ScreenBlitPass : ScriptableRenderPass
    {
        private RTHandle _temp;
        private static readonly int BlitTextureId = Shader.PropertyToID("_BlitTexture");

        internal void Dispose()
        {
            _temp?.Release();
            _temp = null;
        }

        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            IReadOnlyList<ScreenPass> passes = ScreenPassRegistry.OrderedEnabled();
            if (passes.Count == 0)
                return;

            RTHandle source = renderingData.cameraData.renderer.cameraColorTargetHandle;
            if (source == null || source.rt == null)
                return;

            RenderTextureDescriptor desc = renderingData.cameraData.cameraTargetDescriptor;
            desc.depthBufferBits = 0;
            desc.msaaSamples = 1;
            RenderingUtils.ReAllocateIfNeeded(ref _temp, desc, FilterMode.Bilinear,
                TextureWrapMode.Clamp, name: "_ScavLibScreenTemp");

            CommandBuffer cmd = CommandBufferPool.Get("ScavLib Screen Passes");

            for (int i = 0; i < passes.Count; i++)
            {
                Material mat = passes[i].Material;
                if (mat == null) continue;

                mat.SetTexture(BlitTextureId, source);

                Blitter.BlitCameraTexture(cmd, source, _temp, mat, 0);
                
                Blitter.BlitCameraTexture(cmd, _temp, source);
            }

            context.ExecuteCommandBuffer(cmd);
            cmd.Clear();
            CommandBufferPool.Release(cmd);
        }
    }
}
