using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace AudioPilot.Services.UI
{
    public sealed class MediaOverlayInlineTextBlock : FrameworkElement
    {
        private const double EmojiOpticalOffsetEm = 0.09d;

        public static readonly DependencyProperty TextProperty =
            DependencyProperty.Register(
                nameof(Text),
                typeof(string),
                typeof(MediaOverlayInlineTextBlock),
                new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FontSizeProperty =
            DependencyProperty.Register(
                nameof(FontSize),
                typeof(double),
                typeof(MediaOverlayInlineTextBlock),
                new FrameworkPropertyMetadata(16d, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FontWeightProperty =
            DependencyProperty.Register(
                nameof(FontWeight),
                typeof(FontWeight),
                typeof(MediaOverlayInlineTextBlock),
                new FrameworkPropertyMetadata(FontWeights.Normal, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FontFamilyProperty =
            DependencyProperty.Register(
                nameof(FontFamily),
                typeof(FontFamily),
                typeof(MediaOverlayInlineTextBlock),
                new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FontStyleProperty =
            DependencyProperty.Register(
                nameof(FontStyle),
                typeof(FontStyle),
                typeof(MediaOverlayInlineTextBlock),
                new FrameworkPropertyMetadata(FontStyles.Normal, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FontStretchProperty =
            DependencyProperty.Register(
                nameof(FontStretch),
                typeof(FontStretch),
                typeof(MediaOverlayInlineTextBlock),
                new FrameworkPropertyMetadata(FontStretches.Normal, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ForegroundProperty =
            DependencyProperty.Register(
                nameof(Foreground),
                typeof(Brush),
                typeof(MediaOverlayInlineTextBlock),
                new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty LineHeightProperty =
            DependencyProperty.Register(
                nameof(LineHeight),
                typeof(double),
                typeof(MediaOverlayInlineTextBlock),
                new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty MaxLinesProperty =
            DependencyProperty.Register(
                nameof(MaxLines),
                typeof(int),
                typeof(MediaOverlayInlineTextBlock),
                new FrameworkPropertyMetadata(2, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        private IOverlayEmojiImageSourceFactory _emojiImageSourceFactory;
        private InlineLayoutCacheKey _layoutCacheKey;
        private List<InlineLayoutLine>? _cachedLayout;
        private bool _layoutHasEmojiFallback;
        private TextBlock? _bidiText;
        private List<InlineLayoutLine>? _bidiLines;

        private readonly record struct InlineLayoutCacheKey(double Width, string Text, double FontSize,
            FontFamily FontFamily, FontStyle FontStyle, FontWeight FontWeight, FontStretch FontStretch,
            Brush Foreground, double LineHeight, int MaxLines, double PixelsPerDip, CultureInfo Culture,
            IOverlayEmojiImageSourceFactory EmojiFactory);

        public MediaOverlayInlineTextBlock()
            : this(new ColorEmojiImageSourceFactory())
        {
        }

        internal MediaOverlayInlineTextBlock(IOverlayEmojiImageSourceFactory emojiImageSourceFactory)
        {
            _emojiImageSourceFactory = emojiImageSourceFactory ?? throw new ArgumentNullException(nameof(emojiImageSourceFactory));
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }

        internal void SetEmojiImageSourceFactory(IOverlayEmojiImageSourceFactory emojiImageSourceFactory)
        {
            _emojiImageSourceFactory = emojiImageSourceFactory ?? throw new ArgumentNullException(nameof(emojiImageSourceFactory));
            _cachedLayout = null;
            _layoutCacheKey = default;
            InvalidateMeasure();
            InvalidateVisual();
        }

        internal IOverlayEmojiImageSourceFactory EmojiImageSourceFactoryForTests => _emojiImageSourceFactory;

        public string Text
        {
            get => (string)GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }

        public double FontSize
        {
            get => (double)GetValue(FontSizeProperty);
            set => SetValue(FontSizeProperty, value);
        }

        public FontWeight FontWeight
        {
            get => (FontWeight)GetValue(FontWeightProperty);
            set => SetValue(FontWeightProperty, value);
        }

        public FontFamily FontFamily
        {
            get => (FontFamily)GetValue(FontFamilyProperty);
            set => SetValue(FontFamilyProperty, value);
        }

        public FontStyle FontStyle
        {
            get => (FontStyle)GetValue(FontStyleProperty);
            set => SetValue(FontStyleProperty, value);
        }

        public FontStretch FontStretch
        {
            get => (FontStretch)GetValue(FontStretchProperty);
            set => SetValue(FontStretchProperty, value);
        }

        public Brush Foreground
        {
            get => (Brush)GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }

        public double LineHeight
        {
            get => (double)GetValue(LineHeightProperty);
            set => SetValue(LineHeightProperty, value);
        }

        public int MaxLines
        {
            get => (int)GetValue(MaxLinesProperty);
            set => SetValue(MaxLinesProperty, value);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsInfinity(availableSize.Width) ? 0d : Math.Max(0d, availableSize.Width);
            List<InlineLayoutLine> lines = BuildLines(width);
            double desiredHeight = lines.Count * ResolveLineHeight();
            return new Size(width, desiredHeight);
        }

        protected override int VisualChildrenCount => _bidiText is null ? 0 : 1;

        protected override Visual GetVisualChild(int index) =>
            index == 0 && _bidiText is not null ? _bidiText : throw new ArgumentOutOfRangeException(nameof(index));

        protected override Size ArrangeOverride(Size finalSize)
        {
            // The fast drawing path paints words separately. WPF needs the full line to
            // resolve bidirectional runs, including numbers, punctuation and inline images.
            FlowDirection? direction = AudioPilot.Localization.NameDirectionExtension.GetBidiDirection(Text);
            if (direction is null)
            {
                if (_bidiText is not null) RemoveVisualChild(_bidiText);
                _bidiText = null;
                _bidiLines = null;
                return finalSize;
            }

            List<InlineLayoutLine> lines = BuildLines(finalSize.Width);
            if (_bidiText is null || !ReferenceEquals(lines, _bidiLines))
            {
                if (_bidiText is not null) RemoveVisualChild(_bidiText);
                _bidiText = CreateBidiText(lines, direction.Value);
                _bidiLines = lines;
                AddVisualChild(_bidiText);
            }
            _bidiText.Measure(finalSize);
            _bidiText.Arrange(new Rect(finalSize));
            return finalSize;
        }

        private TextBlock CreateBidiText(List<InlineLayoutLine> lines, FlowDirection direction)
        {
            var block = new TextBlock
            {
                FlowDirection = direction,
                FontFamily = FontFamily,
                FontSize = FontSize,
                FontWeight = FontWeight,
                FontStyle = FontStyle,
                FontStretch = FontStretch,
                Foreground = Foreground,
                TextAlignment = TextAlignment.Center,
                LineHeight = ResolveLineHeight(),
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            // Reuse the wrapped, trimmed tokens so hidden emoji never reach the renderer.
            var run = new StringBuilder();
            void FlushText()
            {
                if (run.Length == 0) return;
                block.Inlines.Add(new Run(run.ToString()));
                run.Clear();
            }

            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0) block.Inlines.Add(new LineBreak());
                foreach (InlineLayoutToken token in lines[i].Tokens)
                {
                    if (token.ImageSource is ImageSource source)
                    {
                        FlushText();
                        var image = new Image
                        {
                            Source = source,
                            FlowDirection = FlowDirection.LeftToRight,
                            Width = token.Width - 2 * token.HorizontalPadding,
                            Height = token.Height,
                            Margin = new Thickness(token.HorizontalPadding, 0, token.HorizontalPadding, 0)
                        };
                        block.Inlines.Add(new InlineUIContainer(image) { BaselineAlignment = BaselineAlignment.Center });
                    }
                    else run.Append(token.Text);
                }
                FlushText();
            }
            return block;
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            if (_bidiText is not null) return;

            double lineHeight = ResolveLineHeight();
            List<InlineLayoutLine> lines = BuildLines(Math.Max(0d, ActualWidth));
            double y = 0d;

            foreach (InlineLayoutLine line in lines)
            {
                double x = Math.Max(0d, (ActualWidth - line.Width) / 2d);
                foreach (InlineLayoutToken token in line.Tokens)
                {
                    if (token.ImageSource is ImageSource imageSource)
                    {
                        double availableVerticalSpace = Math.Max(0d, lineHeight - token.Height);
                        double imageY = y + Math.Min(availableVerticalSpace,
                            (availableVerticalSpace / 2d) + (FontSize * EmojiOpticalOffsetEm));
                        drawingContext.DrawImage(imageSource, new Rect(x + token.HorizontalPadding, imageY,
                            token.Width - (2d * token.HorizontalPadding), token.Height));
                    }
                    else if (token.FormattedText is FormattedText formattedText)
                    {
                        double textY = y + Math.Max(0d, (lineHeight - formattedText.Height) / 2d);
                        drawingContext.DrawText(formattedText, new Point(x, textY));
                    }

                    x += token.Width;
                }

                y += lineHeight;
            }
        }

        private List<InlineLayoutLine> BuildLines(double availableWidth)
        {
            int maxLines = Math.Max(1, MaxLines);
            double lineHeight = ResolveLineHeight();
            double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var cacheKey = new InlineLayoutCacheKey(availableWidth, Text ?? string.Empty, FontSize,
                FontFamily, FontStyle, FontWeight, FontStretch, Foreground, lineHeight, maxLines,
                pixelsPerDip, CultureInfo.CurrentUICulture, _emojiImageSourceFactory);
            if (_cachedLayout != null && cacheKey == _layoutCacheKey) return _cachedLayout;
            _cachedLayout = null;
            _layoutCacheKey = default;
            _layoutHasEmojiFallback = false;
            IEnumerable<InlineLayoutToken> tokens = ExpandOversizedTokens(
                CreateLayoutTokens(pixelsPerDip, lineHeight),
                availableWidth,
                pixelsPerDip);
            List<InlineLayoutLine> lines = [];
            List<InlineLayoutToken> currentLine = [];
            double currentWidth = 0d;
            bool overflowed = false;

            foreach (InlineLayoutToken token in tokens)
            {
                if (token.IsLineBreak)
                {
                    AddLine(lines, currentLine, currentWidth);
                    currentLine = [];
                    currentWidth = 0d;
                    if (lines.Count >= maxLines)
                    {
                        overflowed = true;
                        break;
                    }

                    continue;
                }

                bool shouldWrap = availableWidth > 0d &&
                    currentLine.Count > 0 &&
                    currentWidth + token.Width > availableWidth;
                if (shouldWrap)
                {
                    AddLine(lines, currentLine, currentWidth);
                    currentLine = [];
                    currentWidth = 0d;
                    if (lines.Count >= maxLines)
                    {
                        overflowed = true;
                        break;
                    }
                }

                if (currentLine.Count == 0 && token.IsWhiteSpaceText)
                {
                    continue;
                }

                currentLine.Add(token);
                currentWidth += token.Width;
            }

            if (!overflowed && currentLine.Count > 0 && lines.Count < maxLines)
            {
                AddLine(lines, currentLine, currentWidth);
            }
            else if (lines.Count == 0)
            {
                AddLine(lines, [], 0d);
            }

            if (overflowed && lines.Count > 0)
            {
                lines[^1] = ApplyEllipsis(lines[^1], availableWidth, pixelsPerDip);
            }

            if (!_layoutHasEmojiFallback)
            {
                _layoutCacheKey = cacheKey;
                _cachedLayout = lines;
            }
            return lines;
        }

        private IEnumerable<InlineLayoutToken> ExpandOversizedTokens(IEnumerable<InlineLayoutToken> tokens, double availableWidth, double pixelsPerDip)
        {
            foreach (InlineLayoutToken token in tokens)
            {
                if (availableWidth <= 0d || token.IsLineBreak ||
                    string.IsNullOrEmpty(token.Text) ||
                    token.Width <= availableWidth)
                {
                    yield return token;
                    continue;
                }

                foreach (string textElement in EnumerateTextElements(token.Text))
                {
                    yield return CreateTextToken(textElement, pixelsPerDip);
                }
            }
        }

        /// <summary>
        /// Defers native emoji rendering and text measurement until layout needs a token, so reaching
        /// the line limit stops work on the hidden remainder of a media title.
        /// </summary>
        private IEnumerable<InlineLayoutToken> CreateLayoutTokens(double pixelsPerDip, double lineHeight)
        {
            foreach (OverlayInlineToken token in OverlayInlineBuilder.Tokenize(Text ?? string.Empty))
            {
                switch (token.Kind)
                {
                    case OverlayInlineTokenKind.LineBreak:
                        yield return InlineLayoutToken.LineBreak;
                        break;
                    case OverlayInlineTokenKind.Emoji:
                        yield return CreateEmojiToken(token.Text, pixelsPerDip, lineHeight) ?? CreateTextToken(token.Text, pixelsPerDip);
                        break;
                    default:
                        foreach (string textElement in SplitTextForLayout(token.Text))
                        {
                            yield return CreateTextToken(textElement, pixelsPerDip);
                        }

                        break;
                }
            }
        }

        private static IEnumerable<string> SplitTextForLayout(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                yield break;
            }

            StringBuilder buffer = new();
            bool? bufferIsWhiteSpace = null;
            foreach (string textElement in EnumerateTextElements(text))
            {
                bool isWhiteSpace = string.IsNullOrWhiteSpace(textElement);
                if (buffer.Length > 0 && bufferIsWhiteSpace != isWhiteSpace)
                {
                    yield return buffer.ToString();
                    buffer.Clear();
                }

                buffer.Append(textElement);
                bufferIsWhiteSpace = isWhiteSpace;
            }

            if (buffer.Length > 0)
            {
                yield return buffer.ToString();
            }
        }

        private InlineLayoutToken? CreateEmojiToken(string emoji, double pixelsPerDip, double lineHeight)
        {
            ImageSource? imageSource = _emojiImageSourceFactory.Create(emoji, FontSize, pixelsPerDip);
            if (imageSource is null)
            {
                _layoutHasEmojiFallback = true;
                return null;
            }

            double height = Math.Min(Math.Max(1d, imageSource.Height), Math.Max(1d, Math.Min(FontSize, lineHeight - 1d)));
            double width = Math.Max(1d, imageSource.Width * (height / Math.Max(1d, imageSource.Height)));
            return InlineLayoutToken.Image(imageSource, width, height, FontSize * OverlayInlineBuilder.EmojiHorizontalPaddingEm);
        }

        private InlineLayoutToken CreateTextToken(string text, double pixelsPerDip)
        {
            FormattedText formattedText = CreateFormattedText(text, pixelsPerDip);
            return InlineLayoutToken.TextRun(
                text,
                formattedText);
        }

        private InlineLayoutLine ApplyEllipsis(InlineLayoutLine line, double availableWidth, double pixelsPerDip)
        {
            if (availableWidth <= 0d)
            {
                return line;
            }

            InlineLayoutToken ellipsis = CreateTextToken("...", pixelsPerDip);
            List<InlineLayoutToken> tokens = [.. line.Tokens];
            double width = line.Width;
            while (tokens.Count > 0 && width + ellipsis.Width > availableWidth)
            {
                InlineLayoutToken removed = tokens[^1];
                tokens.RemoveAt(tokens.Count - 1);
                width -= removed.Width;
            }

            tokens.Add(ellipsis);
            width += ellipsis.Width;
            return new InlineLayoutLine(tokens, width);
        }

        private static void AddLine(List<InlineLayoutLine> lines, List<InlineLayoutToken> tokens, double width)
        {
            while (tokens.Count > 0 && tokens[^1].IsWhiteSpaceText)
            {
                width -= tokens[^1].Width;
                tokens.RemoveAt(tokens.Count - 1);
            }

            lines.Add(new InlineLayoutLine([.. tokens], Math.Max(0d, width)));
        }

        private static IEnumerable<string> EnumerateTextElements(string text)
        {
            TextElementEnumerator enumerator = StringInfo.GetTextElementEnumerator(text);
            while (enumerator.MoveNext())
            {
                yield return enumerator.GetTextElement();
            }
        }

        private FormattedText CreateFormattedText(string text, double pixelsPerDip)
        {
            Typeface typeface = new(FontFamily, FontStyle, FontWeight, FontStretch);
            return new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                FontSize,
                Foreground,
                pixelsPerDip);
        }

        private double ResolveLineHeight()
        {
            if (!double.IsNaN(LineHeight) && LineHeight > 0)
            {
                return LineHeight;
            }

            return Math.Max(1d, FontSize * 1.2d);
        }

        private readonly record struct InlineLayoutLine(IReadOnlyList<InlineLayoutToken> Tokens, double Width);

        private readonly record struct InlineLayoutToken(
            string? Text,
            ImageSource? ImageSource,
            double Width,
            double Height,
            bool IsLineBreak,
            double HorizontalPadding = 0d,
            FormattedText? FormattedText = null)
        {
            public bool IsWhiteSpaceText => !string.IsNullOrEmpty(Text) && string.IsNullOrWhiteSpace(Text);

            public static InlineLayoutToken LineBreak => new(null, null, 0d, 0d, true);

            public static InlineLayoutToken TextRun(string text, FormattedText formattedText)
                => new(text, null, Math.Max(0d, formattedText.WidthIncludingTrailingWhitespace),
                    Math.Max(1d, formattedText.Height), false, FormattedText: formattedText);

            public static InlineLayoutToken Image(ImageSource imageSource, double width, double height, double horizontalPadding)
                => new(null, imageSource, width + (2d * horizontalPadding), height, false, horizontalPadding);
        }
    }
}
