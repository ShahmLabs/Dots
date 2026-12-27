using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using M = Markdig.Syntax;
using I = Markdig.Syntax.Inlines;
using Table = Markdig.Extensions.Tables.Table;
using TableRow = Markdig.Extensions.Tables.TableRow;
using TableCell = Markdig.Extensions.Tables.TableCell;

namespace Dots;

public sealed class ReplyReference : TextBlock
{
    public ReplyReference()
    {
        Loaded += (_, _) => Refresh();
        DataContextChanged += (_, _) => { if (IsLoaded) Refresh(); };
    }

    void Refresh()
    {
        if (DataContext is Item { Quote.Length: > 0 } item) Emoji.Reference(this, item.Quote);
    }
}

public sealed class ReplyBody : StackPanel
{
    static readonly MarkdownPipeline MarkdownStyle = new MarkdownPipelineBuilder()
        .DisableHtml().UsePipeTables().UseEmphasisExtras(EmphasisExtraOptions.Strikethrough).UseAutoLinks().Build();
    static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(125, 211, 255));
    static readonly Brush Surface = new SolidColorBrush(Color.FromRgb(30, 30, 31));
    static readonly Brush Line = new SolidColorBrush(Color.FromRgb(70, 70, 72));

    internal static string PlainText(string body) => Markdown.ToPlainText(body, MarkdownStyle).Trim();

    public ReplyBody()
    {
        DataContextChanged += (_, e) =>
        {
            Children.Clear();
            if (e.NewValue is not Item message) return;
            if (!message.Mine && message.Digest != "inbox")
            {
                try { Render(this, Markdown.Parse(message.Body, MarkdownStyle)); }
                catch (Exception) { Children.Clear(); }
            }
            if (Children.Count == 0) Children.Add(Text(message.Body));
        };
    }

    static TextBlock Text(string value = "")
    {
        var text = new TextBlock { FontSize = 14.5, LineHeight = 21, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.WhiteSmoke };
        Emoji.Append(text.Inlines, value);
        return text;
    }

    static void Format(InlineCollection target, I.ContainerInline? source)
    {
        if (source == null) return;
        foreach (var node in source)
        {
            switch (node)
            {
                case I.LiteralInline literal: Emoji.Append(target, literal.Content.ToString()); break;
                case I.LineBreakInline: target.Add(new LineBreak()); break;
                case I.CodeInline code:
                    var inlineCode = new Span { FontFamily = Mono, FontSize = 13.5, Foreground = Accent, Background = Surface };
                    Emoji.Append(inlineCode.Inlines, code.Content, 16);
                    target.Add(inlineCode);
                    break;
                case I.EmphasisInline emphasis:
                    var span = new Span();
                    if (emphasis.DelimiterChar == '~') span.TextDecorations = TextDecorations.Strikethrough;
                    else if (emphasis.DelimiterCount >= 2) span.FontWeight = FontWeights.SemiBold;
                    else span.FontStyle = FontStyles.Italic;
                    Format(span.Inlines, emphasis);
                    target.Add(span);
                    break;
                case I.LinkInline { IsImage: false } link when WebLink(link.Url) is Uri uri:
                    var anchor = Anchor(uri);
                    Format(anchor.Inlines, link);
                    target.Add(anchor);
                    break;
                case I.AutolinkInline auto:
                    if (WebLink(auto.Url) is Uri url)
                    {
                        var a = Anchor(url);
                        a.Inlines.Add(auto.Url);
                        target.Add(a);
                    }
                    else target.Add(auto.Url);
                    break;
                case I.ContainerInline nested: Format(target, nested); break;
                default: target.Add(node.ToString() ?? ""); break;
            }
        }
    }

    static Uri? WebLink(string? link) => Uri.TryCreate(link, UriKind.Absolute, out var uri) &&
        uri.Scheme is "https" or "http" && uri.Host != "" && uri.UserInfo == "" ? uri : null;

    static Hyperlink Anchor(Uri uri)
    {
        var link = new Hyperlink { Foreground = Accent, ToolTip = uri.AbsoluteUri };
        link.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { MessageBox.Show("No browser is available."); }
        };
        return link;
    }

    static void Render(StackPanel panel, M.ContainerBlock blocks)
    {
        foreach (var block in blocks)
        {
            FrameworkElement view;
            switch (block)
            {
                case Table table:
                    view = GridTable(table);
                    break;
                case M.CodeBlock code:
                    view = Code(code);
                    break;
                case M.ListBlock list:
                    var items = new StackPanel();
                    int index = int.TryParse(list.OrderedStart, out int start) ? start : 1;
                    foreach (M.ListItemBlock entry in list)
                    {
                        var row = new DockPanel { Margin = new Thickness(0, 1, 0, 2) };
                        var marker = Text(list.IsOrdered ? $"{index++}." : "•");
                        marker.MinWidth = list.IsOrdered ? 25 : 17;
                        marker.Foreground = Accent;
                        row.Children.Add(marker);
                        var body = new StackPanel();
                        Render(body, entry);
                        row.Children.Add(body);
                        items.Children.Add(row);
                    }
                    view = items;
                    break;
                case M.QuoteBlock quote:
                    var content = new StackPanel();
                    Render(content, quote);
                    view = new Border { Child = content, BorderBrush = Accent, BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(10, 0, 0, 0) };
                    break;
                case M.ThematicBreakBlock: view = new Border { Background = Line, Height = 1 }; break;
                case M.LeafBlock leaf:
                    var text = Text();
                    if (leaf is M.HeadingBlock heading)
                    {
                        text.FontSize = heading.Level == 1 ? 19 : heading.Level == 2 ? 17 : 15;
                        text.LineHeight = text.FontSize + 7;
                        text.FontWeight = FontWeights.SemiBold;
                    }
                    Format(text.Inlines, leaf.Inline);
                    view = text;
                    break;
                default: continue;
            }
            if (panel.Children.Count > 0) view.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(view);
        }
    }

    static ScrollViewer Across(UIElement content) => new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Content = content, PanningMode = PanningMode.HorizontalOnly, Focusable = false
    };

    static Border Code(M.CodeBlock code)
    {
        var source = code.Lines.ToString();
        var panel = new StackPanel();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var copy = new Button { Content = "Copy code", FontSize = 12, Padding = new Thickness(8, 4, 8, 4) };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(source); copy.Content = "Copied"; }
            catch (System.Runtime.InteropServices.COMException) { copy.Content = "Try again"; }
        };
        DockPanel.SetDock(copy, Dock.Right);
        top.Children.Add(copy);
        var label = Text((code as M.FencedCodeBlock)?.Info ?? "");
        label.Foreground = Brushes.Silver;
        label.FontSize = 12;
        label.MaxHeight = 22;
        top.Children.Add(label);
        panel.Children.Add(top);
        var body = Text(source);
        body.FontFamily = Mono;
        body.FontSize = 13;
        body.TextWrapping = TextWrapping.NoWrap;
        panel.Children.Add(Across(body));
        return new Border { Child = panel, Background = Surface, CornerRadius = new CornerRadius(9), Padding = new Thickness(11) };
    }

    static Border GridTable(Table table)
    {
        var grid = new Grid();
        if (table.Count * table.ColumnDefinitions.Count > 500) throw new FormatException();
        foreach (var definition in table.ColumnDefinitions) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foreach (TableRow row in table)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            int column = 0;
            foreach (TableCell cell in row)
            {
                var label = Text();
                label.FontSize = 13.5;
                label.LineHeight = 19;
                label.MaxWidth = 235;
                label.FontWeight = row.IsHeader ? FontWeights.SemiBold : FontWeights.Normal;
                if (cell.FirstOrDefault() is M.LeafBlock value) Format(label.Inlines, value.Inline);
                label.TextAlignment = table.ColumnDefinitions[column].Alignment switch
                {
                    TableColumnAlign.Right => TextAlignment.Right, TableColumnAlign.Center => TextAlignment.Center, _ => TextAlignment.Left
                };
                var box = new Border
                {
                    Child = label, Background = row.IsHeader ? Line : Surface,
                    BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(11, 7, 11, 7)
                };
                Grid.SetRow(box, grid.RowDefinitions.Count - 1);
                Grid.SetColumn(box, column++);
                grid.Children.Add(box);
            }
        }
        return new Border { HorizontalAlignment = HorizontalAlignment.Left, Child = Across(grid), BorderBrush = Line, BorderThickness = new Thickness(1) };
    }
}
