using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ecu.Simulator;

class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if(args is ["--samples",var outputFolder])
        {
            System.IO.Directory.CreateDirectory(outputFolder);
            foreach(var (folder,file,demo) in new[]{
                ("TimerDemo","Timed",true),("StreamDemo","Stream",true),("Starter","Starter",false),
                ("SharedDemo","Shared",false),("ChainDemo","Chain",false)})
            {
                var path=System.IO.Path.Combine(AppContext.BaseDirectory,"Products",folder,file+".xlsx");
                var destination=System.IO.Path.Combine(outputFolder,(demo?folder[..^4]:file)+"Series.xlsx");
                new VariantBook(path).Write(destination,null,demo);
                var series=new VariantBook(destination);
                foreach(var part in series.Items) series.Load(new LevelModel(),part.Number);
            }
            return 0;
        }
        var app = new Application();
        var w = new MainWindow { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        if(args is ["--variants"] or ["--variants",_] or ["--layout",_]) w.VirtualOnly=true;
        T Get<T>(string name) => (T)w.FindName(name);
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Menu(string name)=>Get<MenuItem>(name).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        string Values()=>string.Join(", ",w.VariableGrid.Items.Cast<VariableRow>().Select(row=>$"{row.Name}   {row.Value}"));
        Grid Row(int i) => (Grid)Get<StackPanel>("PortList").Children[i];
        void Set(int i, string voltage)
        {
            Row(i).Children.OfType<TextBox>().Single().Text = voltage;
            Click(Row(i).Children.OfType<Button>().First());
        }
        void Check(string expected)
        {
            string actual = Get<TextBlock>("CurrentState").Text;
            if (actual != expected) throw new Exception($"{actual} != {expected} / {Get<TextBlock>("Hint").Text}");
            Console.WriteLine(Get<TextBlock>("Reason").Text);
        }
        app.Startup += async (_, _) =>
        {
            try
            {
                w.Show();
                await Task.Delay(250);
                if(args is ["--layout",var outputPath])
                {
                    await LayoutSmoke.Run(w,outputPath);
                    return;
                }
                if(args is ["--variants"] or ["--variants",_])
                {
                    var dir=System.IO.Directory.CreateTempSubdirectory();
                    try
                    {
                        var path=System.IO.Path.Combine(dir.FullName,"Series.xlsx");
                        var sample=System.IO.Path.Combine(AppContext.BaseDirectory,"Products","TimerDemo","Timed.xlsx");
                        new VariantBook(sample).Write(path,null,true);
                        w.LoadPart(new VariantBook(path),"CAM-01");
                        var choose=w.Dispatcher.InvokeAsync(()=>
                        {
                            var picker=w.OwnedWindows.OfType<VariantWindow>().Single();
                            try
                            {
                                picker.Search.Text="短時間";
                                if(picker.List.Items.Count!=2) throw new Exception("filter");
                                picker.List.SelectedIndex=0;
                                if(!picker.Details.Text.Contains("2000 → 500") || !picker.SharedItems.Items.Contains("CAM-03"))
                                    throw new Exception("preview");
                                Click(picker.ApplyButton);
                            }
                            finally { if(picker.IsVisible) picker.Close(); }
                        });
                        Menu("VariantsButton");
                        await choose;
                        Click(Get<Button>("ReloadButton"));
                        await Task.Delay(350);
                        if(!Get<TextBlock>("TableName").Text.Contains("CAM-02") ||
                            !Values().Contains("Offset   12"))
                            throw new Exception("apply or reload: "+Values());
                        Console.WriteLine("Variants: select / preview / switch / reload OK");
                        var stream=System.IO.Path.Combine(dir.FullName,"StreamSeries.xlsx");
                        new VariantBook(System.IO.Path.Combine(AppContext.BaseDirectory,"Products","StreamDemo","Stream.xlsx")).Write(stream,null,true);
                        var view=new VariantWindow(stream,"CAM-02"){Owner=w,Opacity=0,ShowActivated=false,ShowInTaskbar=false};
                        view.Show();
                        view.FieldSearch.Text="UART通知.UART1.Active.CountTick";
                        if(view.FieldList.Items.Count!=1 || !view.Details.Text.Contains("text:ACK"))
                            throw new Exception("Notification field search or preview");
                        w.LoadPart(view.Book,view.Selected.Number);
                        view.Close();
                        Console.WriteLine("Notification variant ready");
                        if(args is ["--variants",var variantHost])
                        {
                            using var client=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(variantHost,"--stream-variant")
                                {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true});
                            var output=client.StandardOutput.ReadToEndAsync();
                            var errors=client.StandardError.ReadToEndAsync();
                            await client.WaitForExitAsync();
                            Console.WriteLine(await output);
                            if(client.ExitCode!=0) throw new Exception(await errors);
                        }
                    }
                    finally {dir.Delete(true);}
                    return;
                }
                using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback,36101));
                socket.Connect(IPAddress.Loopback,36102);
                async Task Send(bool silent, byte code)
                {
                    byte[] request = Convert.FromHexString("123400020000000901010001010100004B");
                    await socket.SendAsync(request,request.Length);
                    using var stop = new CancellationTokenSource(silent ? 350 : 2000);
                    try
                    {
                        var reply = (await socket.ReceiveAsync(stop.Token)).Buffer;
                        if (silent || reply[15] != code || code == 0 && reply[16] != 75) throw new Exception("Unexpected reply");
                    }
                    catch (OperationCanceledException) when (silent) { }
                }
                Check("Ready");
                Menu("PowerButton");
                Click(Get<Button>("DiagramButton"));
                var graph=w.OwnedWindows.OfType<DiagramWindow>().Single();
                async Task CaptureGraph(string phase)
                {
                    await Task.Delay(300);
                    if(args.Length==0) return;
                    var root=(FrameworkElement)graph.Content;
                    var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using var file=System.IO.File.Create(args[0]+"."+phase+".png");
                    encoder.Save(file);
                }
                Check("Off");
                await Send(true,0);
                Set(0,"12.5");
                Check("Standby");
                await Send(false,1);
                var slider = ((StackPanel)Row(1).Children[2]).Children.OfType<Slider>().Single();
                slider.Value = 12;
                Check("Active");
                await Send(false,0);
                await Task.Delay(300);
                if (Get<TextBlock>("Level").Text != "75") throw new Exception("Level");
                await CaptureGraph("voltage");
                if(!graph.Current.Text.Contains("Active") || graph.Trail.Items.Count!=2) throw new Exception("Voltage diagram");
                if (args.Length > 0)
                {
                    var root = (FrameworkElement)w.Content;
                    var bmp = new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using var file = System.IO.File.Create(args[0]);
                    encoder.Save(file);
                }
                await SerialSmoke.Run(w,args);
                Set(1,"7.5");
                Check("Active");
                Set(1,"6");
                Check("Standby");
                Set(0,"0");
                Check("Off");
                Menu("ProductButton");
                Check("Active");
                await using var host = new UartHost.VirtualUartClient();
                async Task Expect(string command,string expected)
                {
                    var bytes=await host.RequestAsync("UART1",System.Text.Encoding.ASCII.GetBytes(command+"\r\n"),TimeSpan.FromSeconds(3));
                    if (System.Text.Encoding.ASCII.GetString(bytes)!=expected+"\r\n") throw new Exception(command+" "+Convert.ToHexString(bytes));
                    Console.WriteLine(command+" -> "+expected);
                }
                await Expect("ID?","DEMO-CAM-05");
                await Expect("BRIGHT=42","OK 42");
                await Expect("MODE=2","OK 2");
                await Expect("LOCK","Locked");
                await Expect("BRIGHT=75","ERR");
                await Expect("UNLOCK","Active");
                await Expect("BRIGHT?","BRIGHT=42");
                await Expect("MODE?","MODE=2");
                var answer=await host.RequestAsync("UART2",Convert.FromHexString("AA55010003"),TimeSpan.FromSeconds(2));
                if(Convert.ToHexString(answer)!="55AA812A03") throw new Exception("binary");
                await Task.Delay(300);
                if (args.Length>0)
                {
                    var root=(FrameworkElement)w.Content;
                    var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using var file=System.IO.File.Create(args[0]+".product.png");
                    encoder.Save(file);
                }
                Set(1,"0");
                await Expect("BRIGHT=75","ERR");
                Set(0,"0");
                try
                {
                    await host.RequestAsync("UART1","ID?\r\n"u8.ToArray(),TimeSpan.FromMilliseconds(250));
                    throw new Exception("Expected silence");
                }
                catch (UartHost.UartSilenceException) { Console.WriteLine("Off -> timeout"); }
                Menu("TimerButton");
                Check("Idle");
                await Expect("START","Booting");
                await Task.Delay(2250);
                await Expect("PING","PONG");
                await Expect("SCALE=42","OUT=89");
                await CaptureGraph("timermap");
                await Task.Delay(350);
                Check("Active");
                if(!Get<TextBlock>("TimerInfo").Text.Contains("Watchdog")) throw new Exception("Timer display");
                if (args.Length>0)
                {
                    var root=(FrameworkElement)w.Content;
                    var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using var file=System.IO.File.Create(args[0]+".timed.png");
                    encoder.Save(file);
                }

                Menu("PacketButton");
                Check("Active");
                Click(Get<Button>("TraceButton"));
                var trace=w.OwnedWindows.Cast<Window>().Single(v=>v.Title.Contains("モニター"));
                var rows=(DataGrid)trace.FindName("Rows");
                var query=(TextBox)trace.FindName("Query");
                Click(Get<Button>("ReloadButton"));
                var request=Convert.FromHexString("AA5500202000286BEEFF83000054410C8AC01DFEFF0807E8A9A6E9A8934104000003FF556803");
                var ack=await host.RequestAsync("UART2",request,TimeSpan.FromSeconds(2));
                if (Convert.ToHexString(ack)!="55AA0020A000286BEEFF83000054410C8AC01DFEFF0807E8A9A6E9A8934104000003FF55E803")
                    throw new Exception("Packet response mismatch");
                await Task.Delay(300);
                if(!Values().Contains("試験A")) throw new Exception("Packet display");
                if (args.Length>0)
                {
                    var root=(FrameworkElement)w.Content;
                    var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using var file=System.IO.File.Create(args[0]+".packet.png");
                    encoder.Save(file);
                }

                var bad=(byte[])request.Clone();
                bad[5]^=1;
                bad[^8]=5;
                var reject=await host.RequestAsync("UART2",bad,TimeSpan.FromSeconds(2));
                if(Convert.ToHexString(reject)!="55AA0002FF02FD03") throw new Exception("Reject");
                using var http=new System.Net.Http.HttpClient();
                async Task Post(string data)
                {
                    using var body=new System.Net.Http.StringContent(
                        $$"""{"requestId":"probe","channel":"UART2","type":"uart.tx","data":"{{data}}"}""",
                        System.Text.Encoding.UTF8,"application/json");
                    using var result=await http.PostAsync("http://127.0.0.1:51000/api/v1/exchange",body);
                    result.EnsureSuccessStatusCode();
                }
                await Post("AA55");
                await Post("FFFF");
                await Post("AA550001100003");
                await Task.Delay(550);
                if(rows.Items.Count!=10) throw new Exception("Trace count "+rows.Items.Count);
                rows.SelectedIndex=3;
                await Task.Delay(120);
                var info=(TextBox)trace.FindName("Info");
                if(!info.Text.Contains("長さ不正")) throw new Exception(info.Text);
                if(args.Length>0)
                {
                    var root=(FrameworkElement)trace.Content;
                    var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using var file=System.IO.File.Create(args[0]+".monitor.png");
                    encoder.Save(file);
                }
                query.Text="probe";
                Click((Button)trace.FindName("PauseButton"));
                await Post("AA55");
                await Task.Delay(350);
                if(rows.Items.Count!=6) throw new Exception("Filter or pause");
                Click((Button)trace.FindName("ClearButton"));
                if(rows.Items.Count!=0) throw new Exception("Clear");
                using var probe=new System.Net.Http.StringContent(
                    """{"requestId":"try-1","channel":"UART1","type":"uart.tx","data":"494E464F3F0D0A"}""",
                    System.Text.Encoding.UTF8,"application/json");
                using var reply=await http.PostAsync("http://127.0.0.1:51000/api/v1/exchange",probe);
                reply.EnsureSuccessStatusCode();
                using var json=System.Text.Json.JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
                var hex=json.RootElement.GetProperty("frames")[0].GetProperty("data").GetString()!;
                if(System.Text.Encoding.UTF8.GetString(Convert.FromHexString(hex))!="試験A,4000000000,13.25,0003FF55\r\n")
                    throw new Exception("INFO? response");
                trace.Close();
                Click(Get<Button>("ReloadButton"));
                await Task.Delay(350);
                if(Values().Contains("試験A")) throw new Exception("Reload");
                var assistTask=w.Dispatcher.InvokeAsync(async ()=>{
                    var dialog=w.OwnedWindows.Cast<Window>().Single(v=>v.Title.Contains("入力支援"));
                    try
                    {
                        var list=(ComboBox)dialog.FindName("Templates");
                        for(int i=list.Items.Count-1;i>=0;i--)
                        {
                            list.SelectedIndex=i;
                            if(!((Button)dialog.FindName("ApplyButton")).IsEnabled)
                                throw new Exception(((TextBox)dialog.FindName("Findings")).Text);
                        }
                        var frames=((TextBox)dialog.FindName("Frames")).Text;
                        if(!frames.Contains("OK 42") || !frames.Contains("A019") || !frames.Contains("LEVEL=10")) throw new Exception(frames);
                        await Task.Delay(250);
                        if(args.Length>0)
                        {
                            var root=(FrameworkElement)dialog.Content;
                            var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                            bmp.Render(root);
                            var encoder=new PngBitmapEncoder();
                            encoder.Frames.Add(BitmapFrame.Create(bmp));
                            using var file=System.IO.File.Create(args[0]+".assist.png");
                            encoder.Save(file);
                        }
                        var added=args.Length>0?args[0]+"."+Guid.NewGuid()+".xlsx":
                            System.IO.Path.Combine(System.IO.Path.GetTempPath(),Guid.NewGuid()+".xlsx");
                        var additionTask=w.Dispatcher.InvokeAsync(async ()=>{
                            var form=dialog.OwnedWindows.OfType<CommandWindow>().Single();
                            try
                            {
                                await Task.Delay(200);
                                if(args.Length>0)
                                {
                                    var root=(FrameworkElement)form.Content;
                                    var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                                    bmp.Render(root);
                                    var encoder=new PngBitmapEncoder();
                                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                                    using var file=System.IO.File.Create(args[0]+".add.png");
                                    encoder.Save(file);
                                }
                                form.SaveAs(added);
                            }
                            finally { if(form.IsVisible) form.Close(); }
                        });
                        Click((Button)dialog.FindName("AddButton"));
                        await additionTask.Task.Unwrap();
                        try
                        {
                            if(!((TextBox)dialog.FindName("Frames")).Text.Contains("GAIN=10"))
                                throw new Exception("Missing new command");
                            Console.WriteLine("Added workbook "+added);
                        }
                        finally { if(args.Length==0) System.IO.File.Delete(added); }
                    }
                    finally { dialog.Close(); }
                });
                Menu("AssistButton");
                await assistTask.Task.Unwrap();
                if(!Get<TextBlock>("TableName").Text.Contains("Packet.xlsx")) throw new Exception("Review changed active file");
                Console.WriteLine("Workbook assistant OK");
                var edited=System.IO.Path.Combine(System.IO.Path.GetTempPath(),Guid.NewGuid()+".xlsx");
                var editTask=w.Dispatcher.InvokeAsync(async ()=>{
                    var dialog=w.OwnedWindows.OfType<WorkbookWindow>().Single();
                    try
                    {
                        ((ComboBox)dialog.FindName("Templates")).SelectedIndex=5;
                        var formTask=w.Dispatcher.InvokeAsync(async ()=>{
                            var form=dialog.OwnedWindows.OfType<TransitionWindow>().Single();
                            try
                            {
                                var grid=(DataGrid)form.FindName("Rules");
                                var filter=(ComboBox)form.FindName("Filter");
                                filter.SelectedIndex=2;
                                if(grid.Items.Count!=4) throw new Exception("State filter failed");
                                filter.SelectedIndex=0;
                                grid.SelectedIndex=5;
                                await Task.Delay(250);
                                if(args.Length>0)
                                {
                                    var root=(FrameworkElement)form.Content;
                                    var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                                    bmp.Render(root);
                                    var encoder=new PngBitmapEncoder();
                                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                                    using var file=System.IO.File.Create(args[0]+".rules.png");
                                    encoder.Save(file);
                                }
                                grid.CurrentCell=new DataGridCellInfo(grid.SelectedItem,grid.Columns[7]);
                                if(!grid.BeginEdit()) throw new Exception("BeginEdit");
                                var output=(ComboBox)grid.Columns[7].GetCellContent(grid.SelectedItem);
                                output.SelectedItem=Ecu.StateMachine.Output.Silent;
                                grid.CommitEdit(DataGridEditingUnit.Cell,true);
                                grid.CommitEdit(DataGridEditingUnit.Row,true);
                                var previewTask=w.Dispatcher.InvokeAsync(()=>{
                                    var preview=form.OwnedWindows.OfType<DiagramWindow>().Single();
                                    try
                                    {
                                        preview.EventName.SelectedItem="Lock";
                                        Click(preview.StepButton);
                                        if(!preview.Current.Text.Contains("Locked")) throw new Exception("Trial transition");
                                        preview.EventName.SelectedItem="SetLevel";
                                        preview.Argument.Text="50";
                                        Click(preview.StepButton);
                                        if(!preview.Status.Text.Contains("Silent")) throw new Exception("Trial output");
                                        preview.Query.Text="状態遷移!12";
                                        var rule=(DiagramRule)preview.Rows.SelectedItem;
                                        if(rule.Output!="Silent") throw new Exception("Draft preview");
                                        Click(preview.EditButton);
                                    }
                                    finally { if(preview.IsVisible) preview.Close(); }
                                });
                                Click(form.PreviewButton);
                                await previewTask.Task;
                                if(((TransitionRow)grid.SelectedItem).Row!=12) throw new Exception("Draft navigation");
                                form.SaveAs(edited);
                            }
                            finally { if(form.IsVisible) form.Close(); }
                        });
                        Click((Button)dialog.FindName("TransitionButton"));
                        await formTask.Task.Unwrap();
                        Click((Button)dialog.FindName("ApplyButton"));
                    }
                    finally { if(dialog.IsVisible) dialog.Close(); }
                });
                try
                {
                    Menu("AssistButton");
                    await editTask.Task.Unwrap();
                    Get<ComboBox>("CanSelect").SelectedIndex=1;
                    Click(Get<Button>("CanSend"));
                    if(!Get<TextBlock>("Hint").Text.Contains("B12A")) throw new Exception("CAN GUI");
                    async Task Can(string id,string data,string expected)
                    {
                        using var body=new System.Net.Http.StringContent(
                            $$"""{"requestId":"can","channel":"CAN1","type":"can.tx","id":"{{id}}","data":"{{data}}"}""",
                            System.Text.Encoding.UTF8,"application/json");
                        using var response=await http.PostAsync("http://127.0.0.1:51000/api/v1/exchange",body);
                        response.EnsureSuccessStatusCode();
                        using var doc=System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                        var received=doc.RootElement.GetProperty("frames");
                        if(expected==null ? received.GetArrayLength()!=0 : received[0].GetProperty("data").GetString()!=expected)
                            throw new Exception(received.ToString());
                    }
                    await Can("0x351","C0","D0");
                    await Can("0x350","A155",null);
                    await Can("0x350","A0","B02A");
                    await Task.Delay(300);
                    Check("Locked");
                    await CaptureGraph("locked");
                    if(!graph.Current.Text.Contains("Locked") || graph.Trail.Items.Count!=1) throw new Exception("CAN diagram");
                    graph.Query.Text="状態遷移!12";
                    var jumpTask=w.Dispatcher.InvokeAsync(()=>{
                        var editor=graph.OwnedWindows.OfType<TransitionWindow>().Single();
                        try
                        {
                            if(((TransitionRow)editor.Rules.SelectedItem).Row!=12) throw new Exception("Wrong editor row");
                        }
                        finally { editor.Close(); }
                    });
                    Click(graph.EditButton);
                    await jumpTask;
                    Console.WriteLine("Transition editor and CAN HTTP OK");
                }
                finally { System.IO.File.Delete(edited); }
                var shareTask=w.Dispatcher.InvokeAsync(()=>{
                    var dialog=w.OwnedWindows.OfType<WorkbookWindow>().Single();
                    try
                    {
                        ((ComboBox)dialog.FindName("Templates")).SelectedIndex=6;
                        Click((Button)dialog.FindName("ApplyButton"));
                    }
                    finally { if(dialog.IsVisible) dialog.Close(); }
                });
                Menu("AssistButton");
                await shareTask.Task;
                Get<ComboBox>("CanSelect").SelectedIndex=0;
                Get<TextBox>("CanValue").Text="1";
                Click(Get<Button>("CanSend"));
                Get<ComboBox>("CanSelect").SelectedIndex=1;
                Get<TextBox>("CanValue").Text="A1D204FF838B";
                Click(Get<Button>("CanSend"));
                await Task.Delay(450);
                Check("Active");
                if(!Get<TextBlock>("CanLatest").Text.Contains("0x560   D204FF838B")) throw new Exception("CAN notification missing");
                if(args.Length>0)
                {
                    var root=(FrameworkElement)w.Content;
                    var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using var file=System.IO.File.Create(args[0]+".shared.png");
                    encoder.Save(file);
                }
                Console.WriteLine("Shared CAN GUI OK");
                await CaptureGraph("sharedmap");
                if(graph.Trail.Items.Count!=1 || !graph.LastMove.Text.Contains("Standby → Active")) throw new Exception("Repeated event erased transition");
                Click(graph.FollowButton);
                if(graph.Rows.Items.Cast<DiagramRule>().Any(r=>r.From!="Active")) throw new Exception("Track current");
                var multiTask=w.Dispatcher.InvokeAsync(async ()=>{
                    var dialog=w.OwnedWindows.OfType<WorkbookWindow>().Single();
                    try
                    {
                        ((ComboBox)dialog.FindName("Templates")).SelectedIndex=7;
                        var treeTask=w.Dispatcher.InvokeAsync(async ()=>{
                            var editor=dialog.OwnedWindows.OfType<TransitionWindow>().Single();
                            try
                            {
                                Click(editor.TreeButton);
                                await Task.Delay(200);
                                if(!editor.TreePanel.IsVisible || editor.NodeGrid.Items.Count!=7) throw new Exception("Missing state structure");
                                if(args.Length>0)
                                {
                                    var root=(FrameworkElement)editor.Content;
                                    var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                                    bmp.Render(root);
                                    var encoder=new PngBitmapEncoder();
                                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                                    using var file=System.IO.File.Create(args[0]+".tree.png");
                                    encoder.Save(file);
                                }
                                Click(editor.TreeButton);
                            }
                            finally {editor.Close();}
                        });
                        Click(dialog.TransitionButton);
                        await treeTask.Task.Unwrap();
                        Click(dialog.ApplyButton);
                    }
                    finally { if(dialog.IsVisible) dialog.Close(); }
                });
                Menu("AssistButton");
                await multiTask.Task.Unwrap();
                Get<TextBox>("CanValue").Text="1";
                Click(Get<Button>("CanSend"));
                await Expect("CHECK","Idle");
                await Expect("START","Running");
                await Expect("MUTE","Muted");
                await Expect("CHECK","ERR");
                await Expect("DRIVE?","Running");
                await Expect("LINK?","Muted");
                await CaptureGraph("multi");
                if(!graph.MachineSummary.Text.Contains("Powered › Running") || !graph.MachineSummary.Text.Contains("Muted")
                    || graph.Trail.Items.Count!=4) throw new Exception(graph.MachineSummary.Text);
                using var machines=System.Text.Json.JsonDocument.Parse(await http.GetStringAsync("http://127.0.0.1:51000/api/v1/machines"));
                if(machines.RootElement.GetArrayLength()!=2 || machines.RootElement[1].GetProperty("state").GetString()!="Muted")
                    throw new Exception("Machines API");
                graph.MachineFilter.SelectedIndex=2;
                if(!graph.Current.Text.Contains("Muted") || graph.Trail.Items.Count!=2 ||
                    graph.Rows.Items.Cast<DiagramRule>().Any(r=>r.From!="Muted")) throw new Exception("Machine filter");
                Console.WriteLine("Parallel machines and tree editor OK");
                var chainTask=w.Dispatcher.InvokeAsync(async ()=>{
                    var dialog=w.OwnedWindows.OfType<WorkbookWindow>().Single();
                    try
                    {
                        ((ComboBox)dialog.FindName("Templates")).SelectedIndex=8;
                        var actionTask=w.Dispatcher.InvokeAsync(async ()=>{
                            var editor=dialog.OwnedWindows.OfType<TransitionWindow>().Single();
                            try
                            {
                                Click(editor.ActionButton);
                                await Task.Delay(250);
                                if(!editor.ActionsPanel.IsVisible || editor.ActionGrid.Items.Count!=14) throw new Exception("Action panel");
                                if(args.Length>0)
                                {
                                    var root=(FrameworkElement)editor.Content;
                                    var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                                    bmp.Render(root);
                                    var encoder=new PngBitmapEncoder();
                                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                                    using var file=System.IO.File.Create(args[0]+".actions.png");
                                    encoder.Save(file);
                                }
                                Click(editor.ActionButton);
                            }
                            finally { editor.Close(); }
                        });
                        Click(dialog.TransitionButton);
                        await actionTask.Task.Unwrap();
                        Click(dialog.ApplyButton);
                    }
                    finally {if(dialog.IsVisible) dialog.Close();}
                });
                Menu("AssistButton");
                await chainTask.Task.Unwrap();
                Get<TextBox>("CanValue").Text="1";
                Click(Get<Button>("CanSend"));
                await Task.Delay(1100);
                await CaptureGraph("chain");
                if(!graph.MachineSummary.Text.Contains("Awake › Ready") || !graph.MachineSummary.Text.Contains("Online")) throw new Exception("Chain");
                var actions=await http.GetStringAsync("http://127.0.0.1:51000/api/v1/actions");
                if(!actions.Contains("Connect")) throw new Exception(actions);
                await Expect("TEST","OK 1");
                await Expect("MUTE","Offline");
                await Expect("TEST","ERR");
                await Expect("RESUME","Online");
                Get<TextBox>("CanValue").Text="0";
                Click(Get<Button>("CanSend"));
                await Expect("INFO?","0,0,1,1");
                Console.WriteLine("Entry/Exit, guards and delivery OK");
                graph.Close();
                Console.WriteLine("Live diagrams and draft navigation OK");
                Console.WriteLine("Monitor and reload OK");
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            finally { w.Close(); }
        };
        app.Run();
        return Environment.ExitCode;
    }
}












