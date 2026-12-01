using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace StickyTools.App.Helpers;

public static class RichTextHelper
{
    /// <summary>Wide fixed page width: note text never re-wraps when the window narrows.</summary>
    public const double NoWrapPageWidth = 2600;

    public static byte[] SaveXamlPackage(FlowDocument document)
    {
        using var stream = new MemoryStream();
        var range = new TextRange(document.ContentStart, document.ContentEnd);
        range.Save(stream, DataFormats.XamlPackage);
        return stream.ToArray();
    }

    public static void LoadXamlPackage(FlowDocument document, byte[] data)
    {
        if (data.Length == 0) return;
        try
        {
            using var stream = new MemoryStream(data);
            var range = new TextRange(document.ContentStart, document.ContentEnd);
            range.Load(stream, DataFormats.XamlPackage);
        }
        catch
        {
            // A damaged document should never prevent the note from opening.
        }
    }

    public static string GetPlainText(FlowDocument document)
    {
        var text = new TextRange(document.ContentStart, document.ContentEnd).Text;
        return text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
    }

    public static bool ContainsImage(FlowDocument document) => EnumerateImages(document).Any();

    public static Image? FirstImage(FlowDocument document) => EnumerateImages(document).FirstOrDefault();

    public static IEnumerable<Image> EnumerateImages(FlowDocument document)
    {
        var images = new List<Image>();
        foreach (var block in document.Blocks) CollectImages(block, images);
        return images;
    }

    private static void CollectImages(Block block, List<Image> images)
    {
        switch (block)
        {
            case Paragraph paragraph:
                CollectImages(paragraph.Inlines, images);
                break;
            case Section section:
                foreach (var child in section.Blocks) CollectImages(child, images);
                break;
            case List list:
                foreach (var item in list.ListItems)
                foreach (var child in item.Blocks)
                    CollectImages(child, images);
                break;
            case Table table:
                foreach (var group in table.RowGroups)
                foreach (var row in group.Rows)
                foreach (var cell in row.Cells)
                foreach (var child in cell.Blocks)
                    CollectImages(child, images);
                break;
        }
    }

