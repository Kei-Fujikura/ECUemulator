using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Text.Json;
using System.Collections.ObjectModel;

namespace Ecu.Simulator;

internal partial class TraceWindow : Window
{
    readonly UartTrace trace = new();
    readonly ObservableCollection<TraceEntry> visible = new();
    readonly DispatcherTimer timer = new() { Interval=TimeSpan.FromMilliseconds(250) };
    string filter="";
    long last;
    internal TraceWindow(VirtualServer server)
    {
        InitializeComponent();
        Rows.ItemsSource=visible;
        server.Trace=trace;
        Closed+=(_,_)=>{ timer.Stop(); trace.Recording=false; server.Trace=null; trace.Clear(); };
        timer.Tick+=(_,_)=>RefreshRows();
        RefreshRows();
        timer.Start();
    }
    void RefreshRows()
    {
        var (items,dropped)=trace.Snapshot();
        if (filter!=Query.Text.Trim() || items.Length==0 || items[0].Number>last+1)
        {
            filter=Query.Text.Trim();
            visible.Clear();
            last=0;
        }
        while (visible.Count>0 && visible[0].Number<items[0].Number) visible.RemoveAt(0);
        bool added=false;
        bool Match(string s)=>s.Contains(filter,StringComparison.OrdinalIgnoreCase);
        foreach(var row in items)
        {
            if(row.Number<=last) continue;
            last=row.Number;
            if(!Match(row.Channel) && !Match(row.RequestId) && !Match(row.Kind) &&
               !Match(row.Hex) && !Match(row.Detail) && !Match(row.Source)) continue;
            visible.Add(row);
            added=true;
        }
        if(added && AutoScroll.IsChecked==true) Rows.ScrollIntoView(visible[^1]);
        CountLabel.Text=$"{(trace.Recording?"記録中":"停止中")}    表示 {visible.Count} / {items.Length} 件    上限で除外 {dropped} 件";
    }
    void Inspect(object sender,SelectionChangedEventArgs e)
    {
        Info.Text=Rows.SelectedItem is TraceEntry r ?
            $"{r.Number}   {r.Time:yyyy-MM-dd HH:mm:ss.fff}   {r.Channel}   {r.Kind}   {r.RequestId}\n{r.Detail}\nHEX ({r.Hex.Length/2} byte)   {r.Hex}\nUTF-8   {r.Text}" : "";
    }
    void Pause(object sender,RoutedEventArgs e)
    {
        trace.Recording=!trace.Recording;
        PauseButton.Content=trace.Recording?"記録停止":"記録再開";
        RefreshRows();
    }
    void Clear(object sender,RoutedEventArgs e)
    {
        trace.Clear();
        RefreshRows();
    }
    void Save(object sender,RoutedEventArgs e)
    {
        RefreshRows();
        var rows=visible.ToArray();
        var dialog=new Microsoft.Win32.SaveFileDialog { FileName=$"uart-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl",
            Title=$"表示中の {rows.Length} 件を保存（電文の機密情報に注意）",Filter="JSON Lines|*.jsonl" };
        if(dialog.ShowDialog(this)!=true) return;
        try
        {
            File.WriteAllLines(dialog.FileName,rows.Select(r=>JsonSerializer.Serialize(new {
                r.Number,r.Time,r.Source,r.Channel,r.RequestId,r.Kind,r.Hex,r.Detail
            })));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        { MessageBox.Show(this,ex.Message,"保存失敗"); }
    }
}
