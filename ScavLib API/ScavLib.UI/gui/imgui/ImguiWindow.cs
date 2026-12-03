using UnityEngine;

namespace ScavLib.gui.imgui
{
    /// <summary>Base class for a ScavLib-managed IMGUI window.</summary>
    /// <remarks>Override <see cref="DrawContent"/> to render the window's immediate-mode controls.</remarks>
    /// <example>
    /// <code>
    /// public sealed class MyMenu : ImguiWindow
    /// {
    ///     public override string Title => "My Mod Menu";
    ///     public override KeyCode ToggleKey => KeyCode.F5;
    ///
    ///     protected override void DrawContent()
    ///     {
    ///         ImguiMenuBuilder.Label("My Mod is ready.");
    ///     }
    /// }
    /// </code>
    /// </example>
    public abstract class ImguiWindow
    {
        /// <summary>Window title shown in the title bar.</summary>
        public abstract string Title { get; }

        /// <summary>Key to toggle this window on/off. Set to KeyCode.None to disable.</summary>
        public virtual KeyCode ToggleKey => KeyCode.None;

        /// <summary>Initial window width in pixels.</summary>
        public virtual float Width => 300f;

        /// <summary>
        /// Initial window height in pixels.
        /// Set to 0 (default) to enable auto-height: the window expands
        /// and shrinks based on its content each frame.
        /// </summary>
        public virtual float Height => 0f;

        /// <summary>Initial screen position. Defaults to roughly center of screen.</summary>
        public virtual Vector2 InitialPosition => new Vector2(
            (Screen.width - Width) / 2f,
            (Screen.height - 400f) / 2f);

        /// <summary>
        /// Rendering layer. Lower value = rendered on top of higher-value windows.
        /// Default is 0. Use negative values (e.g. -100) for high-priority overlays.
        /// </summary>
        public virtual int Layer => 0;

        /// <summary>
        /// If true, this window is also active in the main menu (no PlayerCamera).
        /// Default false — most windows depend on game state and should stay in-game only.
        /// </summary>
        public virtual bool ShowInMenu => false;

        /// <summary>Whether the window is currently visible.</summary>
        public bool IsVisible { get; private set; } = false;

        internal Rect WindowRect;
        private bool _initialized = false;
        private int _windowId;

        private bool AutoHeight => Height <= 0f;

        internal void Initialize(int windowId)
        {
            _windowId = windowId;
            float initialHeight = AutoHeight ? 0f : Height;
            WindowRect = new Rect(InitialPosition.x, InitialPosition.y, Width, initialHeight);
            _initialized = true;
        }

        /// <summary>Show the window.</summary>
        public void Show()
        {
            if (IsVisible) return;
            IsVisible = true;
            OnShow();
        }

        /// <summary>Hide the window.</summary>
        public void Hide()
        {
            if (!IsVisible) return;
            IsVisible = false;
            OnHide();
        }

        /// <summary>Toggle window visibility.</summary>
        public void Toggle()
        {
            if (IsVisible) Hide();
            else Show();
        }

        /// <summary>
        /// Called when the window becomes visible.
        /// Override to run logic on open (e.g. freeze time).
        /// </summary>
        protected virtual void OnShow() { }

        /// <summary>
        /// Called when the window is hidden.
        /// Override to run logic on close (e.g. restore time scale).
        /// </summary>
        protected virtual void OnHide() { }

        internal void OnGUI()
        {
            if (!IsVisible || !_initialized) return;

            if (AutoHeight)
            {
                WindowRect = GUILayout.Window(
                    _windowId,
                    WindowRect,
                    DrawWindow,
                    Title,
                    GUILayout.Width(Width),
                    GUILayout.ExpandHeight(true));
            }
            else
            {
                WindowRect = GUILayout.Window(
                    _windowId,
                    WindowRect,
                    DrawWindow,
                    Title,
                    GUILayout.Width(Width),
                    GUILayout.Height(Height));
            }
        }

        private void DrawWindow(int _)
        {
            DrawContent();
            GUI.DragWindow(new Rect(0, 0, Width, 20f));
        }

        /// <summary>
        /// Implement this to draw your window's content.
        /// Use ImguiMenuBuilder methods for controls.
        /// </summary>
        protected abstract void DrawContent();
    }
}
