using UnityEngine;
using ScavLib.shader.core;

namespace ScavLib.shader
{
    /// <summary>
    /// The per-frame pump that pushes uniforms into every registered pass before the
    /// render loop issues the blit. Spawned once and kept alive across scenes, in the
    /// same <c>EnsureSpawned</c> idiom the UI module's hosts use.
    /// </summary>
    /// <remarks>
    /// The driver deliberately owns no effect logic: it only ticks the registry. The
    /// render feature reads the same registry to know what to blit, so uniform updates
    /// and rendering stay in step without the two referencing each other.
    /// </remarks>
    public sealed class ScreenPassDriver : MonoBehaviour
    {
        private static ScreenPassDriver _instance;

        /// <summary>
        /// Creates the driver GameObject if it does not exist yet. Idempotent, so it is
        /// safe to call from both module init and scene-load callbacks.
        /// </summary>
        public static void EnsureSpawned()
        {
            if (_instance != null)
                return;

            var go = new GameObject("ScavLibScreenPassDriver");
            DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            _instance = go.AddComponent<ScreenPassDriver>();
        }

        private void LateUpdate()
        {
            // LateUpdate so gameplay state the bindings read has settled for the frame
            // before uniforms are pushed and the render loop runs.
            ScreenPassRegistry.TickAll(Time.deltaTime);
        }
    }
}