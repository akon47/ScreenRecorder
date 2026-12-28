using System;
using System.Collections;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ScreenRecorder.Controls
{
    /// <summary>
    /// Text that breaks lines between words only. WPF may break Korean between any two
    /// characters, which tears words apart at the end of a line; Korean separates its words with
    /// spaces, so here it wraps the way English does. Text in other languages is left to WPF.
    /// </summary>
    public sealed class WordWrapText : FrameworkElement
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text), typeof(string), typeof(WordWrapText),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty TextStyleProperty = DependencyProperty.Register(
            nameof(TextStyle), typeof(Style), typeof(WordWrapText),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure,
                (d, e) => ((WordWrapText)d)._block.Style = (Style)e.NewValue));

        private readonly TextBlock _block = new TextBlock { TextTrimming = TextTrimming.None };

        public WordWrapText()
        {
            AddVisualChild(_block);
            AddLogicalChild(_block);
        }

        public string Text
        {
            get => (string)GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }

        /// <summary>Style of the <see cref="TextBlock"/> that shows the text.</summary>
        public Style TextStyle
        {
            get => (Style)GetValue(TextStyleProperty);
            set => SetValue(TextStyleProperty, value);
        }

        protected override int VisualChildrenCount => 1;

        protected override Visual GetVisualChild(int index) => _block;

        protected override IEnumerator LogicalChildren
        {
            get { yield return _block; }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            string text = Text ?? string.Empty;
            bool korean = ContainsKorean(text);
            _block.TextWrapping = korean ? TextWrapping.NoWrap : TextWrapping.Wrap;

            string wrapped = korean ? Wrap(text, availableSize.Width, MeasureLine) : text;
            if (_block.Text != wrapped)
                _block.Text = wrapped;

            _block.Measure(availableSize);
            return _block.DesiredSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _block.Arrange(new Rect(finalSize));
            return finalSize;
        }

        /// <summary>Width of one line, measured the way the text block draws it.</summary>
        private double MeasureLine(string line)
            => new FormattedText(line, CultureInfo.CurrentUICulture, FlowDirection,
                new Typeface(_block.FontFamily, _block.FontStyle, _block.FontWeight, _block.FontStretch), _block.FontSize,
                Brushes.Black, null, TextOptions.GetTextFormattingMode(_block), VisualTreeHelper.GetDpi(this).PixelsPerDip)
                .WidthIncludingTrailingWhitespace;

        internal static bool ContainsKorean(string text)
        {
            foreach (char c in text)
            {
                if ((c >= '\uAC00' && c <= '\uD7A3') || (c >= '\u1100' && c <= '\u11FF') || (c >= '\u3130' && c <= '\u318F'))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Fills lines of <paramref name="width"/> word by word. Line breaks in the text stay; a
        /// single word that is wider than a line is the only thing that gets cut.
        /// </summary>
        internal static string Wrap(string text, double width, Func<string, double> measure)
        {
            if (string.IsNullOrEmpty(text) || double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
                return text ?? string.Empty;

            // Layout rounding must not push a line that just fits onto the next one.
            double limit = width + 0.01;
            var result = new StringBuilder(text.Length + 8);
            string[] paragraphs = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < paragraphs.Length; i++)
            {
                if (i > 0)
                    result.Append('\n');

                string line = string.Empty;
                foreach (string word in paragraphs[i].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    string candidate = line.Length == 0 ? word : line + " " + word;
                    if (measure(candidate) <= limit)
                    {
                        line = candidate;
                        continue;
                    }

                    if (line.Length > 0)
                        result.Append(line).Append('\n');

                    line = word;
                    while (line.Length > 1 && measure(line) > limit)
                    {
                        int length = line.Length - 1;
                        while (length > 1 && measure(line.Substring(0, length)) > limit)
                            length--;
                        if (length > 1 && char.IsHighSurrogate(line[length - 1]))
                            length--;

                        result.Append(line, 0, length).Append('\n');
                        line = line.Substring(length);
                    }
                }

                result.Append(line);
            }

            return result.ToString();
        }
    }
}
