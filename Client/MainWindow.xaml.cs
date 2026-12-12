using System;
using System.IO;
using System.Linq;
using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace Dots;
public partial class MainWindow : Window
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SetProp(IntPtr hwnd, string key, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    SpeechRecognitionEngine? recognizer;
    SpeechSynthesizer? reader;
    readonly Connection link = new();
    readonly SemaphoreSlim serial = new(1);
    readonly Forms.NotifyIcon tray = new() { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!), Text = "Dots", Visible = true };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly ObservableCollection<Item> messages = new();
    string replying = "", motion = "";
    bool exiting, sending;
    State? last;
    int alertPage;
    DateTime lastFinding;
    readonly string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dots");
    public MainWindow()
    {
        InitializeComponent();
        bool startHidden = Environment.GetCommandLineArgs().Contains("--tray");
        if (startHidden) { ShowActivated = false; ShowInTaskbar = false; WindowState = WindowState.Minimized; }
        Chat.ItemsSource = messages;
        IsVisibleChanged += (_, _) =>
        {
            Animate(IsVisible ? Status.Text : "Hidden");
            timer.Interval = TimeSpan.FromMilliseconds(IsVisible ? 350 : 6000);
            if (IsVisible && last != null) Display(last.Chat, last.Draft);
            else if (!IsVisible && followChat) messages.Clear();
        };
        Directory.CreateDirectory(data);
        var channel = Path.Combine(data, "discord-channel.txt");
        if (File.Exists(channel)) ChannelLink.Text = File.ReadAllText(channel).Trim();
        initialChannel = ChannelLink.Text;
        var settings = Path.Combine(data, "notifications.txt");
        CheckBox[] choices = [Replies, Reminders, Requests, Findings, Mute];
        if (File.Exists(settings))
        {
            var enabled = File.ReadAllLines(settings);
            foreach (var option in choices) option.IsChecked = enabled.Contains(option.Name);
        }
        foreach (var option in choices) option.Click += (_, _) =>
        {
            try { File.WriteAllLines(settings, choices.Where(c => c.IsChecked == true).Select(c => c.Name)); }
            catch (Exception) { Notice.Text = "Could not save notification preferences."; }
        };
        SourceInitialized += (_, _) =>
        {
            int dark = 1;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, 4);
            int show = RegisterWindowMessage("Dots.Show.v1");
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(
                (IntPtr h, int message, IntPtr w, IntPtr l, ref bool handled) =>
                {
                    if (message == show && show != 0) { Open(); NavigateTo(0); handled = true; }
                    return IntPtr.Zero;
                });
        };
        Closed += (_, _) => { recognizer?.Dispose(); reader?.Dispose(); };
        foreach (Button b in Rail.Children) b.Margin = new Thickness(0, 0, 0, 6);
        NavigateTo(0);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Dots", null, (_, _) => Open());
        menu.Items.Add("Stop work", null, async (_, _) => await Call(new("stop")));
        menu.Items.Add("Exit client", null, (_, _) => { exiting = true; Close(); });
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Open(); };
        tray.BalloonTipClicked += (_, _) => { Open(); NavigateTo(alertPage); };
        Closing += (_, e) => { if (!exiting) { e.Cancel = true; Hide(); } else tray.Dispose(); };
        qrLifetime.Tick += (_, _) => ClearPairing();
        reveal.Tick += (_, _) => AdvanceDraft();
        timer.Tick += async (_, _) => { if (serial.CurrentCount > 0) { await Call(new("state")); _ = CheckUpdate(false); } };
        Loaded += async (_, _) =>
        {
            if (startHidden) { startHidden = false; Hide(); } else Input.Focus();
            await Call(new("state"));
            timer.Start();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Hide();
            if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control) { NavigateTo(0); Input.Focus(); }
        };
    }
    internal void Open() { ShowInTaskbar = true; ShowActivated = true; Show(); WindowState = WindowState.Normal; Activate(); }
    static void Bind(ListBox list, Item[] items)
    {
        if (list.ItemsSource is Item[] old && old.SequenceEqual(items)) return;
        var selected = list.SelectedItem as Item;
        list.ItemsSource = items;
        if (selected != null) list.SelectedItem = items.FirstOrDefault(i => i.Id == selected.Id && i.Digest == selected.Digest);

    }
    void Animate(string state)
    {
        if (!IsVisible) state = "Hidden";
        if (state == motion) return;
        motion = state;
        var transforms = (TransformGroup)Eyes.RenderTransform;
        var blink = (ScaleTransform)transforms.Children[0];
        var look = (TranslateTransform)transforms.Children[1];
        var bob = (TranslateTransform)Face.RenderTransform;
        blink.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        look.BeginAnimation(TranslateTransform.XProperty, null);
        bob.BeginAnimation(TranslateTransform.YProperty, null);
        Face.Opacity = 1;
        if (!IsVisible || !SystemParameters.ClientAreaAnimation) return;
        if (state is "Investigating" or "Queued")
            look.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-6, 6, TimeSpan.FromMilliseconds(620)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        else if (state is "Responding" or "Awaiting approval")
            bob.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, state == "Responding" ? -2 : -4, TimeSpan.FromMilliseconds(state == "Responding" ? 180 : 650)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        else if (state.StartsWith("Ready"))
        {
            var animation = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(5) };
            foreach (var (time, value) in new[] { (0, 1.0), (4450, 1.0), (4540, .12), (4630, 1.0) })
                animation.KeyFrames.Add(new LinearDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(time))));
            blink.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
        }
        else Face.Opacity = .5;
    }
    bool followChat = true;
    void ChatScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer scroller || scroller.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled) return;
        if (e.ExtentHeightChange != 0 && followChat) scroller.ScrollToEnd();
        else if (e.VerticalChange != 0) followChat = scroller.ScrollableHeight - scroller.VerticalOffset < 32;
    }
    readonly DispatcherTimer reveal = new() { Interval = TimeSpan.FromMilliseconds(32) };
    Item[] pendingChat = [];
    string targetText = "", shownText = "";
    bool finishing;

    readonly System.Collections.Generic.Stack<string> pages = new();
    void LiveChat()
    {
        pages.Clear();
        Newer.Visibility = Latest.Visibility = Visibility.Collapsed;
        followChat = true;
    }
    async void PageChat(object sender, RoutedEventArgs args)
    {
        if (last == null || messages.Count == 0 || !serial.Wait(0)) return;
        try
        {
            if (sender == Latest || sender == Newer && pages.Count <= 1)
            {
                LiveChat();
                Display(last.Chat, last.Draft);
                return;
            }
            string cursor = sender == Older ? messages[0].Id : pages.ElementAt(1);
            var page = await link.Call(new("history", Id: cursor));
            if (page.Chat.Length == 0) { Older.Visibility = Visibility.Collapsed; return; }
            if (sender == Older) pages.Push(cursor); else pages.Pop();
            reveal.Stop();
            Newer.Visibility = Latest.Visibility = Visibility.Visible;
            Older.Visibility = page.Chat.Length == 40 ? Visibility.Visible : Visibility.Collapsed;
            followChat = false;
            Paint(page.Chat, "");
            Chat.ScrollIntoView(sender == Older ? messages.Last() : messages.First());
        }
        catch (Exception) { Notice.Text = "Couldn’t load earlier messages."; }
        finally { serial.Release(); }
    }
    void Display(Item[] chat, string draft)
    {
        if (pages.Count != 0) return;
        Older.Visibility = chat.Length == 40 ? Visibility.Visible : Visibility.Collapsed;
        bool incoming = draft == "" && last != null && chat.LastOrDefault() is { Digest: "answer" } reply &&
            last.Chat.LastOrDefault()?.Id != reply.Id && last.Status is "Queued" or "Investigating" or "Responding";
        if (draft == "" && !incoming)
        {
            reveal.Stop();
            targetText = shownText = "";
            pendingChat = [];
            Paint(chat, "");
            return;
        }
        finishing = incoming;
        pendingChat = chat;
        targetText = incoming ? chat[^1].Body : draft;
        if (!targetText.StartsWith(shownText, StringComparison.Ordinal)) shownText = "";
        if (!reveal.IsEnabled) AdvanceDraft();
    }

    void AdvanceDraft()
    {
        if (!IsVisible) { reveal.Stop(); return; }
        int remaining = targetText.Length - shownText.Length;
        int end = Math.Min(targetText.Length, shownText.Length + Math.Max(3, remaining / 12));
        if (end > 0 && end < targetText.Length && char.IsHighSurrogate(targetText[end - 1])) end++;
        shownText = targetText[..end];
        if (end == targetText.Length) reveal.Stop(); else reveal.Start();
        if (finishing && end == targetText.Length)
        {
            Paint(pendingChat, "");
            shownText = targetText = "";
            pendingChat = [];
        }
        else Paint(finishing ? pendingChat[..^1] : pendingChat, shownText);
    }

    void Paint(Item[] chat, string draft)
    {
        var rows = draft == "" ? chat : chat.Append(new Item("draft", "Writing", draft)).ToArray();
        Chat.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (messages.SequenceEqual(rows)) return;
        int i = 0;
        while (i < rows.Length && i < messages.Count && rows[i] == messages[i]) i++;
        if (rows.Length == messages.Count && i == rows.Length - 1 && rows[i].Id == "draft")
        {
            messages[i] = rows[i];
            i++;
        }
        while (messages.Count > i) messages.RemoveAt(messages.Count - 1);
        for (; i < rows.Length; i++) messages.Add(rows[i]);
        if (rows.Length > 0 && followChat) Dispatcher.InvokeAsync(() => { if (messages.Count > 0) Chat.ScrollIntoView(messages.Last()); }, DispatcherPriority.Loaded);
    }
    void ClearReply(object? sender, RoutedEventArgs e) { replying = ""; ReplyBar.Visibility = Visibility.Collapsed; }
    async void ReactionClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border { DataContext: Item item } && item.Reaction != "")
            await Call(new("react", item.Reaction, item.Id));
    }
    void ReferenceChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is Item item) Emoji.Reference((TextBlock)sender, item.Quote);
    }
    void ReferenceClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBlock { DataContext: Item item }) return;
        if (messages.FirstOrDefault(m => m.Id == item.Parent) is { } source) Chat.ScrollIntoView(source);
        else Notice.Text = "Open earlier messages to see the original.";
    }
    void MessageMenu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { DataContext: Item item } target || item.Id is "draft" or "sending") return;
        e.Handled = true;
        var panel = new StackPanel();
        var menu = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            StaysOpen = false, AllowsTransparency = true,
            Child = new Border { Background = new SolidColorBrush(Color.FromRgb(43,43,43)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(66,66,66)), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(15), Padding = new Thickness(6), Child = panel }
        };
        var reactions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,0,0,4) };
        panel.Children.Add(reactions);
        foreach (var (symbol, label) in new[] { ("❤️","Love"), ("👍","Like"), ("👎","Dislike"), ("😂","Laugh"), ("👀","Eyes"), ("🔥","Fire") })
        {
            var icon = new ReactionIcon { Width = 22, Height = 22, DataContext = symbol };
            icon.Show(symbol);
            var b = new Button { Content = icon, ToolTip = label, Width = 38, Height = 38,
                Style = (Style)FindResource(typeof(Button)), Padding = new Thickness(0),
                Background = item.Reaction == symbol ? new SolidColorBrush(Color.FromRgb(17,93,130)) : Brushes.Transparent };
            System.Windows.Automation.AutomationProperties.SetName(b, label);
            b.Click += async (_, _) => { menu.IsOpen = false; await Call(new("react", symbol, item.Id)); };
            reactions.Children.Add(b);
        }
        void Option(string glyph, string label, Action action)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Width = 196 };
            row.Children.Add(new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Text = glyph, Width = 28, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = label });
            var b = new Button { Content = row, Background = Brushes.Transparent, Style = (Style)FindResource(typeof(Button)) };
            b.Click += (_, _) => { menu.IsOpen = false; action(); };
            panel.Children.Add(b);
        }
        Option("\uE97A", "Reply", () => { replying = item.Id; Emoji.Reference(Quoted, item.Preview); ReplyBar.Visibility = Visibility.Visible; Input.Focus(); });
        Option("\uE8C8", "Copy", () => { try { Clipboard.SetText(item.Body); } catch (COMException) { Notice.Text = "Clipboard is busy."; } });
        menu.IsOpen = true;
    }
    async Task<bool> Call(Request q)
    {
        await serial.WaitAsync();
        try
        {
            if (q.Op is "pair" or "send" || last == null) LiveChat();
            if (q.Op == "state" && last != null) q = q with { Id = last.Version };
            var s = await link.Call(q, q.Op == "send" ? () => Display((last?.Chat ?? []).Append(new Item("sending", "You   Sending", q.Text, Receipt: "Sent")).ToArray(), "") : null);
            if (q.Op == "react" && pages.Count > 0)
            {
                var page = await link.Call(new("history", Id: pages.Peek()));
                Paint(page.Chat, "");
            }
            if (s.Unchanged && last != null)
            {
                timer.Interval = TimeSpan.FromMilliseconds(!IsVisible ? 6000 : s.Status is "Queued" or "Investigating" or "Responding" ? 65 : 2000);
                if (last.Draft != s.Draft) last = last with { Draft = s.Draft };
                if (IsVisible) Display(last.Chat, s.Draft);
                return true;
            }
            timer.Interval = TimeSpan.FromMilliseconds(!IsVisible ? 5000 : s.Status is "Queued" or "Investigating" or "Responding" ? 65 : 2000);
            Animate(s.Status);
            Status.Text = s.Status;
            ObserveApps.IsChecked = s.ObserveApps;
            Observation.Visibility = BotSettings.Visibility = link.Remote ? Visibility.Collapsed : Visibility.Visible;
            BotStatus.Text = s.DiscordStatus;
            bool configured = s.DiscordStatus != "Not connected";
            BotSetup.Visibility = configured ? Visibility.Collapsed : Visibility.Visible;
            MonitorServer.IsChecked = s.MonitorServer;
            ServerSettings.Visibility = DisconnectBot.Visibility = configured ? Visibility.Visible : Visibility.Collapsed;
            GetCode.Visibility = LocalDevices.Visibility = link.Remote ? Visibility.Collapsed : Visibility.Visible;
            Mode.Text = link.Remote ? "Paired · Get a new code on the host PC" : "Local desktop";
            Stop.Content = s.Status == "Stopped" && !link.Remote ? "\uE768" : "\uE71A";
            Stop.ToolTip = s.Status == "Stopped" && !link.Remote ? "Resume" : "Emergency stop";
            Pause.Content = s.Status == "Paused" ? "\uE768" : "\uE769";
            Pause.ToolTip = s.Status == "Paused" ? "Resume" : "Pause";
            DotName.Text = s.Name;
            if (last == null || last.Name != s.Name || last.Instructions != s.Instructions)
            {
                ProfileName.Text = s.Name; Instructions.Text = s.Instructions;
            }
            Model.Text = (s.Model == "" ? "Model selection · 27B, 9B, 4B" : "Last used · " + s.Model) + "\nDiscord · " + s.DiscordStatus;
            Bind(Scheduled, s.Scheduled ?? []);
            SetProp(new WindowInteropHelper(this).Handle, "Dots.Status.v1", s.Status switch
            {
                "Ready" or "Ready · offline tools" => 1,
                "Investigating" or "Responding" or "Queued" => 2,
                "Awaiting approval" => 3,
                _ => 4
            });
            if (q.Op != "state") Notice.Text = s.Notice;
            if (q.Op == "code") ShowPairing(s.Secret);
            else if (last != null && s.Devices.Length > last.Devices.Length) ClearPairing();
            if (q.Op == "pair") Pairing.Clear();
            NothingPending.Visibility = s.Approvals.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Pending.Visibility = s.Approvals.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Review.Foreground = s.Approvals.Length > 0 ? Brushes.DeepSkyBlue : Brushes.WhiteSmoke;
            NoTasks.Visibility = s.Tasks.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            NoMemory.Visibility = s.Memory.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            NoScheduled.Visibility = s.Scheduled?.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            if (IsVisible) Display(s.Chat, s.Draft);
            Bind(Tasks, s.Tasks); Bind(Approvals, s.Approvals); Bind(Memory, s.Memory); Bind(Devices, s.Devices);
            var newest = s.Chat.LastOrDefault();
            NotificationState.Text = s.Quiet ? "Desktop quiet mode is active." : "Previews are hidden. Desktop quiet hours apply.";
            if (!s.Quiet && !IsActive && Mute.IsChecked != true && last != null)
            {
                bool review = Requests.IsChecked == true && s.Approvals.Any(a => !last.Approvals.Any(old => old.Id == a.Id));
                string? title = review ? "Review pending changes" : null;
                if (!review && newest is { Mine: false } && newest.Id != last.Chat.LastOrDefault()?.Id)
                {
                    title = newest.Digest switch
                    {
                        "ack" or "review" => null,
                        "reminder" => Reminders.IsChecked == true ? "Reminder" : null,
                        "alert" => Findings.IsChecked == true && DateTime.Now > lastFinding.AddMinutes(2) ? "New finding" : null,
                        _ => Replies.IsChecked == true ? "New message" : null
                    };
                    if (title != null && newest.Digest == "alert") lastFinding = DateTime.Now;
                }
                if (title != null)
                {
                    alertPage = review ? 2 : 0;
                    tray.ShowBalloonTip(5000, "Dots", title, Forms.ToolTipIcon.Info);
                }
            }
            if (s.Quiet) reader?.SpeakAsyncCancelAll();
            else if (Speak.IsChecked == true && newest?.Digest != "inbox" && last != null && newest is { Mine: false } && newest.Id != last.Chat.LastOrDefault()?.Id && IsActive)
            {
                try { reader ??= new(); reader.SpeakAsync(ReplyBody.PlainText(newest.Body)); }
                catch (Exception) { Speak.IsChecked = false; Notice.Text = "Local speech unavailable."; }
            }
            last = s;
            tray.Text = "Dots · " + s.Status;
            return s.Accepted;
        }
        catch (Exception)
        {
            SetProp(new WindowInteropHelper(this).Handle, "Dots.Status.v1", 5);
            if (last != null && q.Op == "send") Display(last.Chat, "");
            last = null;
            Animate("Offline");
            timer.Interval = TimeSpan.FromSeconds(3);
            Status.Text = "Disconnected · retrying";
            if (q.Op != "state") Notice.Text = "No confirmation received. Check history before retrying.";
            return false;
        }
        finally { serial.Release(); }
    }
    async void SendClick(object sender, RoutedEventArgs e)
    {
        var text = Input.Text;
        if (sending || string.IsNullOrWhiteSpace(text)) return;
        string parent = replying;
        sending = true;
        followChat = true;
        try
        {
            if (!await Call(new("send", text.Trim(), parent))) return;
            if (Input.Text == text) Input.Clear();
            if (replying == parent) ClearReply(null, e);
            if (last?.Notice.StartsWith("Review") == true) NavigateTo(2);
        }
        finally { sending = false; }
    }
    void MessageKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; SendClick(sender, e); } }
    async void MonitoringClick(object sender, RoutedEventArgs e)
    {
        if (!await Call(new("monitor-server", MonitorServer.IsChecked == true ? "on" : "off")))
            MonitorServer.IsChecked = last?.MonitorServer == true;
    }
    async void ObservationClick(object sender, RoutedEventArgs e)
    {
        if (!await Call(new("observe", ObserveApps.IsChecked == true ? "on" : "off")))
            ObserveApps.IsChecked = last?.ObserveApps == true;
    }
    async void StopClick(object sender, RoutedEventArgs e) => await Call(new(Stop.ToolTip.ToString() == "Resume" ? "resume" : "stop"));
    async void PauseClick(object sender, RoutedEventArgs e) => await Call(new(last?.Status == "Paused" ? "resume" : "pause"));
    void Navigate(object sender, RoutedEventArgs e) => NavigateTo(int.Parse((string)((Button)sender).Tag));
    readonly DispatcherTimer qrLifetime = new() { Interval = TimeSpan.FromMinutes(2) };
    void ClearPairing()
    {
        qrLifetime.Stop();
        if (QrPanel.Visibility == Visibility.Visible) Pairing.Clear();
        PairQr.Source = null;
        QrPanel.Visibility = Visibility.Collapsed;
    }
    void ShowPairing(string details)
    {
        ClearPairing();
        if (details == "") return;
        using var qr = QRCoder.QRCodeGenerator.GenerateQrCode("dots:1 " + details, QRCoder.QRCodeGenerator.ECCLevel.M);
        using var image = new QRCoder.PngByteQRCode(qr);
        using var bytes = new MemoryStream(image.GetGraphic(6));
        var bitmap = new System.Windows.Media.Imaging.BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        bitmap.StreamSource = bytes;
        bitmap.EndInit();
        PairQr.Source = bitmap;
        Pairing.Text = details;
        QrHint.Text = details.StartsWith("127.") ? "Emulator only · expires in 2 minutes" :
            "On your phone, connect to Tailscale and scan in Dots. This code works once for 2 minutes.";
        QrPanel.Visibility = Visibility.Visible;
        qrLifetime.Start();
    }

    void NavigateTo(int i)
    {
        if (i != 8) ClearPairing();
        if (i != 7) BotToken.Clear();
        BackButton.Tag = i is 7 or 8 || i == 6 && Tabs.SelectedIndex == 4 ? "4" : "0";
        BackButton.Visibility = i == 0 ? Visibility.Collapsed : Visibility.Visible;
        Bell.Visibility = i == 6 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in Rail.Children.Cast<Button>().Append(SettingsButton))
        {
            int page = int.Parse((string)button.Tag);
            button.Background = page == (i is 7 or 8 ? 4 : i) ? new SolidColorBrush(Color.FromRgb(42, 62, 73)) : Brushes.Transparent;
        }
        Tabs.SelectedIndex = i;
        Identity.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
        Heading.Text = ((TabItem)Tabs.Items[i]).Header.ToString();
        Notice.Text = "";
        if (i == 0) Input.Focus();
    }
    void Typing(object sender, TextChangedEventArgs e) => Hint.Visibility = Input.Text == "" ? Visibility.Visible : Visibility.Hidden;
    void ToolsClick(object sender, RoutedEventArgs e) { var menu = ((Button)sender).ContextMenu; menu.PlacementTarget = (Button)sender; menu.IsOpen = true; }
    void ChooseTool(object sender, RoutedEventArgs e) => Compose((string)((MenuItem)sender).Tag);
    void Compose(string s) { Input.Text = s; Input.Focus(); Input.CaretIndex = s.Length; }
    async void ConnectDiscord(object sender, RoutedEventArgs e)
    {
        if (link.Remote) return;
        var match = Regex.Match(ChannelLink.Text.Trim(), @"^(?:https://discord\.com/channels/([0-9]{17,20})/)?([0-9]{17,20})/?$");
        string owner = OwnerId.Text.Trim();
        if (!match.Success || (owner != "" && !Regex.IsMatch(owner, @"^[0-9]{17,20}$")))
        {
            Notice.Text = "Use a channel ID or channel link and leave the user ID blank for a personal bot.";
            return;
        }
        var bytes = Encoding.UTF8.GetBytes(BotToken.Password.Trim());
        BotToken.Clear();
        string encrypted;
        try { encrypted = Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
        catch (CryptographicException) { Notice.Text = "Windows could not protect the bot token."; return; }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        string guild = match.Groups[1].Success ? match.Groups[1].Value : "0";
        string ids = $"{guild} {match.Groups[2].Value} {(owner == "" ? "0" : owner)}";
        await Call(new("discord-connect", encrypted, ids));
    }
    async void DisconnectDiscord(object sender, RoutedEventArgs e)
    {
        if (link.Remote || MessageBox.Show(this, "Disconnect Discord and remove the saved bot token from this PC?",
            "Dots", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Call(new("discord-disconnect"));
    }
    void Dictate(object sender, RoutedEventArgs e)
    {
        if (recognizer != null) { recognizer.RecognizeAsyncCancel(); return; }
        try
        {
            recognizer = new SpeechRecognitionEngine();
            recognizer.LoadGrammar(new DictationGrammar());
            recognizer.SetInputToDefaultAudioDevice();
            recognizer.RecognizeCompleted += (_, args) => Dispatcher.InvokeAsync(() =>
            {
                if (args.Result != null) Compose(Input.Text + args.Result.Text);
                recognizer?.Dispose(); recognizer = null; Mic.Content = "\uE720";
            });
            recognizer.RecognizeAsync(RecognizeMode.Single);
            Mic.Content = "\uE71A";
        }
        catch (Exception) { recognizer?.Dispose(); recognizer = null; Notice.Text = "No local recognizer or microphone available."; }
    }
    void MemorySelected(object sender, SelectionChangedEventArgs e)
    {
        Fact.Text = (Memory.SelectedItem as Item)?.Body ?? "";
        EditFact.Visibility = Forget.Visibility = Memory.SelectedItem == null ? Visibility.Collapsed : Visibility.Visible;
    }
    void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var list = (ListBox)sender;
        var selected = list.SelectedItem as Item;
        var visible = selected == null ? Visibility.Collapsed : Visibility.Visible;
        if (list == Tasks) TaskActions.Visibility = selected != null && Regex.IsMatch(selected.Title, @"^(Queued|Paused|Investigating)\b") ? Visibility.Visible : Visibility.Collapsed;
        if (list == Devices) Revoke.Visibility = visible;
        if (list == Approvals)
        {
            ApprovalActions.Visibility = visible;
            bool reply = selected?.Title == "Reply in Discord";
            Revise.Visibility = reply ? Visibility.Visible : Visibility.Collapsed;
            Approve.Content = reply ? "Approve & post" : "Approve selected";
        }
        if (list == Scheduled)
        {
            ScheduleActions.Visibility = visible;
            ScheduleToggle.Visibility = selected?.Title.StartsWith("Once") == true ? Visibility.Collapsed : Visibility.Visible;
            ScheduleToggle.Content = selected?.Title.StartsWith("Paused") == true ? "Resume" : "Pause";
        }
    }
    async void EditReply(object sender, RoutedEventArgs e)
    {
        if (Approvals.SelectedItem is not Item { Title: "Reply in Discord" } draft) return;
        var field = new TextBox
        {
            Text = draft.Detail, AcceptsReturn = true, MaxLength = 1500, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var panel = new DockPanel { Margin = new Thickness(16) };
        var dialog = new Window
        {
            Owner = this, Title = "Edit Discord reply", Content = panel, Width = Math.Min(Width, 500), Height = 290,
            MinWidth = 340, MinHeight = 220, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Resources = Resources, Background = Background, FontFamily = FontFamily, FontSize = FontSize, ShowInTaskbar = false
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var save = new Button { Content = "Save draft", Style = (Style)FindResource("Primary") };
        save.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        buttons.Children.Add(save);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(field);
        dialog.Loaded += (_, _) => { field.Focus(); field.CaretIndex = field.Text.Length; };
        if (dialog.ShowDialog() == true)
            await Call(new("revise-reply", field.Text, draft.Id, Digest: draft.Digest));
    }
    async void ActionClick(object sender, RoutedEventArgs e)
    {
        string op = (string)((Button)sender).Tag;
        if (op == "profile") { await Call(new("profile", Instructions.Text, ProfileName.Text)); return; }
        if (op == "remind") { Compose("Remind me in 15 minutes to "); return; }
        if (op == "health") { await Call(new("send", "How is my computer running?")); return; }
        if (op == "local") { link.Local(); last = null; await Call(new("state")); return; }
        if (op == "pair") { await Call(new("pair", Pairing.Text.Trim())); return; }
        if (op == "help") { await Call(new("send", "/help")); return; }
        if (op == "export" && last != null)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "memory.json", Filter = "JSON|*.json" };
            if (dialog.ShowDialog() == true)
                try { File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(last.Memory)); }
                catch (IOException) { Notice.Text = "Could not save the export."; }
            return;
        }
        if (op == "add") { if (await Call(new("send", "/remember " + Fact.Text))) Fact.Clear(); return; }
        var item = (op switch { "unschedule" or "toggle" => Scheduled, "cancel" => Tasks, "forget" or "edit" => Memory, "revoke" => Devices, _ => Approvals }).SelectedItem as Item;
        if (item == null && op is not ("backup" or "code")) { Notice.Text = "Select an entry first."; return; }
        await Call(new(op == "unschedule" ? "cancel" : op, op == "edit" ? Fact.Text : "", item?.Id ?? "", Digest: item?.Digest ?? ""));
    }
}
