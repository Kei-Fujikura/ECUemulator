using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Ecu.Uart;

namespace Ecu.Simulator;

internal sealed class VariableRow(ExcelProduct.Variable source) : INotifyPropertyChanged
{
    public string Name=>source.Name;
    public string Unit=>source.Unit;
    public string Type=>source.Type.ToString();
    public string Access=>source.Access.ToString();
    public bool Pinned { get; set; }
    public string Value {get;private set;}=source.Value;
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Update()
    {
        if(Value==source.Value) return;
        Value=source.Value;
        PropertyChanged?.Invoke(this,new(nameof(Value)));
    }
}

public partial class MainWindow
{
    VariableRow[] variableRows=[];
    ICollectionView? view;
    (string? Path,string? Number) watched;

    void BindVariables()
    {
        var identity=(TableName.ToolTip as string,partNumber);
        bool same=watched==identity;
        var pins=variableRows.Where(r=>same && r.Pinned).Select(r=>r.Name).ToHashSet();
        watched=identity;
        view=null;
        if(!same) {VariableSearch.Clear();PinnedOnly.IsChecked=false;}
        lock(ecu.Model.Sync)
            variableRows=ecu.Model.Product?.Variables.Select(v=>new VariableRow(v){Pinned=pins.Contains(v.Name)}).ToArray()??[];
        if(!variableRows.Any(v=>v.Pinned)) PinnedOnly.IsChecked=false;
        VariableTab.Visibility=variableRows.Length>0?Visibility.Visible:Visibility.Collapsed;
        VariableTab.Header=$"内部変数  {variableRows.Length}";
        view=CollectionViewSource.GetDefaultView(variableRows);
        VariableGrid.ItemsSource=view;
        FilterVariables();
    }

    void SearchVariables(object sender,TextChangedEventArgs e)=>FilterVariables();
    void PinFilter(object sender,RoutedEventArgs e)=>FilterVariables();
    void FilterVariables()
    {
        if(view==null) return;
        string query=VariableSearch.Text.Trim();
        bool pinsOnly=PinnedOnly.IsChecked==true;
        view.Filter=item=>item is VariableRow row && (!pinsOnly||row.Pinned) &&
            row.Name.Contains(query,StringComparison.OrdinalIgnoreCase);
        VariableCount.Text=$"{VariableGrid.Items.Count} / {variableRows.Length} 件    監視 {variableRows.Count(v=>v.Pinned)} 件";
    }
    void UpdateVariables()
    {
        if(!VariableTab.IsSelected) return;
        lock(ecu.Model.Sync)
            foreach(var row in variableRows) row.Update();
    }
}
