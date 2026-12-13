using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Ecu.Uart;

namespace Ecu.Simulator;

public partial class UartWindow : Window
{
    readonly LevelModel model;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    readonly Queue<string> lines = new();
    bool dirty, closing, selecting;
    string? path;
    Profile? profile;
    CancellationTokenSource? cancel;
    Task? running;
    internal UartWindow(LevelModel model)
    {
        this.model = model;
        InitializeComponent();
        timer.Tick += (_,_) => Refresh();
        timer.Start();
        Closed += (_,_) => timer.Stop();
        Closing += CloseSession;
        Samples.SelectedIndex = 0;
        Scan();
        Refresh();
    }

    void Refresh()
    {
        var state = model.View.State;
        EcuView.Text = $"ECU   {state.State}     値  {state.Value}";
        lock (lines)
        {
            if (!dirty) return;
            Traffic.Text = string.Join(Environment.NewLine,lines);
            dirty = false;
        }
        Traffic.ScrollToEnd();
    }

    void Log(string message)
    {
        lock (lines)
        {
            if (lines.Count >= 100) lines.Dequeue();
            lines.Enqueue($"{DateTime.Now:HH:mm:ss.fff}  " + (message.Length <= 1200 ? message : message[..1200] + " …"));
            dirty = true;
        }
    }
    void Clear(object sender, RoutedEventArgs args) { lock (lines) { lines.Clear(); dirty = true; } }

    void Choose(object sender, SelectionChangedEventArgs args)
    {
        if (!selecting && Samples.SelectedItem is ComboBoxItem item)
            LoadProfile(Path.Combine(AppContext.BaseDirectory,"Uart",item.Tag + ".json"));
    }
    void Browse(object sender, RoutedEventArgs args)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "UART 製品設定|*.json" };
        if (dialog.ShowDialog(this) == true) LoadProfile(dialog.FileName,true);
    }
    void Reload(object sender, RoutedEventArgs args) { if (path != null) LoadProfile(path,true); }

    void LoadProfile(string file, bool custom = false)
    {
        try
        {
            var next = Profile.Load(file);
            path = file;
            profile = next;
            if (custom) Samples.SelectedIndex = -1;
            FileLabel.Text = Path.GetFileName(file);
            FileLabel.ToolTip = file;
            Summary.Text = next.Summary;
            Framing.Text = next.Framing;
            Commands.ItemsSource = next.Commands;
            Commands.SelectedIndex = 0;
            Status.Text = "未接続でも下の模擬受信を試せます。実通信には対象の COM を選んで接続します。";
            Hex.Text = Profile.Hex(next.Example(0,75));
            Local.IsEnabled = Connect.IsEnabled = true;
            Log("設定   " + next.Summary);
        }
        catch (Exception ex)
        {
            selecting = true;
            Samples.SelectedIndex = -1;
            selecting = false;
            profile = null;
            path = file;
            Summary.Text = "設定を読み込めません";
            FileLabel.Text = Path.GetFileName(file);
            Framing.Text = "";
            Local.IsEnabled = Connect.IsEnabled = false;
            Status.Text = ex.Message;
        }
    }

    void Scan(object? sender = null, RoutedEventArgs? args = null)
    {
        try
        {
            var old = Ports.SelectedItem;
            Ports.ItemsSource = SerialSession.Ports();
            Ports.SelectedItem = old;
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    void Example(object sender, RoutedEventArgs args)
    {
        if (profile == null || Commands.SelectedIndex < 0) return;
        if (!byte.TryParse(Value.Text,out var value) || value > 100)
        { Status.Text = "入力値は 0～100 の整数です。"; return; }
        Hex.Text = Profile.Hex(profile.Example(Commands.SelectedIndex,value));
    }

    void Test(object sender, RoutedEventArgs args)
    {
        if (profile == null || cancel != null) return;
        try
        {
            var receiver = new Receiver(profile,model.Uart);
            var results = receiver.Feed(Profile.Bytes(Hex.Text),Environment.TickCount64);
            foreach (var r in results)
            {
                Log($"模擬 RX  {profile.Display(r.Request)}   {r.Detail}");
                Log("模擬 TX  " + (r.Response == null ? "無応答" : profile.Display(r.Response)));
            }
            Status.Text = results.Count == 0 || receiver.Pending ? "未完のフレームまたはヘッダ不一致。入力した HEX を確認してください。"
                : "模擬受信を処理しました。下の応答をご確認ください。";
            Refresh();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    void Start(object sender, RoutedEventArgs args)
    {
        if (cancel != null || profile == null) return;
        if (Ports.SelectedItem is not string name) { Status.Text = "対象の COM ポートを選択してください。"; return; }
        running = Run(name,profile);
    }

    async Task Run(string name, Profile settings)
    {
        using var cts = new CancellationTokenSource();
        cancel = cts;
        SettingsPanel.IsEnabled = Ports.IsEnabled = Rescan.IsEnabled = Connect.IsEnabled = Local.IsEnabled = false;
        Disconnect.IsEnabled = true;
        Connection.Text = name + "  接続中…";
        Status.Text = "接続中は製品設定を変更できません。";
        try
        {
            await SerialSession.RunAsync(name,settings,model.Uart,Log,() =>
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (cancel == cts && !cts.IsCancellationRequested)
                    {
                        Connection.Text = name + "  受信待機";
                        Log("接続   " + name);
                    }
                })),cts.Token);
            Status.Text = "切断しました。";
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { Status.Text = "切断しました。"; }
        catch (Exception ex) { Status.Text = name + "   " + ex.Message; Log(Status.Text); }
        finally
        {
            Connection.Text = "未接続";
            cancel = null;
            Disconnect.IsEnabled = false;
            SettingsPanel.IsEnabled = Ports.IsEnabled = Rescan.IsEnabled = Connect.IsEnabled = Local.IsEnabled = true;
            Log("終了   " + name);
        }
    }

    void Stop(object sender, RoutedEventArgs args) => cancel?.Cancel();
    internal async Task Shutdown()
    {
        cancel?.Cancel();
        if (running != null) await running;
    }
    async void CloseSession(object? sender, CancelEventArgs e)
    {
        if (cancel == null) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        IsEnabled = false;
        await Task.Yield();
        await Shutdown();
        Close();
    }
}
