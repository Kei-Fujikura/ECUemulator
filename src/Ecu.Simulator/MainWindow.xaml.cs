using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Ecu.Simulator;

public partial class MainWindow : Window
{
    readonly DummyEcu ecu = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    bool closing, finished;

    public MainWindow()
    {
        InitializeComponent();
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        BuildInputs();
        SizeChanged+=(_,_)=>{
            bool compact=ActualHeight<560;
            Dashboard.Margin=compact?new Thickness(9,5,9,5):new Thickness(16,12,16,12);
            Toolbar.Margin=StatusBand.Margin=new Thickness(0,0,0,compact?4:10);
            StatusBand.Padding=compact?new Thickness(12,3,12,3):new Thickness(16,10,16,10);
            Workspace.Padding=new Thickness(compact?6:12);
            CurrentState.FontSize=compact?20:24;
        };
        Loaded += (_, _) => Open();
        Closing += CloseDemo;
        timer.Tick += (_, _) => RefreshView();
    }

    UartWindow? uart;
    void OpenUart(object sender, RoutedEventArgs e)
    {
        if (uart == null)
        {
            uart = new UartWindow(ecu.Model) { Owner = this };
            uart.Closed += (_, _) => uart = null;
            uart.Show();
        }
        else { uart.WindowState = WindowState.Normal; uart.Activate(); }
    }

