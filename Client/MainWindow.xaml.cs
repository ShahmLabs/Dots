using System;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    readonly Forms.NotifyIcon tray = new() { Icon = System.Drawing.SystemIcons.Application, Text = "Dots", Visible = true };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    bool exiting;
    State? last;
    DateTime lastAlert;
    readonly string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dots");
    public MainWindow()
    {
        InitializeComponent();
        Directory.CreateDirectory(data);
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
        Tabs.SelectedIndex = 0;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Dots", null, (_, _) => Open());
        menu.Items.Add("Stop work", null, async (_, _) => await Call(new("stop")));
        menu.Items.Add("Exit client", null, (_, _) => { exiting = true; Close(); });
        tray.ContextMenuStrip = menu;
        tray.Click += (_, e) => { if (e is Forms.MouseEventArgs { Button: Forms.MouseButtons.Left }) Open(); };
        tray.BalloonTipClicked += (_, _) => Open();
        Closing += (_, e) => { if (!exiting) { e.Cancel = true; Hide(); } else tray.Dispose(); };
        timer.Tick += async (_, _) => { if (serial.CurrentCount > 0) await Call(new("state")); };
        Loaded += async (_, _) => { Input.Focus(); await Call(new("state")); timer.Start(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Hide();
            if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control) { NavigateTo(0); Input.Focus(); }
        };
    }
    void Open() { Show(); WindowState = WindowState.Normal; Activate(); }
    static void Bind(ListBox list, Item[] items)
    {
        if (list.ItemsSource is Item[] old && old.SequenceEqual(items)) return;
        var selected = list.SelectedItem as Item;
        list.ItemsSource = items;
        if (selected != null) list.SelectedItem = items.FirstOrDefault(i => i.Id == selected.Id && i.Digest == selected.Digest);
        if (list.Name == "Chat" && items.Length > 0)
            list.Dispatcher.InvokeAsync(() => list.ScrollIntoView(items.Last()), DispatcherPriority.Loaded);
    }
    async Task<bool> Call(Request q)
    {
        await serial.WaitAsync();
        try
        {
            var s = await link.Call(q);
            Status.Text = s.Status;
            Mode.Text = link.Remote ? "Paired to desktop" : "Local desktop";
            Stop.Content = s.Status == "Stopped" && !link.Remote ? "\uE768" : "\uE71A";
            Stop.ToolTip = s.Status == "Stopped" && !link.Remote ? "Resume" : "Emergency stop";
            Pause.Content = s.Status == "Paused" ? "\uE768" : "\uE769";
            Pause.ToolTip = s.Status == "Paused" ? "Resume" : "Pause";
            DotName.Text = s.Name;
            if (last == null || last.Name != s.Name || last.Instructions != s.Instructions)
            {
                ProfileName.Text = s.Name; Instructions.Text = s.Instructions;
            }
            Model.Text = s.Model == "" ? "Model selection · 27B, 9B, 4B" : "Last used · " + s.Model;
            Bind(Scheduled, s.Scheduled ?? []);
            SetProp(new WindowInteropHelper(this).Handle, "Dots.Status.v1", s.Status switch
            {
                "Ready" or "Ready · offline tools" => 1,
                "Investigating" => 2,
                "Awaiting approval" => 3,
                _ => 4
            });
            if (q.Op != "state") Notice.Text = s.Notice;
            if (q.Op == "code") Pairing.Text = s.Secret;
            if (q.Op == "pair") Pairing.Clear();
            NothingPending.Visibility = s.Approvals.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Pending.Visibility = s.Approvals.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Review.Background = s.Approvals.Length > 0 ? System.Windows.Media.Brushes.DarkGoldenrod : System.Windows.Media.Brushes.Transparent;
            Chat.Visibility = s.Chat.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            Empty.Visibility = s.Chat.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Bind(Chat, s.Chat); Bind(Tasks, s.Tasks); Bind(Approvals, s.Approvals); Bind(Memory, s.Memory); Bind(Devices, s.Devices);
            var newest = s.Chat.LastOrDefault();
            if (!s.Quiet && !IsActive && Mute.IsChecked != true && last != null && DateTime.Now > lastAlert.AddMinutes(2)
                && (s.Approvals.Length > last.Approvals.Length || newest != last.Chat.LastOrDefault() && newest?.Title.StartsWith("You") == false))
            {
                tray.ShowBalloonTip(5000, "Dots", s.Approvals.Length > 0 ? "Review pending changes" : "New message", Forms.ToolTipIcon.Info);
                lastAlert = DateTime.Now;
            }
            if (s.Quiet) reader?.SpeakAsyncCancelAll();
            else if (Speak.IsChecked == true && last != null && newest is { Mine: false } && newest != last.Chat.LastOrDefault() && IsActive)
            {
                try { reader ??= new(); reader.SpeakAsync(newest.Body); }
                catch (Exception) { Speak.IsChecked = false; Notice.Text = "Local speech unavailable."; }
            }
            last = s;
            tray.Text = "Dots · " + s.Status;
            return s.Notice == "" || s.Notice == "Remembered." || s.Notice.StartsWith("Review");
        }
        catch (Exception)
        {
            SetProp(new WindowInteropHelper(this).Handle, "Dots.Status.v1", 5);
            Status.Text = "Disconnected · retrying";
            if (q.Op != "state") Notice.Text = "No confirmation received. Check history before retrying.";
            return false;
        }
        finally { serial.Release(); }
    }
    async void SendClick(object sender, RoutedEventArgs e)
    {
        var text = Input.Text.Trim();
        if (text == "") return;
        Input.Clear();
        if (await Call(new("send", text)) && last?.Notice.StartsWith("Review") == true) NavigateTo(2);
    }
    void MessageKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; SendClick(sender, e); } }
    async void StopClick(object sender, RoutedEventArgs e) => await Call(new(Stop.ToolTip.ToString() == "Resume" ? "resume" : "stop"));
    async void PauseClick(object sender, RoutedEventArgs e) => await Call(new(last?.Status == "Paused" ? "resume" : "pause"));
    void Navigate(object sender, RoutedEventArgs e) => NavigateTo(int.Parse((string)((Button)sender).Tag));
    void NavigateTo(int i)
    {
        Tabs.SelectedIndex = i;
        Heading.Text = ((TabItem)Tabs.Items[i]).Header.ToString();
        Notice.Text = "";
        if (i == 0) Input.Focus();
    }
    void Typing(object sender, TextChangedEventArgs e) => Hint.Visibility = Input.Text == "" ? Visibility.Visible : Visibility.Hidden;
    void ToolsClick(object sender, RoutedEventArgs e) { var menu = ((Button)sender).ContextMenu; menu.PlacementTarget = (Button)sender; menu.IsOpen = true; }
    void ChooseTool(object sender, RoutedEventArgs e) => Compose((string)((MenuItem)sender).Tag);
    void Compose(string s) { Input.Text = s; Input.Focus(); Input.CaretIndex = s.Length; }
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
    void MemorySelected(object sender, SelectionChangedEventArgs e) => Fact.Text = (Memory.SelectedItem as Item)?.Body ?? "";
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
