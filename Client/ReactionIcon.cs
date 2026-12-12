using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Dots;

public sealed class ReactionIcon : Image
{
    public ReactionIcon()
    {
        Width = Height = 18;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is Item item) Show(item.Reaction);
        };
    }

    internal void Show(string symbol)
    {
        if (symbol.Length == 0) { Source = null; return; }
        string code = char.ConvertToUtf32(symbol, 0).ToString("x");
        Source = new BitmapImage(new Uri($"pack://application:,,,/Reactions/{code}.png"));
    }
}
