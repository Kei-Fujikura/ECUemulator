using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Ecu.Simulator;

internal partial class WorkbookWindow : Window
{
    readonly string[] files=["Starter/Starter.xlsx","UartDemo/EcuModel.xlsx","PacketDemo/Packet.xlsx","TimerDemo/Timed.xlsx","StreamDemo/Stream.xlsx","CanDemo/Can.xlsx","SharedDemo/Shared.xlsx","MultiDemo/Multi.xlsx","ChainDemo/Chain.xlsx"];
    readonly string[] reserved;
    string TemplatePath => Path.Combine(AppContext.BaseDirectory,"Products",files[Templates.SelectedIndex]);
    internal string Selected { get; private set; } = "";
    public WorkbookWindow(string[] reserved,string? current)
    {
        this.reserved=reserved;
        InitializeComponent();
        Templates.ItemsSource=new[]{"基本   /   文字列・バイナリとホスト通信","UART   /   変数と状態ロック","一括通信   /   複数項目のバイナリ構造","時間制御   /   タイマーと演算","自発送信   /   周期通知","仮想 CAN   /   読出し・書込み・ロック","CAN ＋ UART   /   共有変数と周期送信","階層と並列   /   運転・通信マシン","マシン間連携   /   電源・起動・通信"};
        Templates.SelectedIndex=0;
        if(current!=null) SelectFile(current,false);
    }
    void Choose(object sender,SelectionChangedEventArgs e)
    {
        if(Templates.SelectedIndex>=0) SelectFile(TemplatePath,true);
    }
    void SelectFile(string path,bool example)
    {
        if(!string.Equals(Path.GetExtension(path),".xlsx",StringComparison.OrdinalIgnoreCase))
        { MessageBox.Show(this,".xlsx を指定してください。"); return; }
        Selected=path;
        FileName.Text=Path.GetFileName(path)+"     "+Path.GetDirectoryName(path);
        FileName.ToolTip=path;

        EditButton.IsEnabled=!example && !files.Any(f=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"Products",f)).Equals(Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase));
        ReviewFile();
    }
    void Browse(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog { Filter="製品定義 (*.xlsx)|*.xlsx" };
        if(dialog.ShowDialog(this)==true) SelectFile(dialog.FileName,false);
    }
    void Create(object sender,RoutedEventArgs e)
    {
        var dialog=new SaveFileDialog { Filter="製品定義 (*.xlsx)|*.xlsx", FileName="MyProduct.xlsx",OverwritePrompt=false,Title="新しいファイル名を指定してください（上書き不可）" };
        if(dialog.ShowDialog(this)!=true) return;
        if(!string.Equals(Path.GetExtension(dialog.FileName),".xlsx",StringComparison.OrdinalIgnoreCase))
        { MessageBox.Show(this,".xlsx を指定してください。"); return; }
        try { File.Copy(TemplatePath,dialog.FileName,false); SelectFile(dialog.FileName,false); }
        catch(Exception ex) { MessageBox.Show(this,ex.Message,"新規作成失敗"); }
    }
    void Edit(object sender,RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Selected){UseShellExecute=true}); }
        catch(Exception ex) { MessageBox.Show(this,ex.Message,"Excel を開けません"); }
    }
    void Review(object sender,RoutedEventArgs e)=>ReviewFile();
    bool ReviewFile()
    {
        var result=new WorkbookReview(Selected,reserved);
        bool ok=result.Issues.Count==0;
        Summary.Text=ok?"定義を読み込めました。保存後は「保存内容を確認」を押してください。":$"要確認   {result.Issues.Count} 件   /   修正して Excel を保存してください。";
        Summary.Foreground=ok?System.Windows.Media.Brushes.Teal:System.Windows.Media.Brushes.Firebrick;
        Findings.Text=string.Join("\n\n",result.Issues.Concat(result.Hints));
        Frames.Text=string.Join("\n",result.Preview);
        ApplyButton.IsEnabled=ok;
        AddButton.IsEnabled=ok && result.HasUart;
        return ok;
    }
    void EditRules(object sender,RoutedEventArgs e)
    {
        try
        {
            var dialog=new TransitionWindow(Selected,reserved){Owner=this,Opacity=Opacity};
            if(dialog.ShowDialog()==true) SelectFile(dialog.Destination,false);
        }
        catch(Exception ex){ MessageBox.Show(this,ex.Message,"状態遷移を開けません"); }
    }
    void AddCommands(object sender,RoutedEventArgs e)
    {
        try
        {
            var dialog=new CommandWindow(Selected,reserved){Owner=this,Opacity=this.Opacity};
            if(dialog.ShowDialog()!=true) return;
            SelectFile(dialog.Destination,false);
            Findings.Text="追加した行   "+dialog.Changes+"\n\n"+Findings.Text;
        }
        catch(Exception ex) { MessageBox.Show(this,ex.Message,"製品定義を確認してください"); }
    }
    void Apply(object sender,RoutedEventArgs e)
    {
        if(ReviewFile()) DialogResult=true;
    }
}








