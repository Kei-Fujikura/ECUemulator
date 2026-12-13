using System.IO;
using System.Windows;
using System.Windows.Controls;
using Ecu.StateMachine;
using Ecu.Uart;
using Microsoft.Win32;

namespace Ecu.Simulator;

internal partial class CommandWindow : Window
{
    readonly string source;
    readonly string[] reserved;
    internal string Destination {get;private set;}="";
    internal string Changes {get;private set;}="";
    internal CommandWindow(string source,string[] reserved)
    {
        this.source=source;
        this.reserved=reserved;
        InitializeComponent();
        var rules=ExcelProduct.Load(source,out var product);
        if(product==null) throw new FormatException("UART設定を含む製品を選んでください。");
        SourceLabel.Text=Path.GetFileName(source)+"   /   内部変数・UART通信・状態遷移に追記します。";
        Channel.ItemsSource=product.Profiles.Keys.ToArray();
        Channel.SelectedIndex=0;
        State.ItemsSource=rules.Rules.Select(r=>r.From).Concat(rules.Configuration.Nodes.Select(n=>n.Name)).Distinct().ToArray();
        State.SelectedItem=rules.Initial.State;
        ExcelTable.Load(source,(sheets,_)=>Host.IsChecked=Host.IsEnabled=sheets.Contains("ホスト通信"));
        Mode.SelectedIndex=Kind.SelectedIndex=0;
        Rename(this,null!);
    }
    void Rename(object sender,TextChangedEventArgs e)
    {
        if(Events!=null) Events.Text=$"イベント    Get{VarName.Text.Trim()}   /   Set{VarName.Text.Trim()}";
    }
    void ChangeKind(object sender,SelectionChangedEventArgs e)
    {
        bool flag=Kind.SelectedIndex==1;
        Maximum.IsEnabled=!flag;
        Maximum.Text=flag?"1":"100";
        Initial.Text=flag?"0":"10";
        Sample.Text=flag?"1":"35";
    }
    void Example(object sender,SelectionChangedEventArgs e)
    {
        bool hex=Mode.SelectedIndex==1;
        Read.Text=hex?"hex:30 00":"text:GAIN?";
        Answer.Text=hex?"hex:B0 {value}":"text:GAIN={value}";
        Write.Text=hex?"hex:31 {value}":"text:GAIN={value}";
        Ack.Text=hex?"hex:B1 {value}":"text:OK {value}";
        Reject.Text=hex?"hex:FF 03":"text:ERR";
        Tip.Text="入力例を切り替えると電文欄が置き換わります。変数名を変えても電文は変わりません。"+
            " ヘッダと終端は UART設定を使います。{value} は 1 個の整数です。";
    }
    void Save(object sender,RoutedEventArgs args)
    {
        var dialog=new SaveFileDialog{Filter="製品定義 (*.xlsx)|*.xlsx",Title="新しいファイル名で保存（上書き不可）",
            FileName=Path.GetFileNameWithoutExtension(source)+"_追加.xlsx",OverwritePrompt=false};
        if(dialog.ShowDialog(this)!=true) return;
        try
        {
            SaveAs(dialog.FileName);
        }
        catch(Exception ex){ MessageBox.Show(this,ex.Message,"追加できませんでした"); }
    }
    internal void SaveAs(string path)
    {
        int Number(TextBox field)=>int.TryParse(field.Text,out var n)?n:throw new FormatException("初期値・上限・試行値は整数で指定してください。");
        var spec=new CommandAddition(VarName.Text.Trim(),(string)Channel.SelectedItem,(string)State.SelectedItem,
            Kind.SelectedIndex==1,Number(Initial),Number(Maximum),Number(Sample),Read.Text.Trim(),Answer.Text.Trim(),
            Write.Text.Trim(),Ack.Text.Trim(),Reject.Text.Trim(),Host.IsChecked==true);
        Changes=spec.Save(source,path,reserved);
        Destination=path;
        DialogResult=true;
    }
}
