using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Trove
{
    public static class Theme
    {
        const string PersonalizeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        static readonly string[,] Colors =
        {
            // 이름, 밝게, 어둡게
            { "Surface",   "#FFFBFCFC", "#FF1D2122" },
            { "Field",     "#FFF0F3F3", "#FF282D2E" },
            { "Line",      "#FFDFE5E4", "#FF343B3C" },
            { "Text",      "#FF17201F", "#FFE9EEED" },
            { "Muted",     "#FF5D6B69", "#FF98A6A4" },
            { "Accent",    "#FF0B756C", "#FF5BCFC1" },
            { "Selected",  "#FFDDEEEC", "#FF263F3D" },
            { "Hover",     "#FFF0F4F4", "#FF252B2C" },
            { "Warning",   "#FFB3261E", "#FFFF9C8F" },
            { "Thumb",     "#FFC3CDCB", "#FF4C5756" },
        };

        /// <summary>Windows 설정의 앱 모드.</summary>
        public static bool IsDark
        {
            get { return Equals(Registry.GetValue(PersonalizeKey, "AppsUseLightTheme", 1), 0); }
        }

        public static void Apply(ResourceDictionary resources, bool dark)
        {
            for (int i = 0; i < Colors.GetLength(0); i++)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Colors[i, dark ? 2 : 1]));
                brush.Freeze();
                resources[Colors[i, 0]] = brush;
            }
        }
    }
}
