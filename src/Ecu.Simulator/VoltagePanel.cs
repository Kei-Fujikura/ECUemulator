using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ecu.StateMachine;

namespace Ecu.Simulator;

public partial class MainWindow
{
    static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(37, 206, 173));
    static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(52, 83, 108));

    void RefreshView()
    {
        if (online && server != null)
            ServerInfo.Text = $"仮想通信   {server.Url}   /   WS {server.Clients}   /   {server.Last}";
        foreach (var action in syncPorts) action();
        TimerInfo.Text=string.Join("    ",ecu.Model.Timers.Select(t=>$"{t.Name}   残り {t.RemainingMs} ms")
            .Append(ecu.Model.Issue).Where(s=>s!=null));
        TimerInfo.Visibility=TimerInfo.Text=="" ? Visibility.Collapsed : Visibility.Visible;
        var report=ecu.Model.LatestCan;
        CanLatest.Visibility=report==null?Visibility.Collapsed:Visibility.Visible;
        CanLatest.Text=report==null?"":$"直近の CAN 自発送信    {report.Channel}   0x{report.Id:X3}   {Convert.ToHexString(report.Data)}    {report.Event}";
        Variables.Text=ecu.Model.VariableSummary;
        Variables.Visibility=Variables.Text=="" ? Visibility.Collapsed : Visibility.Visible;
        var snapshot = ecu.Model.View;
        if(ecu.Model.Structured)
            MachinesText.Text=string.Join("      /      ",ecu.Model.Machines.Select(m=>$"{m.Name}    {string.Join(" › ",m.Path)}   ({m.Value})"));
        Level.Text = snapshot.State.Value.ToString();
        State.Text = snapshot.Last;
        Reason.Text = "直近の状態変化    " + snapshot.Reason;
        if (CurrentState.Text != snapshot.State.State)
        {
            CurrentState.Text = snapshot.State.State;
            foreach (Border badge in Chips.Children)
            {
                bool selected = (string)badge.Tag == snapshot.State.State;
                badge.Background = selected ? Accent : Muted;
                ((TextBlock)badge.Child).Foreground = selected ? Brushes.MidnightBlue : Brushes.White;
            }
        }
        Count.Text = ecu.Received.ToString();
        Heartbeat.Text = ecu.LastHeartbeat;
        Last.Text = ecu.Fault ?? ecu.LastRequest;
    }

    readonly List<Action> syncPorts = new();
    void BuildInputs()
    {
        var can=ecu.Model.CanRules;
        LegacyCan.Visibility=can==null?Visibility.Visible:Visibility.Collapsed;
        SheetCan.Visibility=can==null?Visibility.Collapsed:Visibility.Visible;
        CanSelect.ItemsSource=can?.Entries;
        CanSelect.SelectedIndex=0;
        CurrentState.Text = "";
        Chips.Children.Clear();
        MachinesText.Visibility=ecu.Model.Structured?Visibility.Visible:Visibility.Collapsed;
        Chips.Visibility=ecu.Model.Structured?Visibility.Collapsed:Visibility.Visible;
        foreach (string name in ecu.Model.States)
            Chips.Children.Add(new Border
            {
                Tag = name, Margin = new Thickness(4), Padding = new Thickness(14,6,14,6),
                CornerRadius = new CornerRadius(5),
                Child = new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }
            });
        PortList.Children.Clear();
        syncPorts.Clear();
        var ports = ecu.Model.Ports;
        if (ports.Length == 0)
            PortList.Children.Add(new TextBlock { Text = "「電圧サンプル」で BATT・ACC を試せます。独自定義は「Excel を開く」から選択します。",
                Margin = new Thickness(0,10,0,5), TextWrapping = TextWrapping.Wrap });
        foreach (var reading in ports) PortList.Children.Add(PortRow(reading));
        RefreshView();
    }

    static string Format(decimal value) => value.ToString("0.0###########################", CultureInfo.InvariantCulture);

    FrameworkElement PortRow(PortReading reading)
    {
        var port = reading.Port;
        var row = new Grid { Margin = new Thickness(0,6,0,6), Tag = port.Name };
        foreach (int width in new[] { 118, 74, 0, 96, 78, 70, 70 })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = width == 0 ? new GridLength(1,GridUnitType.Star) : new GridLength(width) });
        void Add(FrameworkElement element, int column)
        {
            Grid.SetColumn(element, column);
            element.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(element);
        }
        Add(new TextBlock { Text = port.Name, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap }, 0);
        var indicator = new TextBlock { FontWeight = FontWeights.Bold };
        Add(indicator, 1);
        var track = new StackPanel { Margin = new Thickness(0,0,16,0) };
        var slider = new Slider { Minimum = (double)port.Minimum, Maximum = (double)port.Maximum,
            Value = (double)reading.Volts, SmallChange = 0.1, LargeChange = 1, IsMoveToPointEnabled = true };
        track.Children.Add(slider);
        track.Children.Add(new TextBlock { FontSize = 13, Foreground = Muted, TextWrapping = TextWrapping.Wrap,
            Text = $"{Format(port.Minimum)} ～ {Format(port.Maximum)} V     ON ≥ {Format(port.On)} V    OFF ≤ {Format(port.Off)} V" });
        Add(track, 2);
        var field = new TextBox { Padding = new Thickness(5), Margin = new Thickness(0,0,8,0),
            HorizontalContentAlignment = HorizontalAlignment.Right, ToolTip = "電圧 (V) を入力し Enter または適用" };
        Add(field, 3);
        bool syncing = false;
        void ShowReading()
        {
            syncing = true;
            slider.Value = (double)reading.Volts;
            field.Text = Format(reading.Volts);
            field.Background = Brushes.White;
            indicator.Text = reading.IsOn ? "● ON" : "○ OFF";
            indicator.Foreground = reading.IsOn ? Brushes.Teal : Brushes.SlateGray;
            syncing = false;
        }
        void Set(decimal value)
        {
            try
            {
                ecu.Model.Voltage(port.Name, value);
                reading = ecu.Model.Ports.Single(r => r.Port.Name == port.Name);
                Hint.Text = $"{port.Name}   {Format(value)} V を適用しました。";
            }
            catch (Exception ex) { Hint.Text = ex.Message; }
            ShowReading();
            RefreshView();
        }
        void Apply()
        {
            if (decimal.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) Set(value);
            else { Hint.Text = $"{port.Name} の電圧を数値で入力してください。"; ShowReading(); }
        }
        void ButtonAt(string label, int col, Action action)
        {
            var b = new Button { Content = label, Padding = new Thickness(5,6,5,6) };
            b.Click += (_, _) => action();
            Add(b,col);
        }
        ButtonAt("適用", 4, Apply);
        ButtonAt("最小", 5, () => Set(port.Minimum));
        ButtonAt("最大", 6, () => Set(port.Maximum));
        field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Apply(); e.Handled = true; } };
        field.TextChanged += (_, _) => { if (!syncing) field.Background = Brushes.LemonChiffon; };
        slider.ValueChanged += (_, args) =>
        {
            if (syncing) return;
            var value = args.NewValue;
            decimal next = value <= slider.Minimum ? port.Minimum : value >= slider.Maximum ? port.Maximum
                : Math.Clamp(decimal.Round((decimal)value, 2, MidpointRounding.AwayFromZero), port.Minimum, port.Maximum);
            if (next != reading.Volts) Set(next);
        };
        ShowReading();
        syncPorts.Add(() => {
            var current = ecu.Model.Ports.Single(r=>r.Port.Name==port.Name);
            if (current != reading) { reading=current; ShowReading(); }
        });
        return row;
    }
}




