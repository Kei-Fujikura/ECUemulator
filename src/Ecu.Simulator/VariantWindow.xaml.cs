using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Ecu.Simulator;

public partial class VariantWindow : Window
{
    internal VariantBook? Book {get;private set;}
    internal VariantBook.Part? Selected => List.SelectedItem as VariantBook.Part;
    string? source;
    internal VariantWindow(string? path,string? number)
    {
        InitializeComponent();
        if(path!=null) Open(path,number);
    }
    void Open(string path,string? number=null)
    {
        source=path;
        SourcePath.Text=path;
        RefreshButton.IsEnabled=true;
        Book=null;
        List.ItemsSource=null;
        FieldList.ItemsSource=null;
        try
        {
            var book=new VariantBook(path);
            if(book.Items.Count==0) throw new FormatException("単品ブックです。「単品から作成」で別名保存してください。");
            Book=book;
            FieldSearch.Clear();
            FieldList.ItemsSource=book.Fields.ToArray();
            Search.Clear();
            List.ItemsSource=book.Items;
            List.SelectedItem=book.Items.FirstOrDefault(p=>p.Number==number);
            Status.Text=$"{book.Items.Count} 品番。切り替える前にホストからの送信を停止してください。";
        }
        catch(Exception e){ Status.Text=e.Message; }
    }
    static string? Pick()
    {
        var d=new OpenFileDialog { Filter="Excel (*.xlsx)|*.xlsx" };
        return d.ShowDialog()==true?d.FileName:null;
    }
    static string? NewFile(string name)
    {
        var d=new SaveFileDialog { Filter="Excel (*.xlsx)|*.xlsx",FileName=name,OverwritePrompt=false,
            Title="新しい名前で保存（既存ファイルは上書きできません）" };
        return d.ShowDialog()==true?d.FileName:null;
    }
    void Browse(object sender,RoutedEventArgs e){ if(Pick() is {} path) Open(path); }
    void Create(object sender,RoutedEventArgs e){ if(Pick() is {} path) Make(path,false); }
    void Demo(object sender,RoutedEventArgs e)=>Make(Path.Combine(AppContext.BaseDirectory,"Products","TimerDemo","Timed.xlsx"),true);
    void StreamDemo(object sender,RoutedEventArgs e)=>Make(Path.Combine(AppContext.BaseDirectory,"Products","StreamDemo","Stream.xlsx"),true);
    void Make(string path,bool demo)
    {
        try
        {
            if(NewFile("Series.xlsx") is not {} dest) return;
            var original=new VariantBook(path);
            if(original.Items.Count==0) new LevelModel().Load(path);
            original.Write(dest,null,demo);
            Open(dest,"CAM-01");
        }
        catch(Exception e){ Status.Text=e.Message; }
    }
    void RefreshBook(object sender,RoutedEventArgs e){ if(source!=null) Open(source,Selected?.Number); }
    void Filter(object sender,TextChangedEventArgs e)
    {
        if(Book==null) return;
        var s=Search.Text.Trim();
        List.ItemsSource=Book.Items.Where(i=>i.Number.Contains(s,StringComparison.OrdinalIgnoreCase)
            ||i.Pattern.Contains(s,StringComparison.OrdinalIgnoreCase)).ToList();
    }
    void ShowChanges(object sender,SelectionChangedEventArgs e)
    {
        ApplyButton.IsEnabled=ExportButton.IsEnabled=Selected!=null;
        SharedGroup.IsExpanded=false;
        ChangeScroll.ScrollToTop();
        var item=Selected;
        SharedGroup.Visibility=item==null?Visibility.Collapsed:Visibility.Visible;
        SharedItems.ItemsSource=item==null?null:Book!.SharedNumbers(item);
        SharedGroup.Header=$"同じ動作を使う品番　{SharedItems.Items.Count} 件";
        Details.Text=item==null?"品番を選択してください。":Book!.Preview(item);
    }
    void FilterFields(object sender,TextChangedEventArgs e)
    {
        if(Book==null) return;
        var query=FieldSearch.Text.Trim();
        FieldList.ItemsSource=Book.Fields.Where(f=>f.Key.Contains(query,StringComparison.OrdinalIgnoreCase)
            || f.Common.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
    }
    void Export(object sender,RoutedEventArgs e)
    {
        try
        {
            if(Selected is not {} item || NewFile("Product.xlsx") is not {} dest) return;
            Book!.Write(dest,item.Number);
            Status.Text=$"{item.Number} を保存しました。{dest}";
        }
        catch(Exception ex){ Status.Text=ex.Message; }
    }
    void Apply(object sender,RoutedEventArgs e)=>DialogResult=true;
}
