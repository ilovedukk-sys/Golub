using System;
using Golub.Screens;
using Windows.UI.Text;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Media;

namespace Golub.App
{
    /// <summary>Переносит оформленный текст в элементы разметки.</summary>
    internal static class FormattedText
    {
        public static void Fill(RichTextBlock block, TextPart[] text, Brush links, Action<TextPart> onLink)
        {
            block.Blocks.Clear();
            if (text.Length == 0)
                return;
            var paragraph = new Paragraph();
            foreach (var part in text)
                paragraph.Inlines.Add(Create(part, links, onLink));
            block.Blocks.Add(paragraph);
        }

        private static Inline Create(TextPart part, Brush links, Action<TextPart> onLink)
        {
            var run = new Run { Text = part.Text };
            if ((part.Style & TextStyle.Bold) != 0)
                run.FontWeight = FontWeights.SemiBold;
            if ((part.Style & TextStyle.Italic) != 0)
                run.FontStyle = FontStyle.Italic;
            if ((part.Style & TextStyle.Code) != 0)
                run.FontFamily = new FontFamily("Courier New");
            if (part.IsLink)
            {
                var link = new Hyperlink { Foreground = links };
                link.Inlines.Add(run);
                link.Click += (sender, e) => onLink(part);
                return link;
            }
            if ((part.Style & TextStyle.Underline) == 0)
                return run;
            var underline = new Underline();
            underline.Inlines.Add(run);
            return underline;
        }
    }
}
