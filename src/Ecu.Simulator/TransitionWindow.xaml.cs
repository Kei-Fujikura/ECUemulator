using System.IO;
using System.Windows;
using System.Windows.Controls;
using Ecu.StateMachine;
using Microsoft.Win32;

namespace Ecu.Simulator;

internal partial class TransitionWindow : Window
{
    readonly TransitionBook book;
    readonly string[] reserved;
    public string Destination {get; private set;}="";
    public TransitionWindow(string path,string[] reserved)
    {
        this.reserved=reserved;
        book=new(path);
        InitializeComponent();
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        SizeChanged+=(_,_)=>HelpText.Visibility=ActualHeight<600?Visibility.Collapsed:Visibility.Visible;
        FileLabel.Text=Path.GetFileName(path);
        Start.ItemsSource=book.Rows.Select(r=>r.From).Distinct().ToArray();
        Start.Text=book.Initial;
        InitialValue.Text=book.Value;
        Updates.ItemsSource=Enum.GetValues<Update>();
        Outputs.ItemsSource=Enum.GetValues<Output>();
        Rules.ItemsSource=book.Rows;
        NodeGrid.ItemsSource=book.Nodes;
        ActionGrid.ItemsSource=book.Actions;
        Operations.ItemsSource=new[]{"Set","Add","Require","Emit"};
        ActionButton.Visibility=book.HasActions?Visibility.Visible:Visibility.Collapsed;
        TreeButton.Visibility=book.Original.Configuration.Explicit?Visibility.Visible:Visibility.Collapsed;
        RefreshStates();
        Refresh();
    }
    bool refreshing;
    void ToggleTree(object sender,RoutedEventArgs e)
    {
        Commit();
        bool show=TreePanel.Visibility!=Visibility.Visible;
        ActionButton.IsEnabled=!show;
        TreePanel.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        Rules.Visibility=SettingsPanel.Visibility=RuleCommands.Visibility=RoutePanel.Visibility=show?Visibility.Collapsed:Visibility.Visible;
        TreeButton.Content=show?"状態遷移表に戻る":"マシンと階層を編集";
        if(!show) RefreshStates();
    }
    void ToggleActions(object sender,RoutedEventArgs e)
    {
        Commit();
        bool show=ActionsPanel.Visibility!=Visibility.Visible;
        TreeButton.IsEnabled=!show;
        ActionsPanel.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        Rules.Visibility=SettingsPanel.Visibility=RuleCommands.Visibility=RoutePanel.Visibility=show?Visibility.Collapsed:Visibility.Visible;
        ActionButton.Content=show?"状態遷移表に戻る":"アクションを編集";
    }
    void AddAction(object sender,RoutedEventArgs e)
    {
        Commit();
        var tag=(string)((Button)sender).Tag;
        var rule=Rules.SelectedItem as TransitionRow;
        var row=new ActionRow{State=rule?.From??"",Event=tag==""?rule?.Event??"":tag};
        book.Actions.Add(row);
        ActionGrid.SelectedItem=row;
        ActionGrid.ScrollIntoView(row);
    }
    void DeleteAction(object sender,RoutedEventArgs e)
    {
        Commit();
        if(ActionGrid.SelectedItem is ActionRow row) book.Actions.Remove(row);
    }
    void AddNode(object sender,RoutedEventArgs e)
    {
        Commit();
        var node=new NodeRow {Machine=(NodeGrid.SelectedItem as NodeRow)?.Machine??""};
        book.Nodes.Add(node);
        NodeGrid.SelectedItem=node;
        NodeGrid.ScrollIntoView(node);
    }
    void DeleteNode(object sender,RoutedEventArgs e)
    {
        Commit();
        if(NodeGrid.SelectedItem is NodeRow row) book.Nodes.Remove(row);
    }
    internal void FocusRule(int number,Definition? expected=null)
    {
        if(expected!=null && (!book.Original.Configuration.Nodes.SequenceEqual(expected.Configuration.Nodes) ||
            !book.Original.Rules.SequenceEqual(expected.Rules) ||
            book.Original.Initial!=expected.Initial || !book.Original.VoltageRules.SequenceEqual(expected.VoltageRules)))
            throw new IOException("Excel の状態遷移が読み込み時から変わっています。再読込してから編集してください。");
        Query.Clear();
        Filter.SelectedIndex=0;
        var row=number>0 ? book.Rows.Single(r=>r.Row==number) : book.Rows.Where(r=>r.Row==0).ElementAt(-number-1);
        Rules.SelectedItem=row;
        Rules.ScrollIntoView(row);
    }
    void Preview(object sender,RoutedEventArgs e)
    {
        Commit();
        book.Initial=Start.Text;
        book.Value=InitialValue.Text;
        try
        {
            var diagram=new DiagramWindow(book.Preview()){Owner=this,Opacity=Opacity};
            if(diagram.ShowDialog()==true && diagram.SelectedRow is int n) FocusRule(n);
        }
        catch(Exception ex) { MessageBox.Show(this,ex.Message,"遷移条件を確認してください"); }
    }
    void RefreshStates()
    {
        refreshing=true;
        var selected=Filter.SelectedItem as string;
        var initial=Start.Text;
        var states=book.Rows.Select(r=>r.From).Concat(book.Nodes.Select(n=>n.Name))
            .Where(s=>s!="").Distinct().ToArray();
        Start.ItemsSource=states;
        Start.Text=initial;
        Filter.ItemsSource=new[]{"すべて"}.Concat(states).ToArray();
        Filter.SelectedIndex=Array.IndexOf(states,selected)+1;
        refreshing=false;
    }
    void Commit()
    {
        ActionGrid.CommitEdit(DataGridEditingUnit.Cell,true);
        ActionGrid.CommitEdit(DataGridEditingUnit.Row,true);
        NodeGrid.CommitEdit(DataGridEditingUnit.Cell,true);
        NodeGrid.CommitEdit(DataGridEditingUnit.Row,true);
        Rules.CommitEdit(DataGridEditingUnit.Cell,true);
        Rules.CommitEdit(DataGridEditingUnit.Row,true);
    }
    void Refresh()
    {
        if(refreshing || Rules==null) return;
        Commit();
        string text=Query.Text.Trim();
        Rules.Items.Filter=item=>item is TransitionRow r && (Filter.SelectedIndex<=0 || r.From==(string)Filter.SelectedItem)
            && $"{r.From} {r.Event} {r.To} {r.Output}".Contains(text,StringComparison.OrdinalIgnoreCase);
        Total.Text=$"{Rules.Items.Count} / {book.Rows.Count} 行    ・    {book.Rows.Select(r=>r.From).Distinct().Count()} 状態";
        if(Rules.SelectedItem==null && Rules.Items.Count>0) Rules.SelectedIndex=0;
        Describe();
    }
    void Describe()
    {
        if(Route==null) return;
        if(Rules.SelectedItem is not TransitionRow row) { Route.Text="行を選択してください"; return; }
        string range=row.Min=="" && row.Max==""?"":$"  [{row.Min} ～ {row.Max}]";
        Route.Text=$"{row.From}    ──   {row.Event}{range}   ──▶    {row.To}      /      {row.Output}";
    }
    void FilterChanged(object sender,SelectionChangedEventArgs e)=>Refresh();
    void Search(object sender,TextChangedEventArgs e)=>Refresh();
    void Inspect(object sender,SelectionChangedEventArgs e)=>Describe();
    void Edited(object sender,DataGridCellEditEndingEventArgs e)=>Dispatcher.InvokeAsync(()=>{
        if(!IsVisible) return;
        RefreshStates();
        Describe();
    });
    void Insert(TransitionRow row)
    {
        Commit();
        Query.Clear();
        Filter.SelectedIndex=0;
        book.Rows.Add(row);
        RefreshStates();
        Refresh();
        Rules.SelectedItem=row;
        Rules.ScrollIntoView(row);
    }
    void Add(object sender,RoutedEventArgs e)
    {
        string state=Filter.SelectedIndex>0?(string)Filter.SelectedItem:Start.Text;
        Insert(new(){From=state,To=state});
    }
    void Duplicate(object sender,RoutedEventArgs e)
    {
        if(Rules.SelectedItem is not TransitionRow r) return;
        Insert(new(){From=r.From,Event=r.Event,To=r.To,Min=r.Min,Max=r.Max,Update=r.Update,Output=r.Output});
    }
    void Remove(object sender,RoutedEventArgs e)
    {
        Commit();
        if(Rules.SelectedItem is TransitionRow r) book.Rows.Remove(r);
        RefreshStates();
        Refresh();
    }
    internal void SaveAs(string path)
    {
        Commit();
        book.Initial=Start.Text;
        book.Value=InitialValue.Text;
        book.Save(path,reserved);
        Destination=path;
        DialogResult=true;
    }
    void Save(object sender,RoutedEventArgs e)
    {
        var dialog=new SaveFileDialog{Filter="製品定義 (*.xlsx)|*.xlsx",FileName=Path.GetFileNameWithoutExtension(FileLabel.Text)+"_遷移.xlsx",
            Title="新しいファイル名を指定してください（上書き不可）",OverwritePrompt=false};
        if(dialog.ShowDialog(this)!=true) return;
        try { SaveAs(dialog.FileName); }
        catch(Exception ex) { MessageBox.Show(this,ex.Message,"保存できませんでした"); }
    }
}
