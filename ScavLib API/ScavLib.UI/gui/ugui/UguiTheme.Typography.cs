namespace ScavLib.gui.ugui
{
    // Font sizes and other text settings.
    public sealed partial class UguiTheme
    {
        // Fonts and sizes
        public sealed class TypographyData
        {
            public readonly float BodyFontSize;
            public readonly float TitleFontSize;
            public readonly float SliderLabelFontSize;
            public readonly string[] PrimaryFontHints;
            public readonly string[] FallbackFontHints;

            public TypographyData(
                float bodyFontSize, float titleFontSize, float sliderLabelFontSize,
                string[] primaryFontHints, string[] fallbackFontHints)
            {
                BodyFontSize = bodyFontSize;
                TitleFontSize = titleFontSize;
                SliderLabelFontSize = sliderLabelFontSize;
                PrimaryFontHints = primaryFontHints;
                FallbackFontHints = fallbackFontHints;
            }
        }

        // The title supports three horizontal alignments with fixed vertical centering.
        public enum TitleAlign
        {
            Left,
            Center,
            Right,
        }
    }
}
