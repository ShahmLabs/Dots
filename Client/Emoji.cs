using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Dots;

static class Emoji
{
    static readonly ZipArchive Assets = new(typeof(Emoji).Assembly.GetManifestResourceStream("Twemoji.zip")!);
    static readonly Dictionary<string, BitmapImage> Cache = new();

    internal static BitmapImage? Find(string symbol)
    {
        if (symbol.Length == 0 || symbol.Contains('\uFE0E')) return null;
        if (Cache.TryGetValue(symbol, out var image)) return image;
        string code = string.Join("-", symbol.EnumerateRunes().Select(r => r.Value.ToString("x")));
        var entry = Assets.GetEntry(code + ".png") ?? Assets.GetEntry(code.Replace("-fe0f", "") + ".png");
        if (entry == null) return null;

        // WPF defers decoding non-seekable ZIP streams, even with OnLoad.
        using var stream = new MemoryStream();
        using (var input = entry.Open()) input.CopyTo(stream);
        stream.Position = 0;
        image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        if (image.CanFreeze) image.Freeze();
        if (Cache.Count >= 256) Cache.Clear();
        Cache[symbol] = image;
        return image;
    }

    internal static void Append(InlineCollection target, string text, double size = 17)
    {
        int start = 0;
        for (int i = 0; i < text.Length;)
        {
            int length = StringInfo.GetNextTextElementLength(text.AsSpan(i));
            int end = i + length;
            if ((length > 1 || text[i] >= '\u2300') && Find(text[i..end]) is { } bitmap)
            {
                if (start < i) target.Add(new Run(text[start..i]));
                var icon = new Image { Source = bitmap, Width = size, Height = size, IsHitTestVisible = false };
                RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
                System.Windows.Automation.AutomationProperties.SetName(icon, text[i..end]);
                target.Add(new InlineUIContainer(icon) { BaselineAlignment = BaselineAlignment.Center });
                start = end;
            }
            i = end;
        }
        if (start < text.Length) target.Add(new Run(text[start..]));
    }

    internal static void Reference(TextBlock label, string text)
    {
        label.Inlines.Clear();
        label.Inlines.Add(new Run("↩  "));
        Append(label.Inlines, text, label.FontSize + 2);
    }
}
