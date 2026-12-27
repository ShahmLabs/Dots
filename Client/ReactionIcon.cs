using System.Windows.Controls;
using System.Windows.Media;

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

    internal void Show(string symbol) => Source = Emoji.Find(symbol);
}
