using UnityEngine;

namespace ScavLib.gui.imgui
{
    /// <summary>
    /// Static helper methods for drawing IMGUI controls inside an ImguiWindow.
    /// All methods must be called from within DrawContent().
    /// </summary>
    public static class ImguiMenuBuilder
    {
        /// <summary>
        /// Draws a clickable button.
        /// Returns true if clicked this frame.
        /// </summary>
        public static bool Button(string label)
        {
            return GUILayout.Button(label);
        }

        /// <summary>
        /// Draws a toggle (checkbox).
        /// Returns the new value after interaction.
        /// </summary>
        public static bool Toggle(string label, bool value)
        {
            return GUILayout.Toggle(value, label);
        }

        /// <summary>
        /// Draws a horizontal slider.
        /// Returns the new value after interaction.
        /// </summary>
        public static float Slider(string label, float value, float min, float max)
        {
            GUILayout.Label($"{label}: {value:F2}");
            return GUILayout.HorizontalSlider(value, min, max);
        }

        /// <summary>
        /// Draws a slider bound to a BepInEx ConfigEntry.
        /// Automatically reads and writes the config value.
        /// </summary>
        public static void SliderConfig(string label,
            BepInEx.Configuration.ConfigEntry<float> entry, float min, float max)
        {
            entry.Value = Slider(label, entry.Value, min, max);
        }

        /// <summary>
        /// Draws a toggle bound to a BepInEx ConfigEntry.
        /// </summary>
        public static void ToggleConfig(string label,
            BepInEx.Configuration.ConfigEntry<bool> entry)
        {
            entry.Value = Toggle(label, entry.Value);
        }

        /// <summary>Draws a non-interactive text label.</summary>
        public static void Label(string text)
        {
            GUILayout.Label(text);
        }

        /// <summary>Draws a horizontal separator line.</summary>
        public static void Separator()
        {
            GUILayout.Box("", GUILayout.ExpandWidth(true), GUILayout.Height(1f));
        }

        /// <summary>Draws vertical empty space.</summary>
        public static void Space(float pixels = 8f)
        {
            GUILayout.Space(pixels);
        }

        /// <summary>
        /// Begins a horizontal layout group.
        /// Must be paired with EndHorizontal().
        /// </summary>
        public static void BeginHorizontal() => GUILayout.BeginHorizontal();

        /// <summary>Ends a horizontal layout group.</summary>
        public static void EndHorizontal() => GUILayout.EndHorizontal();

        /// <summary>
        /// Begins a scrollable area.
        /// Must be paired with EndScroll().
        /// </summary>
        /// <param name="scrollPos">Current scroll position, pass by ref.</param>
        public static void BeginScroll(ref Vector2 scrollPos)
        {
            scrollPos = GUILayout.BeginScrollView(scrollPos);
        }

        /// <summary>Ends a scrollable area.</summary>
        public static void EndScroll() => GUILayout.EndScrollView();
    }
}