    private static void CollectImages(InlineCollection inlines, List<Image> images)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case InlineUIContainer { Child: Image image }:
                    images.Add(image);
                    break;
                case Span span:
                    CollectImages(span.Inlines, images);
                    break;
            }
        }
    }

    public static FlowDocument CreateImageDocument(BitmapSource image, double maxWidth)
    {
        var document = CreateDefaultDocument();
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        paragraph.Inlines.Add(new InlineUIContainer(CreateImageElement(image, maxWidth)));
        document.Blocks.Add(paragraph);
        return document;
    }

    public static FlowDocument CreateDefaultDocument()
    {
        var document = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = SystemFonts.MessageFontFamily,
            FontSize = 14,
            Foreground = new SolidColorBrush(Color.FromRgb(0x3A, 0x31, 0x26)),
            LineHeight = double.NaN
        };
        var first = new Paragraph { Margin = new Thickness(0) };
        // Add it first so FontSize inheritance resolves to 14; a detached paragraph
        // reports the system default (12), which produced a too-small line height.
        document.Blocks.Add(first);
        ApplyDefaultLineHeight(first);
        return document;
    }

    public static void InsertImage(RichTextBox editor, BitmapSource image)
    {
        var width = editor.ActualWidth > 80 ? editor.ActualWidth - 26 : 300;
        InsertImageAt(editor, image, editor.CaretPosition, Math.Max(180, width));
    }

    public static void InsertImageAt(RichTextBox editor, BitmapSource image, TextPointer position, double maxWidth)
    {
        var paragraph = position.Paragraph;
        if (paragraph is null)
        {
            paragraph = new Paragraph();
            editor.Document.Blocks.Add(paragraph);
            position = paragraph.ContentStart;
        }

        var element = CreateImageElement(image, maxWidth);
        var container = new InlineUIContainer(element, position);
        var lineBreak = new LineBreak(container.ElementEnd);
        editor.CaretPosition = lineBreak.ElementEnd;
        editor.Focus();
    }

    private static Image CreateImageElement(BitmapSource image, double maxWidth)
    {
        var sourceWidth = Math.Max(1, image.Width);
        var sourceHeight = Math.Max(1, image.Height);
        var scale = Math.Min(1.0, Math.Max(80, maxWidth) / sourceWidth);
        var element = new Image
        {
            // The full-resolution bitmap is attached as a tag (so saving keeps it),
            // while the displayed source is downsized for fast layout.
            Source = ImageLoader.DownscaleForDisplay(image, 640),
            Tag = image,
            Width = sourceWidth * scale,
            Height = sourceHeight * scale,
            Stretch = Stretch.Uniform,
            SnapsToDevicePixels = true,
            ToolTip = "右鍵可調整大小或移除圖片"
        };

        var menu = new ContextMenu();
        menu.Items.Add(MakeMenuItem("小圖（240 px）", () => ResizeImage(element, 240)));
        menu.Items.Add(MakeMenuItem("中圖（360 px）", () => ResizeImage(element, 360)));
        menu.Items.Add(MakeMenuItem("大圖（480 px）", () => ResizeImage(element, 480)));
        menu.Items.Add(MakeMenuItem("原始大小", () => ResizeImage(element, sourceWidth)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem("移除圖片", () => RemoveImage(element)));
        element.ContextMenu = menu;
        return element;
    }

    private static MenuItem MakeMenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>The original full-resolution bitmap carried by an inserted image.</summary>
    public static BitmapSource? GetFullResolution(Image image) =>
        image.Tag as BitmapSource ?? image.Source as BitmapSource;

    public static void ResizeImage(Image image, double width)
    {
        var aspect = image.Source is BitmapSource source && source.PixelWidth > 0
            ? source.PixelHeight / (double)source.PixelWidth
            : image.Height / Math.Max(1, image.Width);
        var safeWidth = Math.Max(48, width);
        image.Width = safeWidth;
        image.Height = Math.Max(32, safeWidth * aspect);
    }

    public static void RemoveImage(Image image)
    {
        if (image.Parent is not InlineUIContainer container) return;
        switch (container.Parent)
        {
            case Paragraph paragraph:
                paragraph.Inlines.Remove(container);
                break;
            case Span span:
                span.Inlines.Remove(container);
                break;
        }
    }

    public static void InsertFlowDocument(RichTextBox editor, FlowDocument document)
    {
        using var stream = new MemoryStream(SaveXamlPackage(document));
        var range = new TextRange(editor.Selection.Start, editor.Selection.End);
        range.Load(stream, DataFormats.XamlPackage);
        editor.Focus();
    }

    public static void ApplyFontSize(RichTextBox editor, double size)
    {
        if (editor.Selection.IsEmpty) editor.FontSize = size;
        else editor.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, size);
    }

    public static void ApplyFontFamily(RichTextBox editor, FontFamily family)
    {
        if (editor.Selection.IsEmpty) editor.FontFamily = family;
        else editor.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, family);
    }

    public static void ApplyForeground(RichTextBox editor, Brush brush)
    {
        if (editor.Selection.IsEmpty) editor.Foreground = brush;
        else editor.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, brush);
    }

    public static void ApplyBackground(RichTextBox editor, Brush? brush)
    {
        if (editor.Selection.IsEmpty) return;
        editor.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, brush ?? Brushes.Transparent);
    }

    public static void ApplyAlignment(RichTextBox editor, TextAlignment alignment) =>
        editor.Selection.ApplyPropertyValue(Block.TextAlignmentProperty, alignment);

    public static void ClearFormatting(RichTextBox editor)
    {
        editor.Selection.ClearAllProperties();
        editor.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, editor.FontFamily);
        editor.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, editor.FontSize);
        editor.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, editor.Foreground);
    }

    public static double GetFontSize(RichTextBox editor)
    {
        var value = editor.Selection.GetPropertyValue(TextElement.FontSizeProperty);
        return value is double size ? size : editor.FontSize;
    }

    public static FontFamily GetFontFamily(RichTextBox editor)
    {
        var value = editor.Selection.GetPropertyValue(TextElement.FontFamilyProperty);
        return value is FontFamily family ? family : editor.FontFamily;
    }

    public static bool IsBold(RichTextBox editor)
    {
        var value = editor.Selection.GetPropertyValue(TextElement.FontWeightProperty);
        return value is FontWeight weight && weight.ToOpenTypeWeight() >= 600;
    }

    public static bool IsItalic(RichTextBox editor)
    {
        var value = editor.Selection.GetPropertyValue(TextElement.FontStyleProperty);
        return value is FontStyle style && (style == FontStyles.Italic || style == FontStyles.Oblique);
    }

    public static bool IsUnderline(RichTextBox editor)
    {
        var value = editor.Selection.GetPropertyValue(Inline.TextDecorationsProperty);
        return value is TextDecorationCollection decorations &&
               decorations.Any(d => d.Location == TextDecorationLocation.Underline);
    }

    public static TextAlignment GetAlignment(RichTextBox editor)
    {
        var value = editor.Selection.GetPropertyValue(Block.TextAlignmentProperty);
        return value is TextAlignment alignment ? alignment : TextAlignment.Left;
    }

    /// <summary>1.0 means the app's default line height (font size × 1.18).</summary>
    public const double DefaultLineSpacing = 1.0;

    /// <summary>
    /// The default line height as a multiple of the font size. The CJK fallback fonts
    /// have very loose natural leading, which made new notes look widely spaced.
    /// </summary>
    public const double DefaultLineHeightFactor = 1.12;

    public static bool IsStrike(RichTextBox editor)
    {
        var value = editor.Selection.GetPropertyValue(Inline.TextDecorationsProperty);
        return value is TextDecorationCollection decorations &&
               decorations.Any(d => d.Location == TextDecorationLocation.Strikethrough);
    }

    public static double GetLineSpacing(RichTextBox editor)
    {
        var paragraph = editor.Selection.Start.Paragraph ??
                        EnumerateParagraphs(editor.Document).FirstOrDefault();
        if (paragraph is null) return DefaultLineSpacing;
        if (double.IsNaN(paragraph.LineHeight) || paragraph.LineHeight <= 0) return DefaultLineSpacing;
        var size = EffectiveFontSize(paragraph, GetFontSize(editor));
        return Math.Round(paragraph.LineHeight / Math.Max(1, size * DefaultLineHeightFactor), 2);
    }

    /// <summary>Applies the app default line height to one paragraph.</summary>
    public static void ApplyDefaultLineHeight(Paragraph paragraph)
    {
        var size = EffectiveFontSize(paragraph, 14);
        paragraph.LineHeight = Math.Max(1, Math.Round(size * DefaultLineHeightFactor, 1));
        paragraph.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
    }

    /// <summary>
    /// Paragraphs inherit the rich-text box's 15pt size, while typed runs may be 14pt.
    /// Prefer the run's explicit size so the line-height factor matches what is seen.
    /// </summary>
    private static double EffectiveFontSize(Paragraph paragraph, double fallback)
    {
        foreach (var run in paragraph.Inlines.OfType<Run>())
        {
            if (run.ReadLocalValue(TextElement.FontSizeProperty) == DependencyProperty.UnsetValue) continue;
            if (!double.IsNaN(run.FontSize) && run.FontSize > 0) return run.FontSize;
        }
        return paragraph.FontSize > 0 ? paragraph.FontSize : fallback;
    }

    /// <summary>Applies the default to every paragraph that has no explicit height.</summary>
    public static void ApplyDefaultLineHeight(FlowDocument document)
    {
        foreach (var paragraph in EnumerateParagraphs(document))
        {
            paragraph.Margin = new Thickness(0);
            paragraph.Padding = new Thickness(0);
            ApplyDefaultLineHeight(paragraph);
        }
    }

    /// <summary>
    /// Word-like line spacing: the factor multiplies the app default and is applied
    /// once to every paragraph touched by the selection.
    /// </summary>
    public static void ApplyLineSpacing(RichTextBox editor, double factor)
    {
        foreach (var paragraph in ParagraphsInRange(editor).ToList())
        {
            var size = EffectiveFontSize(paragraph, GetFontSize(editor));
            if (Math.Abs(factor - DefaultLineSpacing) < 0.001)
            {
                ApplyDefaultLineHeight(paragraph);
                continue;
            }
            paragraph.LineHeight = Math.Max(1, Math.Round(size * DefaultLineHeightFactor * factor, 1));
            paragraph.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        }
    }

    /// <summary>
    /// Inserts plain text at the current selection and strips any formatting that
    /// would otherwise be inherited from the caret paragraph.
    /// </summary>
    public static void InsertPlainText(RichTextBox editor, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var start = editor.Selection.Start;
        var end = editor.Selection.End;
        var insertion = new TextRange(start, end);
        insertion.Text = normalized;
        try
        {
            var inserted = new TextRange(start, editor.CaretPosition);
            inserted.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Normal);
            inserted.ApplyPropertyValue(TextElement.FontStyleProperty, FontStyles.Normal);
            inserted.ApplyPropertyValue(TextElement.FontStretchProperty, FontStretches.Normal);
            inserted.ApplyPropertyValue(TextElement.FontSizeProperty, 14.0);
            inserted.ApplyPropertyValue(TextElement.FontFamilyProperty, SystemFonts.MessageFontFamily);
            inserted.ApplyPropertyValue(TextElement.ForegroundProperty,
                editor.Foreground ?? Brushes.Black);
            inserted.ApplyPropertyValue(TextElement.BackgroundProperty, Brushes.Transparent);
            inserted.ApplyPropertyValue(Inline.TextDecorationsProperty, new TextDecorationCollection());
        }
        catch
        {
            // Keep the pasted text even if a formatting run cannot be normalized.
        }
        ResetCharacterFormat(editor);
    }

    /// <summary>
    /// Clears character formatting at the caret so a new line starts from the app
    /// defaults. Paragraph alignment, line spacing and list state are intentionally
    /// left alone: Enter only resets character formatting.
    /// </summary>
    public static void ResetCharacterFormat(RichTextBox editor)
    {
        var caret = editor.CaretPosition;
        var paragraph = caret.Paragraph;
        if (paragraph is not null)
        {
            // Only clear paragraph-level formatting when the new paragraph is empty;
            // text moved below the caret by a split keeps the formatting it had.
            var isEmpty = new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text.Length == 0;
            if (isEmpty)
            {
                paragraph.ClearValue(TextElement.FontWeightProperty);
                paragraph.ClearValue(TextElement.FontStyleProperty);
                paragraph.ClearValue(TextElement.FontStretchProperty);
                paragraph.ClearValue(TextElement.FontSizeProperty);
                paragraph.ClearValue(TextElement.FontFamilyProperty);
                // 刻意不清除 Foreground：漸層紙的內文顏色是「依段落所在位置」決定的黑或白，
                // 以前在這裡清掉會讓新的一行退回主題墨色，跟上一行看起來不同色
                // （使用者回報的「第二次打開打字顏色不一樣」）。保留段落顏色也符合
                // 「按 Enter 延續目前格式」的既有行為。
                paragraph.ClearValue(TextElement.BackgroundProperty);
                paragraph.FontSize = 14;
                ApplyDefaultLineHeight(paragraph);
            }
        }

        // Applying the properties to the collapsed selection also updates the format
        // that the next typed characters will use.
        var selection = editor.Selection;
        selection.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Normal);
        selection.ApplyPropertyValue(TextElement.FontStyleProperty, FontStyles.Normal);
        selection.ApplyPropertyValue(TextElement.FontStretchProperty, FontStretches.Normal);
        selection.ApplyPropertyValue(TextElement.FontSizeProperty, 14.0);
        selection.ApplyPropertyValue(TextElement.FontFamilyProperty, SystemFonts.MessageFontFamily);
        selection.ApplyPropertyValue(TextElement.BackgroundProperty, Brushes.Transparent);
        selection.ApplyPropertyValue(Inline.TextDecorationsProperty, new TextDecorationCollection());
    }

    public static IEnumerable<Paragraph> ParagraphsInRange(RichTextBox editor)
    {
        var start = editor.Selection.Start;
        var end = editor.Selection.End;
        var empty = start.CompareTo(end) == 0;
        foreach (var paragraph in EnumerateParagraphs(editor.Document))
        {
            var blockStart = paragraph.ContentStart;
            var blockEnd = paragraph.ContentEnd;
            if (empty)
            {
                if (blockStart.CompareTo(start) <= 0 && blockEnd.CompareTo(start) >= 0)
                    yield return paragraph;
                continue;
            }
            if (blockEnd.CompareTo(start) < 0 || blockStart.CompareTo(end) > 0) continue;
            yield return paragraph;
        }
    }

    public static IEnumerable<Paragraph> EnumerateParagraphs(FlowDocument document)
    {
        var result = new List<Paragraph>();
        foreach (var block in document.Blocks) CollectParagraphs(block, result);
        return result;
    }

    private static void CollectParagraphs(Block block, List<Paragraph> result)
    {
        switch (block)
        {
            case Paragraph paragraph:
                result.Add(paragraph);
                break;
            case Section section:
                foreach (var child in section.Blocks) CollectParagraphs(child, result);
                break;
            case List list:
                foreach (var item in list.ListItems)
                foreach (var child in item.Blocks)
                    CollectParagraphs(child, result);
                break;
            case Table table:
                foreach (var group in table.RowGroups)
                foreach (var row in group.Rows)
                foreach (var cell in row.Cells)
                foreach (var child in cell.Blocks)
                    CollectParagraphs(child, result);
                break;
        }
    }

    public static IEnumerable<Run> EnumerateRuns(FlowDocument document)
    {
        var runs = new List<Run>();
        foreach (var paragraph in EnumerateParagraphs(document)) CollectRuns(paragraph.Inlines, runs);
        return runs;
    }

    private static void CollectRuns(InlineCollection inlines, List<Run> runs)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case Run run:
                    runs.Add(run);
                    break;
                case Span span:
                    CollectRuns(span.Inlines, runs);
                    break;
            }
        }
    }

    /// <summary>
    /// Older builds forced a 1.2x line height, which made body text look tighter than
    /// the table cells around it. Half a line of spacing is not what anybody asked for,
    /// so the forced value is dropped again and the natural spacing is used everywhere.
    /// </summary>
    public static void NormalizeLineSpacing(FlowDocument document)
    {
        foreach (var paragraph in EnumerateParagraphs(document))
        {
            // Drop line heights produced by earlier builds so the new uniform default
            // (and the Enter/Shift+Enter behaviour) applies to old notes too.
            if (!double.IsNaN(paragraph.LineHeight) && paragraph.LineHeight > 0)
            {
                var size = EffectiveFontSize(paragraph, 14);
                if (Math.Abs(paragraph.LineHeight - Math.Round(size * 1.18, 1)) < 0.08 ||
                    Math.Abs(paragraph.LineHeight - Math.Round(size * 1.2, 1)) < 0.08 ||
                    Math.Abs(paragraph.LineHeight - Math.Round(size * 1.0, 1)) < 0.08)
                {
                    paragraph.ClearValue(Block.LineHeightProperty);
                    paragraph.ClearValue(Block.LineStackingStrategyProperty);
                }
            }
        }
    }

    /// <summary>
    /// Drops the old muted text colours: a run that used the paper ink goes back to
    /// inheriting the theme, anything else snaps onto the shared 10-colour palette.
    /// </summary>
    public static void NormalizeTextColors(FlowDocument document, Color ink, bool darkPaper, IReadOnlyList<Color> palette)
    {
        // Paragraph-level foregrounds can override the document ink in copied text.
        // On a dark paper they must not remain black.
        foreach (var paragraph in EnumerateParagraphs(document))
        {
            if (paragraph.ReadLocalValue(TextElement.ForegroundProperty) is not SolidColorBrush paragraphBrush)
                continue;
            if (darkPaper && AppTheme.Luminance(paragraphBrush.Color) < 0.55)
            {
                paragraph.ClearValue(TextElement.ForegroundProperty);
                continue;
            }
            var snappedParagraph = AppTheme.SnapTextColor(paragraphBrush.Color, darkPaper, palette);
            if (snappedParagraph != paragraphBrush.Color)
                paragraph.Foreground = AppTheme.Brush(snappedParagraph);
        }

        foreach (var run in EnumerateRuns(document))
        {
            if (run.ReadLocalValue(TextElement.ForegroundProperty) is not SolidColorBrush brush) continue;
            if (AppTheme.IsNear(brush.Color, ink))
            {
                run.ClearValue(TextElement.ForegroundProperty);
                continue;
            }
            var snapped = AppTheme.SnapTextColor(brush.Color, darkPaper, palette);
            if (snapped == brush.Color) continue;
            run.Foreground = AppTheme.Brush(snapped);
        }
    }

    public static TextPointer? GetPositionFromPoint(RichTextBox editor, Point point)
    {
        try
        {
            return editor.GetPositionFromPoint(point, true);
        }
        catch
        {
            return null;
        }
    }
}
