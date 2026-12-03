using UnityEngine;
using UnityEngine.UI;

namespace ScavLib.gui.ugui
{
    // Colors used by window controls.
    public sealed partial class UguiTheme
    {
        // Theme colors
        public sealed class PaletteData
        {
            public readonly ColorBlock ButtonColors;
            public readonly Color TextPrimary;
            public readonly Color PanelTint;
            public readonly Color PanelFallbackBg;
            public readonly Color HeaderBg;
            public readonly Color BorderColor;
            public readonly Color SliderTrackTint;
            public readonly Color SliderTrackOutline;
            public readonly Color SliderFillTint;
            // Input field colors
            public readonly Color InputFieldBg;        // Input field background.
            public readonly Color InputPlaceholder;    // Placeholder text color.
            public readonly Color CloseButtonTint;     // Close button label color.
            // Dropdowns, tooltips and toggle groups
            /// <summary>Gets the tint of the dropdown arrow.</summary>
            public readonly Color DropdownArrowTint;
            /// <summary>Gets the solid fallback background color for a tooltip without a nine-slice sprite.</summary>
            public readonly Color TooltipBg;
            /// <summary>Gets the highlight color of a selected toggle group button.</summary>
            public readonly Color ToggleSelectedTint;

            public PaletteData(
                ColorBlock buttonColors, Color textPrimary, Color panelTint, Color panelFallbackBg,
                Color headerBg, Color borderColor, Color sliderTrackTint, Color sliderTrackOutline,
                Color sliderFillTint, Color inputFieldBg, Color inputPlaceholder, Color closeButtonTint,
                Color dropdownArrowTint, Color tooltipBg, Color toggleSelectedTint)
            {
                ButtonColors = buttonColors;
                TextPrimary = textPrimary;
                PanelTint = panelTint;
                PanelFallbackBg = panelFallbackBg;
                HeaderBg = headerBg;
                BorderColor = borderColor;
                SliderTrackTint = sliderTrackTint;
                SliderTrackOutline = sliderTrackOutline;
                SliderFillTint = sliderFillTint;
                InputFieldBg = inputFieldBg;
                InputPlaceholder = inputPlaceholder;
                CloseButtonTint = closeButtonTint;
                DropdownArrowTint = dropdownArrowTint;
                TooltipBg = tooltipBg;
                ToggleSelectedTint = toggleSelectedTint;
            }

            internal PaletteData CloneWithHeaderBg(Color headerBg)
            {
                return new PaletteData(
                    ButtonColors, TextPrimary, PanelTint, PanelFallbackBg,
                    headerBg, BorderColor, SliderTrackTint, SliderTrackOutline,
                    SliderFillTint, InputFieldBg, InputPlaceholder, CloseButtonTint,
                    DropdownArrowTint, TooltipBg, ToggleSelectedTint);
            }

            internal PaletteData CloneWithPanelColor(Color panelFallbackBg)
            {
                return new PaletteData(
                    ButtonColors, TextPrimary, PanelTint, panelFallbackBg,
                    panelFallbackBg, BorderColor, SliderTrackTint, SliderTrackOutline,
                    SliderFillTint, InputFieldBg, InputPlaceholder, CloseButtonTint,
                    DropdownArrowTint, TooltipBg, ToggleSelectedTint);
            }
        }
    }
}
