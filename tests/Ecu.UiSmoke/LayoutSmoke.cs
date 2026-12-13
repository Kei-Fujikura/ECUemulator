using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ecu.Simulator;

internal static class LayoutSmoke
{
    static void Require(bool ok,string why)
    {
        if(!ok) throw new Exception(why);
    }
    static void Save(Window window,string file)
    {
        var root=(FrameworkElement)window.Content;
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth+root.Margin.Left+root.Margin.Right),
            (int)Math.Ceiling(root.ActualHeight+root.Margin.Top+root.Margin.Bottom),96,96,PixelFormats.Pbgra32);
        var bg=new DrawingVisual();
        using(var dc=bg.RenderOpen()) dc.DrawRectangle(window.Background,null,new Rect(0,0,bmp.PixelWidth,bmp.PixelHeight));
        bmp.Render(bg);
        bmp.Render(root);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs=File.Create(file+".png");
        encoder.Save(fs);
    }
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void Toggle(CheckBox box)
    {
        box.IsChecked=box.IsChecked!=true;
        box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
    }
    static async Task Layout()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(70);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }
    public static async Task Run(MainWindow w,string output)
    {
        Directory.CreateDirectory(output);
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var file=Path.Combine(dir.FullName,"Bench.xlsx");
            var sample=Path.Combine(AppContext.BaseDirectory,"Products","TimerDemo","Timed.xlsx");
            File.Copy(sample,file);
            using(var zip=ZipFile.Open(file,ZipArchiveMode.Update))
            {
                WorkbookXml.Append(zip,"内部変数",Enumerable.Range(1,90).Select(i=>new object[]{$"Signal_{i:D3}","UInt8",42,0,255,"RAM","mA"}).ToArray());
                WorkbookXml.Append(zip,"電圧ポート",Enumerable.Range(1,10).Select(i=>new object[]{$"AUX_{i:D2}",0,16,12,10,8}).ToArray());
                WorkbookXml.Append(zip,"状態遷移",Enumerable.Range(1,27).Select(i=>new object[]{
                    i==1?"Idle":$"Mode_{i-1:D2}",$"EnterDiagnosticService_{i:D2}",null,null,i==27?"Idle":$"Mode_{i:D2}","Keep","Reply"}).ToArray());
            }
            w.UseTable(file);
            Require(w.VariableGrid.Items.Count==95 && w.PortList.Children.Count==11,w.Hint.Text);
            bool InFrame(FrameworkElement e)
            {
                var r=(FrameworkElement)w.Content;
                var p=e.TranslatePoint(new Point(),r);
                return e.IsVisible && p.Y>=-1 && p.Y+e.ActualHeight<=r.ActualHeight+1 && p.X>=-1 && p.X+e.ActualWidth<=r.ActualWidth+1;
            }
            foreach(var (width,height) in new[]{(970,770),(1280,672),(920,540),(720,430),(1093,566),(1536,816)})
            {
                w.Width=width;w.Height=height;
                foreach(TabItem tab in w.Workspace.Items)
                {
                    w.Workspace.SelectedItem=tab;
                    await Layout();
                    Require(InFrame(w.CurrentState)&&InFrame(w.TableName)&&InFrame(w.Hint)&&InFrame(w.ResetButton),"Fixed elements outside window");
                    if(tab==w.VariableTab)
                    {
                        Require(InFrame(w.VariableGrid)&&w.VariableGrid.ActualHeight>80,"Variable grid clipped");
                        if(width==970||width==720)Save(w,Path.Combine(output,"Variables"+width));
                    }
                    if(tab==w.VoltageTab)
                    {
                        w.PortScroll.ScrollToBottom();await Layout();
                        Require(InFrame(((Grid)w.PortList.Children[10]).Children.OfType<Button>().Single()),"Last port clipped");
                        w.PortScroll.ScrollToTop();
                    }
                    if(tab==w.CommunicationTab && width==970)Save(w,Path.Combine(output,"Communication"));
                }
                Console.WriteLine($"{width}x{height}: header and feedback visible on all tabs");
            }
            w.Width=970;w.Height=770;
            w.Workspace.SelectedItem=w.VariableTab;
            w.VariableSearch.Text="signal_090";
            await Layout();
            Require(w.VariableGrid.Items.Count==1,"filter");
            var row=(DataGridRow)w.VariableGrid.ItemContainerGenerator.ContainerFromIndex(0);
            var presenter=(ContentPresenter)w.VariableGrid.Columns[0].GetCellContent(row);
            Toggle((CheckBox)VisualTreeHelper.GetChild(presenter,0));
            w.VariableSearch.Clear();
            Toggle(w.PinnedOnly);
            Require(w.VariableGrid.Items.Count==1 && ((VariableRow)w.VariableGrid.Items[0]).Name=="Signal_090","pinned only");
            Click(w.ReloadButton);
            Require(w.VariableGrid.Items.Count==1,"pin lost on reload");
            w.Workspace.SelectedItem=w.VoltageTab;await Layout();
            var first=(Grid)w.PortList.Children[0];
            var field=first.Children.OfType<TextBox>().Single();
            var apply=first.Children.OfType<Button>().Single();
            field.Text="invalid";Click(apply);await Layout();
            Require(field.Text=="invalid"&&w.Hint.Text.Contains("数値")&&InFrame((FrameworkElement)first.Children[^1]),"invalid voltage");
            Save(w,Path.Combine(output,"Voltage"));
            field.Text="999";Click(apply);Require(w.Hint.Text.Contains("範囲"),"range");
            field.Text="12";Click(apply);Require(w.Hint.Text.Contains("適用")&&!first.Children[^1].IsVisible,"correct voltage");
            Click(w.DiagramButton);await Layout();
            var graph=w.OwnedWindows.OfType<DiagramWindow>().Single();
            Require(graph.Nearby.IsChecked==true&&graph.Map.Width<31*270&&graph.Zoom.Value>=0.75,"local graph");
            Console.WriteLine($"Nearby: {graph.Map.Width/270} / 31 states at {graph.Zoom.Value:P0}");
            Save(graph,Path.Combine(output,"Nearby"));
            Toggle(graph.Nearby);await Layout();
            Require(graph.Map.Width==31*270 && graph.Viewport.ScrollableWidth<1,"fit graph");
            graph.Close();
            var edit=new TransitionWindow(file,[]){Owner=w,Width=900,Height=490,Opacity=0,ShowInTaskbar=false,ShowActivated=false};
            edit.Show();edit.Query.Text="EnterDiagnosticService";await Layout();
            Require(edit.Rules.Items.Count==27 && edit.Rules.ActualHeight>=180,"small editor");
            Console.WriteLine($"Small editor: {edit.Rules.ActualHeight:0} DIP");
            Save(edit,Path.Combine(output,"Editor"));edit.Close();
            var series=Path.Combine(dir.FullName,"Series.xlsx");
            new VariantBook(sample).Write(series,null,true);
            using(var zip=ZipFile.Open(series,ZipArchiveMode.Update))
                WorkbookXml.Append(zip,"品番一覧",Enumerable.Range(4,198).Select(i=>new object[]{$"MODEL-XR-{i:D4}","短時間起動"}).ToArray());
            var picker=new VariantWindow(series,"CAM-02"){Owner=w,Opacity=0,ShowInTaskbar=false,ShowActivated=false};
            picker.Show();picker.SourcePath.Text="Series.xlsx";await Layout();
            Require(picker.SharedItems.Items.Count==200&&!picker.SharedGroup.IsExpanded && picker.ChangeScroll.ScrollableHeight==0 && picker.Details.Text.Contains("→ 500"),"shared parts");
            Save(picker,Path.Combine(output,"Parts"));picker.Close();
            w.UseTable(Path.Combine(AppContext.BaseDirectory,"Products","Starter","Starter.xlsx"));await Layout();
            Require(w.VoltageTab.Visibility==Visibility.Collapsed && w.VariableGrid.Items.Count==2,"empty ports / clear pins");
            Save(w,Path.Combine(output,"Starter"));
            Console.WriteLine("Layout checks OK");
        }
        finally {dir.Delete(true);}
    }
}
