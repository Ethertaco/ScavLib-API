using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace ScavLib.gui.ugui
{
    /// <summary>Hosts uGUI rendering in the main menu and gameplay scenes.</summary>
    /// <remarks>
    /// GuiModule creates the host on the first scene load. Its top-level overlay canvas keeps
    /// the UI root and mod windows alive across scene changes and draws them above the game UI.
    /// </remarks>
    internal class UguiHost : MonoBehaviour
    {
        internal static UguiHost Instance { get; private set; }
        internal RectTransform UiRoot { get; private set; }

        private Canvas _overlayCanvas;

        /// <summary>Creates the persistent uGUI host if needed.</summary>
        internal static void EnsureSpawned()
        {
            if (Instance != null) return;

            var go = new GameObject("ScavLibUgui_Host");
            Object.DontDestroyOnLoad(go);
            go.AddComponent<UguiHost>();

            ScavLibPlugin.Log.LogInfo(
                "[ScavLib.Ugui.Host] Host spawned (eager, from ScavLibPlugin.Awake).");
        }

        private void Awake()
        {
            Instance = this;
            UguiFontManager.Initialize();

            EnsureOverlayCanvas();
            EnsureRootObject();

            // Initialize the shared tooltip and dropdown layer after UiRoot is ready.
            // The layer also initializes on first use if the host has not created it.
            // Creating it here avoids a one-frame delay on the first tooltip or dropdown.
            UguiOverlayLayer.EnsureInitialized();
        }


        private void Update()
        {
            // Restore the overlay canvas and UI root if Unity destroys them.
            EnsureOverlayCanvas();
            EnsureRootObject();

            // When the game canvas becomes available, resolve its fonts once.
            // Keep rendering on the persistent overlay canvas.
            if (PlayerCamera.main != null && PlayerCamera.main.mainCanvas != null)
                UguiFontManager.EnsurePrimaryResolved();

            if (ConsoleScript.instance != null && ConsoleScript.instance.active)
                return;

            UguiWindowBase.UpdateAll();
        }

        /// <summary>
        /// Creates or rebuilds the persistent top-level overlay canvas.
        /// The canvas survives scene changes through DontDestroyOnLoad.
        /// </summary>
        private void EnsureOverlayCanvas()
        {
            // Unity's null check detects a destroyed object and allows reconstruction.
            if (_overlayCanvas != null) return;

            var canvasGo = new GameObject("ScavLibUgui_OverlayCanvas");
            canvasGo.layer = LayerMask.NameToLayer("UI");
            Object.DontDestroyOnLoad(canvasGo);   // Keep the canvas at the top level so it can persist on its own.

            _overlayCanvas = canvasGo.AddComponent<Canvas>();
            _overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            // Use a sorting order above the gameplay HUD.
            // A single overlay handles menu and in-game windows.
            _overlayCanvas.sortingOrder = 32760;

            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            canvasGo.AddComponent<GraphicRaycaster>();

            // Invalidate the old UiRoot when the overlay canvas is rebuilt.
            UiRoot = null;
        }

        /// <summary>
        /// Creates UiRoot as a child of the persistent overlay canvas.
        /// Its parent survives scene changes through DontDestroyOnLoad.
        /// The root and its windows stay available as scenes unload.
        /// </summary>
        private void EnsureRootObject()
        {
            if (UiRoot != null && UiRoot.parent != null) return;

            // Ensure the overlay canvas exists first.
            if (_overlayCanvas == null) EnsureOverlayCanvas();

            if (UiRoot == null)
            {
                var rootGo = new GameObject("ScavLibUgui_UiRoot");
                rootGo.layer = LayerMask.NameToLayer("UI");
                Object.DontDestroyOnLoad(rootGo);   // Persist the fallback root if the overlay is unavailable.

                UiRoot = rootGo.AddComponent<RectTransform>();
                UiRoot.anchorMin = Vector2.zero;
                UiRoot.anchorMax = Vector2.one;
                UiRoot.offsetMin = Vector2.zero;
                UiRoot.offsetMax = Vector2.zero;
            }

            // Use the same persistent overlay in the main menu and in gameplay.
            UiRoot.SetParent(_overlayCanvas.transform, false);
            UiRoot.localScale = Vector3.one;
            UiRoot.anchorMin = Vector2.zero;
            UiRoot.anchorMax = Vector2.one;
            UiRoot.offsetMin = Vector2.zero;
            UiRoot.offsetMax = Vector2.zero;
            UiRoot.SetAsLastSibling();
        }

        internal TMP_FontAsset PrimaryFont => UguiFontManager.PrimaryFont;
    }
}