    VirtualServer? server;
    DiagramWindow? diagram;
    void OpenDiagram(object sender,RoutedEventArgs e)
    {
        if(diagram==null)
        {
            diagram=new DiagramWindow(ecu.Model,()=>partNumber==null?TableName.ToolTip as string:null,UseTable,()=>partNumber==null?null:TableName.Text)
                {Owner=this,Opacity=Opacity,ShowActivated=Opacity>0,ShowInTaskbar=Opacity>0};
            diagram.Closed+=(_,_)=>diagram=null;
            diagram.Show();
        }
        else { diagram.WindowState=WindowState.Normal; diagram.Activate(); }
    }
    TraceWindow? monitor;
    void OpenTrace(object sender,RoutedEventArgs args)
    {
        if (!online || server==null) { Hint.Text=ServerInfo.Text; return; }
        if (monitor==null)
        {
            monitor=new TraceWindow(server) { Owner=this, Opacity=Opacity, ShowActivated=Opacity>0, ShowInTaskbar=Opacity>0 };
            monitor.Closed+=(_,_)=>monitor=null;
            monitor.Show();
        }
        else { monitor.WindowState=WindowState.Normal; monitor.Activate(); }
    }
    void Reload(object sender,RoutedEventArgs args)
    {
        if(TableName.ToolTip is not string path) return;
        if(partNumber==null) UseTable(path);
        else try { LoadPart(new VariantBook(path),partNumber); }
        catch(Exception ex){ Hint.Text="品番の再読込失敗。"+ex.Message; }
    }
    bool online;
    internal bool VirtualOnly;
    void OpenConsole(object sender, RoutedEventArgs e)
    {
        if (!online || server == null) { Hint.Text=ServerInfo.Text; return; }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(server.Url) {UseShellExecute=true}); }
        catch (Exception ex) { Hint.Text=ex.Message; }
    }

    void Open()
    {
        timer.Start();
        bool udp = !VirtualOnly;
        try
        {
            var settings=VirtualBus.Load();
            udp &= settings.Udp;
            server=new(ecu,settings);
            Task.Run(server.StartAsync).GetAwaiter().GetResult();
            online=true;
            ServerInfo.Foreground=System.Windows.Media.Brushes.Teal;
        }
        catch (Exception ex)
        {
            ServerInfo.Foreground=System.Windows.Media.Brushes.Firebrick;
            ServerInfo.ToolTip=ServerInfo.Text="仮想通信 停止   "+ex.GetBaseException().Message;
        }
        Hint.Text=online?"仮想通信は channels.json で設定します。":ServerInfo.Text;
        if (!udp) { ecu.LastRequest="UDP 停止中"; return; }
        try { ecu.Start(); Hint.Text+="   UDP 36102 待受中"; }
        catch (Exception ex) { ecu.Fault="UDP 36102 停止   "+ex.GetBaseException().Message; }
    }
    async void CloseDemo(object? sender, CancelEventArgs e)
    {
        if (finished) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        IsEnabled = false;
        timer.Stop();
        await Task.Yield();
        try
        {

            if (uart != null) await uart.Shutdown();
            if (server != null) await server.DisposeAsync();
            await ecu.DisposeAsync();
        }
        finally { finished = true; Close(); }
    }

    void ModeChanged(object sender, SelectionChangedEventArgs e) =>
        ecu.Mode = (Behavior)((ComboBox)sender).SelectedIndex;

    void Assist(object sender,RoutedEventArgs e)
    {
        var dialog=new WorkbookWindow(ecu.Model.NonUartChannels,partNumber==null?TableName.ToolTip as string:null) { Owner=this, Opacity=this.Opacity };
        if(dialog.ShowDialog()==true) UseTable(dialog.Selected);
    }
    void LoadTable(object sender, RoutedEventArgs args)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "状態遷移表 (*.xlsx)|*.xlsx", InitialDirectory = AppContext.BaseDirectory,
            Title = "読み込み成功時に ECU の状態と値を初期化します"
        };
        if (dialog.ShowDialog(this) != true) return;
        UseTable(dialog.FileName);
    }

    string? partNumber;
    void Variants(object sender,RoutedEventArgs args) => ChoosePart(partNumber==null?null:TableName.ToolTip as string);
    void ChoosePart(string? path)
    {
        try
        {
            var dialog=new VariantWindow(path,path==(TableName.ToolTip as string)?partNumber:null){Owner=this,Opacity=Opacity,ShowInTaskbar=false};
            if(dialog.ShowDialog()==true && dialog.Selected is {} selected)
                LoadPart(dialog.Book!,selected.Number);
        }
        catch(Exception e){ Hint.Text="品番の読込失敗。"+e.Message; }
    }
    internal void LoadPart(VariantBook book,string number)
    {
        var item=book.Find(number);
        book.Load(ecu.Model,number);
        partNumber=number;
        TableName.Text=$"{number} ／ {item.Pattern}　{Path.GetFileName(book.Path)}";
        TableName.ToolTip=book.Path;
        ReloadButton.IsEnabled=true;
        Mode.SelectedIndex=0;
        BuildInputs();
        Hint.Text=$"{number} の初期状態に戻しました。";
    }
    internal void UseTable(string? path)
    {
        try
        {
            if(path!=null && VariantBook.IsSeries(path)){ ChoosePart(path); return; }
            ecu.Model.Load(path);
            partNumber=null;
            TableName.Text = path == null ? "標準動作" : Path.GetFileName(path);
            TableName.ToolTip = path;
            ReloadButton.IsEnabled = path!=null;
            Mode.SelectedIndex = 0;
            BuildInputs();
            Hint.Text = "定義を読み込み、初期状態に戻しました。";
        }
        catch (Exception ex) { Hint.Text = "読み込み失敗。 " + ex.Message; }
    }

    void PacketProduct(object sender,RoutedEventArgs args) => UseTable(Path.Combine(AppContext.BaseDirectory,"Products","PacketDemo","Packet.xlsx"));
    void StreamProduct(object sender,RoutedEventArgs args) => UseTable(Path.Combine(AppContext.BaseDirectory,"Products","StreamDemo","Stream.xlsx"));
    void TimedProduct(object sender,RoutedEventArgs args) => UseTable(Path.Combine(AppContext.BaseDirectory,"Products","TimerDemo","Timed.xlsx"));
    void UartProduct(object sender,RoutedEventArgs args) => UseTable(Path.Combine(AppContext.BaseDirectory,"Products","UartDemo","EcuModel.xlsx"));
    void PowerSample(object sender, RoutedEventArgs args) => UseTable(Path.Combine(AppContext.BaseDirectory, "Power.xlsx"));
    void ResetTable(object sender, RoutedEventArgs args) => UseTable(null);
    void Restart(object sender, RoutedEventArgs args)
    {
        ecu.Model.Reset();
        Mode.SelectedIndex = 0;
        BuildInputs();
        Hint.Text = "現在の表の初期電圧と初期値に戻しました。";
    }

    void CanRead(object sender, RoutedEventArgs args) => VirtualFrame(0x320, []);
    void CanWrite(object sender, RoutedEventArgs args)
    {
        if (!byte.TryParse(Input.Text, out byte value) || value > 100)
        {
            Hint.Text = "模擬 CAN 入力欄に 0～100 の整数を指定します。";
            return;
        }
        VirtualFrame(0x321, [value]);
    }

    void SelectCan(object sender,SelectionChangedEventArgs args)
    {
        if(CanSelect.SelectedItem is not CanTable.Entry e) return;
        bool structured=e.Request.Layout!=null;
        CanCaption.Text=structured?" 要求 HEX ":" 入力値（10進） ";
        CanValue.IsEnabled=structured || e.Request.Index>=0;
        CanValue.Width=structured?205:60;
        CanValue.MaxLength=structured?32:3;
        if(structured) CanValue.Text=Convert.ToHexString(e.Request.Render(0));
        else if(!byte.TryParse(CanValue.Text,out _)) CanValue.Text="42";
    }
    void SendCan(object sender,RoutedEventArgs args)
    {
        if(CanSelect.SelectedItem is not CanTable.Entry e) return;
        if(e.Request.Layout!=null)
        {
            try
            {
                var data=Ecu.Uart.Profile.Bytes(CanValue.Text);
                if(!e.Request.Matches(data)) throw new FormatException("固定部とデータ長を確認してください。");
                VirtualFrame(e.Id,data,e.Channel);
            }
            catch(FormatException ex){Hint.Text=ex.Message;}
            return;
        }
        byte value=0;
        if(e.Request.Index>=0 && !byte.TryParse(CanValue.Text,out value)) { Hint.Text="入力値は 0～255 の整数です。"; return; }
        VirtualFrame(e.Id,e.Request.Render(value),e.Channel);
    }
    void VirtualFrame(uint id, byte[] data,string channel="CAN1")
    {
        var frame = ecu.Model.Can(channel,id,data);
        var reply = frame is { } f ? $"0x{f.Id:X3}  {Convert.ToHexString(f.Data)}" : "Silent";
        Hint.Text = $"模擬 CAN   0x{id:X3}  {Convert.ToHexString(data)}  →  {reply}   （実バスへの送信なし）";
    }

    static async Task<int> RunHeadless(string[] args, bool virtualOnly)
    {
        await using var ecu = new DummyEcu();
        try
        {
            if(args.Length==5) new VariantBook(args[2]).Load(ecu.Model,args[4]);
            else if (args.Length == 3) ecu.Model.Load(args[2]);
            var settings=VirtualBus.Load();
            await using var api=new VirtualServer(ecu,settings);
            await api.StartAsync();
            if (settings.Udp && !virtualOnly) ecu.Start();
            Console.WriteLine("READY "+api.Url);
            using var stop = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
            while (!stop.IsCancellationRequested && ecu.Fault == null) await Task.Delay(100);
            return ecu.Fault == null ? 0 : 1;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    [STAThread]
    static int Main(string[] args)
    {
        bool monitorRequested=args.Contains("--monitor");
        bool graphRequested=args.Contains("--diagram");
        args=args.Where(a=>a!="--diagram").ToArray();
        args=args.Where(a=>a!="--monitor").ToArray();
        bool virtualOnly = args.Contains("--virtual-only");
        args=args.Where(a=>a!="--virtual-only").ToArray();
        if (args is ["--headless"] or ["--headless", "--table", _] or ["--headless","--table",_,"--part",_])
            return RunHeadless(args,virtualOnly).GetAwaiter().GetResult();
        if(args.Length>0 && args is not ["--table",_] and not ["--table",_,"--part",_]) return 2;
        var app = new Application();
        var window = new MainWindow { VirtualOnly=virtualOnly };
        if (args.Length==4)
        {
            try { window.LoadPart(new VariantBook(args[1]),args[3]); }
            catch(Exception ex){MessageBox.Show(ex.Message,"品番の読込失敗"); return 2;}
        }
        else if (args is ["--table", var path])
        {
            try
            {
                window.ecu.Model.Load(path);
                window.TableName.Text = Path.GetFileName(path);
                window.TableName.ToolTip = Path.GetFullPath(path);
                window.ReloadButton.IsEnabled = true;
                window.BuildInputs();
            }
            catch (Exception ex)
            {
                if(monitorRequested || graphRequested) MessageBox.Show(ex.Message,"Excel 読み込み失敗");
                Console.Error.WriteLine(ex.Message);
                return 2;
            }
        }
        if(monitorRequested) window.Loaded+=(_,_)=> {
            if(window.online) window.OpenTrace(window,new RoutedEventArgs());
            else MessageBox.Show(window,window.ServerInfo.Text+"。他のシミュレーターが起動中でないか確認してください。","仮想通信を開始できません");
        };
        if(graphRequested) window.Loaded+=(_,_)=>window.OpenDiagram(window,new RoutedEventArgs());
        return app.Run(window);
    }
}
















