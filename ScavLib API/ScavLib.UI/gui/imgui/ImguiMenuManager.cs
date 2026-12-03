using System.Collections.Generic;
using UnityEngine;
using Input = UnityEngine.Input;

namespace ScavLib.gui.imgui
{
    /// <summary>
    /// Manages all registered ImguiWindow instances.
    /// Rendering is handled by ImguiMenuRenderer, which lives on a
    /// DontDestroyOnLoad host so menus work in both main menu and in-game.
    /// </summary>
    public class ImguiMenuManager
    {
        // Singleton

        public static ImguiMenuManager Instance { get; private set; }

        internal static void EnsureInstance()
        {
            if (Instance != null) return;
            Instance = new ImguiMenuManager();
            ScavLibPlugin.Log.LogInfo("[ImguiMenuManager] Instance created.");
        }

        // Internal state

        private readonly List<ImguiWindow> _windows = new List<ImguiWindow>();
        private int _nextWindowId = 9000;

        private ImguiMenuManager() { }

        // Public API

        /// <summary>
        /// Register an ImguiWindow to be managed by ScavLib.
        /// Windows are rendered in ascending Layer order (lower Layer = on top).
        /// Call this in your plugin's Awake().
        /// </summary>
        public static void Register(ImguiWindow window)
        {
            EnsureInstance();
            window.Initialize(Instance._nextWindowId++);

            int insertAt = Instance._windows.Count;
            for (int i = 0; i < Instance._windows.Count; i++)
            {
                if (window.Layer < Instance._windows[i].Layer)
                {
                    insertAt = i;
                    break;
                }
            }
            Instance._windows.Insert(insertAt, window);

            ScavLibPlugin.Log.LogInfo(
                $"[ImguiMenuManager] Registered window: '{window.Title}' (Layer={window.Layer})");
        }

        // Called by ImguiMenuRenderer

        // skip non-menu windows when not in game.
        internal void DoUpdate()
        {
            if (ConsoleScript.instance != null && ConsoleScript.instance.active) return;

            bool inGame = PlayerCamera.main != null;

            foreach (var window in _windows)
            {
                if (!inGame && !window.ShowInMenu) continue;
                if (window.ToggleKey != KeyCode.None && Input.GetKeyDown(window.ToggleKey))
                    window.Toggle();
            }
        }

        // skip non-menu windows when not in game.
        internal void DoOnGUI()
        {
            bool inGame = PlayerCamera.main != null;

            foreach (var window in _windows)
            {
                if (!inGame && !window.ShowInMenu) continue;
                window.OnGUI();
            }
        }

        // Legacy Init() — kept for source compatibility

        internal static void Init()
        {
            ScavLibPlugin.Log.LogInfo(
                "[ImguiMenuManager] Init() called (renderer attaches on ConsoleScript.Awake).");
        }
    }
}
