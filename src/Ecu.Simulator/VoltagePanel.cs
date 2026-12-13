using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ecu.StateMachine;

namespace Ecu.Simulator;

public partial class MainWindow
{

    static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(52, 83, 108));

    void RefreshView()
    {
        if (online && server != null)
        {
            ServerInfo.Text = $"仮想通信   {server.Url}   /   WS {server.Clients}";
            ConnectionDetails.Text = $"直近の要求    {server.Last}";
        }
        if(syncPorts.Count>0)
        {
            var inputs=ecu.Model.Ports;
            for(int i=0;i<syncPorts.Count;i++) syncPorts[i](inputs[i]);
        }
        TimerInfo.Text=string.Join("    ",ecu.Model.Timers.Select(t=>$"{t.Name}   残り {t.RemainingMs} ms")
            .Append(ecu.Model.Issue).Where(s=>s!=null));
        TimerInfo.Visibility=TimerInfo.Text=="" ? Visibility.Collapsed : Visibility.Visible;
        var report=ecu.Model.LatestCan;
        CanLatest.Visibility=report==null?Visibility.Collapsed:Visibility.Visible;
        CanLatest.Text=report==null?"":$"直近の CAN 自発送信    {report.Channel}   0x{report.Id:X3}   {Convert.ToHexString(report.Data)}    {report.Event}";
        UpdateVariables();
        var snapshot = ecu.Model.View;
        if(ecu.Model.Structured)
            MachinesText.Text=string.Join("      /      ",ecu.Model.Machines.Select(m=>$"{m.Name}    {string.Join(" › ",m.Path)}   ({m.Value})"));
        Level.Text = snapshot.State.Value.ToString();
        State.Text = snapshot.Last;
        Reason.Text = "直近の状態変化    " + snapshot.Reason;
        CurrentState.Text = snapshot.State.State;
        Count.Text = ecu.Received.ToString();
        Heartbeat.Text = ecu.LastHeartbeat;
        Last.Text = ecu.Fault ?? ecu.LastRequest;
    }

    readonly List<Action<PortReading>> syncPorts = new();
    void BuildInputs()
    {
        var oldTab=Workspace.SelectedItem as TabItem;
        bool same=watched==(TableName.ToolTip as string,partNumber);
        var can=ecu.Model.CanRules;
        LegacyCan.Visibility=can==null?Visibility.Visible:Visibility.Collapsed;
        SheetCan.Visibility=can==null?Visibility.Collapsed:Visibility.Visible;
        CanSelect.ItemsSource=can?.Entries;
        CanSelect.SelectedIndex=0;
        CurrentState.Text = "";
        MachinesText.Visibility=ecu.Model.Structured?Visibility.Visible:Visibility.Collapsed;
        CanPanel.IsExpanded=can!=null || ecu.Model.Product==null;
        SomeIpPanel.IsExpanded=ecu.Model.Product==null;
        BindVariables();
        PortList.Children.Clear();
        syncPorts.Clear();
        var ports = ecu.Model.Ports;
        VoltageTab.Visibility=ports.Length>0?Visibility.Visible:Visibility.Collapsed;
        VoltageTab.Header=$"電圧入力  {ports.Length}";
        foreach (var reading in ports) PortList.Children.Add(PortRow(reading));
        PortScroll.ScrollToTop();
        Workspace.SelectedItem=same && oldTab?.Visibility==Visibility.Visible ? oldTab :
            variableRows.Length>0?VariableTab:ports.Length>0?VoltageTab:CommunicationTab;
        RefreshView();
    }

    static string Format(decimal value) => value.ToString("0.0###########################", CultureInfo.InvariantCulture);

    FrameworkElement PortRow(PortReading reading)
    {
        var port = reading.Port;
        var row = new Grid { Margin = new Thickness(0,6,0,6), Tag = port.Name };
        row.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
        row.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
        foreach (int width in new[] { 108, 70, 0, 96, 80 })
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
        var error=new TextBlock { Foreground=Brushes.Firebrick,Visibility=Visibility.Collapsed,TextWrapping=TextWrapping.Wrap };
        Grid.SetRow(error,1);
        Grid.SetColumnSpan(error,5);
        bool syncing=false,dirty=false;
        void ShowReading(bool keepDraft=false)
        {
            syncing=true;
            slider.Value=(double)reading.Volts;
            if(!keepDraft)
            {
                dirty=false;
                field.Text=Format(reading.Volts);
                field.Background=Brushes.White;
                error.Visibility=Visibility.Collapsed;
            }
            indicator.Text=reading.IsOn?"● ON":"○ OFF";
            indicator.Foreground=reading.IsOn?Brushes.Teal:Brushes.SlateGray;
            syncing=false;
        }
        void Invalid(string message)
        {
            error.Text=Hint.Text=$"{port.Name}   {message}   現在値 {Format(reading.Volts)} V";
            error.Visibility=Visibility.Visible;
            field.Background=Brushes.MistyRose;
            field.BringIntoView();
        }
        void Set(decimal value)
        {
            try
            {
                ecu.Model.Voltage(port.Name,value);
                reading=ecu.Model.Ports.Single(r=>r.Port.Name==port.Name);
                ShowReading();
                Hint.Text=$"{port.Name}   {Format(reading.Volts)} V を適用しました。";
                RefreshView();
            }
            catch(Exception ex){Invalid(ex.Message);}
        }
        void Apply()
        {
            if(!decimal.TryParse(field.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var value))
                Invalid("電圧を数値で入力してください。");
            else if(value<port.Minimum || value>port.Maximum)
                Invalid($"{Format(port.Minimum)} ～ {Format(port.Maximum)} V の範囲で入力してください。");
            else Set(value);
        }
        var apply=new Button { Content="適用",Padding=new Thickness(5,6,5,6) };
        apply.Click+=(_,_)=>Apply();
        Add(apply,4);
        row.Children.Add(error);
        var menu=new ContextMenu();
        void Preset(string label,decimal value)
        {
            var option=new MenuItem { Header=$"{label}  {Format(value)} V" };
            option.Click+=(_,_)=>Set(value);
            menu.Items.Add(option);
        }
        Preset("最小",port.Minimum);
        Preset("最大",port.Maximum);
        row.ContextMenu=menu;
        apply.ContextMenu=menu;
        apply.ToolTip="右クリックで最小・最大を適用";
        field.KeyDown+=(_,e)=>{
            if(e.Key==Key.Enter){Apply();e.Handled=true;}
            if(e.Key==Key.Escape){ShowReading();Hint.Text=$"{port.Name} の入力を取り消しました。";e.Handled=true;}
        };
        field.TextChanged+=(_,_)=>{
            if(syncing) return;
            dirty=true;
            field.Background=Brushes.LemonChiffon;
            error.Visibility=Visibility.Collapsed;
        };
        slider.ValueChanged += (_, args) =>
        {
            if (syncing) return;
            var value = args.NewValue;
            decimal next = value <= slider.Minimum ? port.Minimum : value >= slider.Maximum ? port.Maximum
                : Math.Clamp(decimal.Round((decimal)value, 2, MidpointRounding.AwayFromZero), port.Minimum, port.Maximum);
            if (next != reading.Volts) Set(next);
        };
        ShowReading();
        syncPorts.Add(current=>{
            if(current==reading) return;
            reading=current;
            ShowReading(dirty);
            if(dirty) Invalid("外部から値が変更されました。入力は未反映です。Esc で取消。");
        });
        return row;
    }
}




