using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScreenRecorder.AppTests.Support;
using ScreenRecorder.Theming;

namespace ScreenRecorder.AppTests.Resources
{
    [TestClass]
    public sealed class UiFontsTests
    {
        private static List<string> Families(string culture)
            => UiFonts.For("Segoe UI Variable Text", new CultureInfo(culture)).Split(',').Select(f => f.Trim()).ToList();

        [TestMethod]
        [DataRow("zh-CN")]
        [DataRow("zh-Hans")]
        public void Chinese_AsksTheChineseFontBeforeTheKoreanOne(string culture)
        {
            List<string> families = Families(culture);

            Assert.IsTrue(families.IndexOf("Microsoft YaHei UI") < families.IndexOf("Malgun Gothic"));
        }

        [TestMethod]
        [DataRow("ko-KR")]
        [DataRow("en-US")]
        public void OtherLanguages_KeepTheKoreanFontFirst(string culture)
        {
            List<string> families = Families(culture);

            Assert.IsTrue(families.IndexOf("Malgun Gothic") < families.IndexOf("Microsoft YaHei UI"));
        }

        [TestMethod]
        [DataRow("zh-CN")]
        [DataRow("ko-KR")]
        public void LatinTextStaysInSegoe(string culture)
            => CollectionAssert.AreEqual(new[] { "Segoe UI Variable Text", "Segoe UI" }, Families(culture).Take(2).ToArray());

        [TestMethod]
        public void TheStylesUseTheseFonts() => StaRunner.Run(() =>
        {
            var styles = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/ScreenRecorder;component/Themes/Controls.xaml"),
            };

            Assert.AreEqual(UiFonts.Text.Source, ((FontFamily)styles["AppFontFamily"]).Source);
            Assert.AreEqual(UiFonts.Display.Source, ((FontFamily)styles["AppDisplayFontFamily"]).Source);
        });
    }
}
