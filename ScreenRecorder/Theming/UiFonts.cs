using System;
using System.Globalization;
using System.Windows.Media;

namespace ScreenRecorder.Theming
{
    /// <summary>
    /// The text fonts for the language the app is shown in (used by Themes\Controls.xaml).
    ///
    /// Segoe UI has no Korean or Chinese characters, so the font for those follows it. Which one
    /// comes next matters: Malgun Gothic has part of the Chinese characters but not the simplified
    /// ones, so with it Chinese text would be drawn from two fonts, often within one word.
    /// </summary>
    public static class UiFonts
    {
        private const string Korean = "Malgun Gothic";
        private const string SimplifiedChinese = "Microsoft YaHei UI";

        /// <summary>Text of normal size.</summary>
        public static FontFamily Text { get; } = new FontFamily(For("Segoe UI Variable Text", CurrentLanguage));

        /// <summary>Large text.</summary>
        public static FontFamily Display { get; } = new FontFamily(For("Segoe UI Variable Display", CurrentLanguage));

        private static CultureInfo CurrentLanguage => Properties.Resources.Culture ?? CultureInfo.CurrentUICulture;

        internal static string For(string latin, CultureInfo language)
        {
            bool chinese = string.Equals(language.TwoLetterISOLanguageName, "zh", StringComparison.OrdinalIgnoreCase);
            return chinese
                ? $"{latin}, Segoe UI, {SimplifiedChinese}, {Korean}"
                : $"{latin}, Segoe UI, {Korean}, {SimplifiedChinese}";
        }
    }
}
