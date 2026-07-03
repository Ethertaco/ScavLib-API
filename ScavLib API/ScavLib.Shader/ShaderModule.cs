using ScavLib.bootstrap;
using ScavLib.shader.pipeline;
using UnityEngine.SceneManagement;

namespace ScavLib.shader
{
    /// <summary>
    /// Entry point for ScavLib's shader module. Discovered and initialized by the
    /// core's module host through <see cref="IScavLibModule"/>; the core never
    /// references a shader type directly.
    /// </summary>
    /// <remarks>
    /// Init wires up the two runtime pieces the library needs — the render feature
    /// injected into URP, and the per-frame uniform driver — behind the same
    /// try/catch + <see cref="ScavLibModuleContext.ReportStatus"/> shape the other
    /// modules use, so a failure in either surfaces in the diagnostics table without
    /// taking the module down. Both are established on the first scene load, because
    /// the URP pipeline asset and camera are only reliably present by then.
    /// </remarks>
    public sealed class ShaderModule : IScavLibModule
    {
        /// <inheritdoc/>
        public string Name => "Shader";

        /// <inheritdoc/>
        public int Order => 100; // after core infrastructure (0), alongside other feature modules

        private static bool _initialized;
        private ScavLibModuleContext _ctx;

        /// <inheritdoc/>
        public void Init(ScavLibModuleContext ctx)
        {
            if (_initialized) return;
            _initialized = true;
            _ctx = ctx;

            // The pipeline asset and a live camera are only dependable once a scene is
            // up, so defer the actual wiring to the first scene-load callback.
            SceneManager.sceneLoaded += OnFirstSceneLoaded;
        }

        private void OnFirstSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            SceneManager.sceneLoaded -= OnFirstSceneLoaded;
            _ctx.Log.LogInfo($"[ScavLib] First scene '{scene.name}' loaded — wiring shader pipeline.");
            InjectRenderFeature();
            SpawnDriver();
        }

        private void InjectRenderFeature()
        {
            try
            {
                bool ok = RenderFeatureInjector.TryInject(out string error);
                _ctx.ReportStatus("ScavLibRenderFeature", ok, error);
                if (!ok)
                {
                    _ctx.Log.LogError(
                        $"[ScavLib] Screen-pass render feature could not be injected: {error}. " +
                        $"Registered passes will not render, but the rest of ScavLib continues.");
                }
            }
            catch (System.Exception ex)
            {
                _ctx.ReportStatus("ScavLibRenderFeature", false, ex.Message);
                _ctx.Log.LogError($"[ScavLib] Render feature injection threw: {ex.Message}.");
            }
        }

        private void SpawnDriver()
        {
            try
            {
                ScreenPassDriver.EnsureSpawned();
                _ctx.ReportStatus("ScreenPassDriver", true);
            }
            catch (System.Exception ex)
            {
                _ctx.ReportStatus("ScreenPassDriver", false, ex.Message);
                _ctx.Log.LogError($"[ScavLib] Failed to spawn screen-pass driver: {ex.Message}.");
            }
        }
    }
}
