namespace ScavLib.gui.ugui
{
    // Sprite assets used by window controls.
    public sealed partial class UguiTheme
    {
        // Nine-slice sprite resources
        public sealed class SpriteHints
        {
            public readonly string[] Panel;
            public readonly string[] Button;
            public readonly string[] Box;
            public readonly string[] Check;
            public readonly string[] Fill;

            public SpriteHints(string[] panel, string[] button, string[] box, string[] check, string[] fill)
            {
                Panel = panel;
                Button = button;
                Box = box;
                Check = check;
                Fill = fill;
            }
        }
    }
}
