using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Ecu.StateMachine;

namespace Ecu.Simulator;

internal partial class DiagramWindow : Window
{
    readonly LevelModel? model;
    readonly Func<string?>? path;
    readonly Action<string>? apply;
    readonly Func<string?>? seriesTitle;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(175)};
    DiagramSnapshot snapshot;
    StateDiagram graph;
    string? from,to;
    bool follow;
    bool settingMachines;
    string? scope;
    StateMove[] VisibleMoves=>scope==null?snapshot.Moves:snapshot.Moves.Where(m=>snapshot.Definition.Configuration.Owner(m.From)==scope).ToArray();
    void SetMachines()
    {
        settingMachines=true;
        scope=null;
        MachineFilter.ItemsSource=new[]{"すべてのマシン"}.Concat(snapshot.Machines.Select(m=>m.Name)).ToArray();
        MachineFilter.SelectedIndex=0;
        MachineFilter.Visibility=snapshot.Machines.Length>1?Visibility.Visible:Visibility.Collapsed;
        settingMachines=false;
    }
    void ChangeMachine(object sender,SelectionChangedEventArgs e)
    {
        if(settingMachines) return;
        scope=MachineFilter.SelectedIndex>0?(string)MachineFilter.SelectedItem:null;
        graph=new(snapshot.Definition,scope);
        from=to=null;
        Query.Clear();
        RenderState();
        FitMap();
    }
    DiagramTrial? trial;
    public int? SelectedRow {get; private set;}

    public DiagramWindow(LevelModel model,Func<string?> path,Action<string> apply,Func<string?>? seriesTitle=null)
        :this(model.Diagram,model,path,apply,seriesTitle) {}
    public DiagramWindow(Definition draft)
        :this(new DiagramSnapshot(draft,0,draft.Initial,"",[]),null,null,null) {}

    DiagramWindow(DiagramSnapshot state,LevelModel? model,Func<string?>? path,Action<string>? apply,Func<string?>? seriesTitle=null)
    {
        this.seriesTitle=seriesTitle;
        this.model=model;
        this.path=path;
        this.apply=apply;
        snapshot=state;
        graph=new(state.Definition);
        InitializeComponent();
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        Nearby.IsChecked=graph.States.Length>5;
        if(model==null)
        {
            trial=new(state.Definition);
            snapshot=snapshot with {Current=trial.Current,Machines=trial.Machines};
            TrialPanel.Visibility=Visibility.Visible;
            SetEvents();
            TrailWidth.Width=new GridLength(0);
            TrailPanel.Visibility=FollowButton.Visibility=Visibility.Collapsed;
            EditButton.Content="選択行に戻る";
            Legend.Text="仮入力では電圧・タイマー・アクション・通信を実行しません。緑は仮の状態です。";
        }
        else
        {
            timer.Tick+=(_,_)=>RefreshLive();
            Closed+=(_,_)=>timer.Stop();
            timer.Start();
        }
        SetMachines();
        RenderState();
        Loaded+=(_,_)=>FitMap();
        if(model!=null) SizeChanged+=(_,_)=>{
            bool compact=ActualWidth<1000;
            TrailWidth.Width=new GridLength(compact?0:308);
            TrailPanel.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        };
    }
    void FitMap()
    {
        if(Viewport.ActualWidth>0 && Viewport.ActualHeight>0)
            Zoom.Value=Math.Clamp(Math.Min((Viewport.ActualWidth-6)/Map.Width,(Viewport.ActualHeight-6)/Map.Height),Nearby.IsChecked==true?0.75:Zoom.Minimum,1);
    }
    void ChangeArea(object sender,RoutedEventArgs e){Draw();FitMap();}
    void Fit(object sender,RoutedEventArgs e){Nearby.IsChecked=false; Draw(); FitMap();}
    void SetEvents()
    {
        EventName.ItemsSource=trial!.Choices.Select(r=>r.Event).Distinct().ToArray();
        EventName.SelectedIndex=0;
    }
    void ChooseEvent(object sender,SelectionChangedEventArgs e)
    {
        if(EventName.SelectedItem is not string name || trial==null) return;
        var row=trial.Choices.First(r=>r.Event==name);
        Argument.IsEnabled=row.Min!=null;
        Argument.Text=row.Min?.ToString()??"";
    }
    void Step(object sender,RoutedEventArgs e)
    {
        if(trial==null || EventName.SelectedItem is not string name) return;
        try
        {
            var t=trial.Send(name,Argument.Text);
            string result=t.Row==null?"該当する条件なし":DiagramRule.Location(t.Row.Value,false);
            var moves=t.All().Select(a=>new StateMove(DateTimeOffset.Now,a.Before.State,a.After.State,name,a.Row??0,false)).ToArray();
            var move=moves[0];
            snapshot=snapshot with {Current=trial.Current,Machines=trial.Machines,
                Moves=moves.Where(m=>m.From!=m.To).Concat(snapshot.Moves).Take(32).ToArray()};
            from=to=null;
            Query.Clear();
            RenderState();
            if(t.Row!=null && graph.Rules.FirstOrDefault(r=>r.Same(move)) is {} matched)
            {
                Rows.SelectedItem=matched;
                Rows.ScrollIntoView(Rows.SelectedItem);
            }
            if(moves.Any(m=>m.From!=m.To)) SetEvents();
            Status.Text=$"{result}    {name}    {move.Route}    {t.Output}    共通値   {t.Before.Value} → {t.After.Value}"+
                string.Concat(moves.Skip(1).Select(m=>$"    /    {m.Route}   {m.Reference}"));
        }
        catch(FormatException ex){Status.Text=ex.Message;}
    }
    void Restart(object sender,RoutedEventArgs e)
    {
        trial=new(snapshot.Definition);
        snapshot=snapshot with {Current=trial.Current,Machines=trial.Machines,Moves=[]};
        from=to=null;
        Query.Clear();
        SetEvents();
        RenderState();
    }
    void RefreshLive()
    {
        var next=model!.Diagram;
        bool reset=next.Generation!=snapshot.Generation;
        bool changed=reset || next.Moves.FirstOrDefault()!=snapshot.Moves.FirstOrDefault() ||
            next.Current.State!=snapshot.Current.State;
        snapshot=next;
        if(reset)
        {
            SetMachines();
            graph=new(next.Definition);
            Nearby.IsChecked=graph.States.Length>5;
            from=to=null;
            Query.Clear();
        }
        if(changed) RenderState();
        else ShowStatus();
        if(reset) FitMap();
    }
    void ShowStatus()
    {
        if(model!=null) Status.Text="直近の処理    "+snapshot.Last;
        MachineSummary.Text=snapshot.Definition.Configuration.Explicit ?
            string.Join("      /      ",snapshot.Machines.Select(m=>$"{m.Name}    {string.Join(" › ",m.Path)}   ({m.Value})")):"";
        MachineSummary.Visibility=MachineSummary.Text==""?Visibility.Collapsed:Visibility.Visible;
    }
    void RenderState()
    {
        var visible=VisibleMoves;
        var move=visible.FirstOrDefault();
        BookName.Text=model==null?"編集プレビュー":seriesTitle?.Invoke()??System.IO.Path.GetFileName(path!())??"標準動作";
        BookName.ToolTip=BookName.Text;
        var current=scope==null?snapshot.Current.State:snapshot.Machines.First(m=>m.Name==scope).State;
        var config=snapshot.Definition.Configuration;
        var initial=config.Starts.First(s=>scope==null||config.Owner(s.State)==scope);
        Current.Text=(model==null?"仮の状態   ":snapshot.Machines.Length>1 && scope==null?"主マシン   ":"現在状態   ")+current;
        LastMove.Text=move==null?$"{graph.States.Length} 状態    /    {graph.Rules.Length} 条件    /    初期状態   {initial.State}"
            :$"直近の状態変化    {move.Route}      {move.Source}    {move.Reference}";
        LastMove.ToolTip=LastMove.Text;
        Trail.ItemsSource=visible;
        if(follow) from=null;
        Draw();
        FilterRows();
        ShowStatus();
    }
    void FilterRows()
    {
        var text=Query.Text.Trim();
        var rows=graph.Rules.Where(r=>(!follow || snapshot.Machines.Any(m=>m.State==r.From)) &&
            (from==null || r.From==from) && (to==null || r.To==to)
            && $"{r.Reference} {r.From} {r.To} {r.Caption} {r.Output}".Contains(text,StringComparison.OrdinalIgnoreCase)).ToArray();
        string title=follow?"現在状態からの遷移":from==null?"全条件":to==null?from+" からの遷移":from+" → "+to;
        FilterTitle.Text=$"{(follow?"追跡中   ":"")}{title}    /    {rows.Length} 件";
        var previous=Rows.SelectedItem as DiagramRule;
        Rows.ItemsSource=rows;
        var last=VisibleMoves.FirstOrDefault();
        var target=last==null?null:rows.FirstOrDefault(r=>r.Same(last));
        Rows.SelectedItem=target ?? rows.FirstOrDefault(r=>r==previous) ?? rows.FirstOrDefault();
        if(Rows.SelectedItem!=null) Rows.ScrollIntoView(Rows.SelectedItem);
        UpdateEditor();
    }
    void SetFilter(string? a,string? b,bool track=false)
    {
        follow=track;
        from=a;
        to=b;
        Query.Clear();
        FilterRows();
        Draw();
    }
    void Follow(object sender,RoutedEventArgs e)=>SetFilter(null,null,true);
    void All(object sender,RoutedEventArgs e)=>SetFilter(null,null);
    void Search(object sender,TextChangedEventArgs e)=>FilterRows();
    void PickMove(object sender,SelectionChangedEventArgs e)
    {
        if(Trail.SelectedItem is not StateMove move) return;
        SetFilter(move.From,move.To);
        Rows.SelectedItem=graph.Rules.FirstOrDefault(r=>r.Same(move));
        if(Rows.SelectedItem!=null) Rows.ScrollIntoView(Rows.SelectedItem);
    }
    void Selected(object sender,SelectionChangedEventArgs e)=>UpdateEditor();
    void UpdateEditor()
    {
        var rule=Rows.SelectedItem as DiagramRule;
        EditButton.IsEnabled=rule is {Voltage:false,Row:not 0} && (model==null || path!()!=null);
        bool series=seriesTitle?.Invoke()!=null;
        if(model!=null) EditButton.Content=series?"シリーズ原本を参照": "選択行を編集…";
        ToolTipService.SetShowOnDisabled(EditButton,true);
        EditButton.ToolTip=series?"シリーズ原本の Excel で定義行を編集し、本体で再読込してください。":rule?.Voltage==true?"電圧遷移は Excel で編集します。":"状態遷移表の該当行を開きます。";
    }
    void OpenRow(object sender,MouseButtonEventArgs e)
    {
        if(e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(Rows,d) is DataGridRow && EditButton.IsEnabled)
            Edit(sender,e);
    }
    void Edit(object sender,RoutedEventArgs e)
    {
        if(Rows.SelectedItem is not DiagramRule rule || rule.Voltage || rule.Row==0) return;
        if(model==null) { SelectedRow=rule.Row; DialogResult=true; return; }
        if(path!() is not string file) return;
        try
        {
            if(model.Generation!=snapshot.Generation) { RefreshLive(); return; }
            var editor=new TransitionWindow(file,model.NonUartChannels){Owner=this,Opacity=Opacity};
            editor.FocusRule(rule.Row,snapshot.Definition);
            if(editor.ShowDialog()==true && MessageBox.Show(this,"保存した定義を読み込んで ECU を初期化しますか？",
                "保存完了",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            {
                apply!(editor.Destination);
                RefreshLive();
            }
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"状態遷移の編集");}
    }

    static SolidColorBrush ColorOf(string hex)=>new((Color)ColorConverter.ConvertFromString(hex));
    void Draw()
    {
        Map.Children.Clear();
        var ink=ColorOf("#173D59");
        var teal=ColorOf("#087267");
        var orange=ColorOf("#BC4B0A");
        var muted=ColorOf("#54728A");
        var config=snapshot.Definition.Configuration;
        var drawing=Nearby.IsChecked==true?graph.Nearby(snapshot.Machines.Select(m=>m.State)):graph;
        if(model!=null) Legend.Text=$"図 {drawing.States.Length} / {graph.States.Length} 状態　　緑枠は現在状態。状態・矢印を選んで表を絞り込みます。";
        const double pitch=270,card=186;
        double height=config.Explicit?104:80;
        int Lanes(bool forward)=>drawing.Links.Where(l=>l.Forward==forward).Select(l=>l.Lane+1).DefaultIfEmpty().Max();
        double top=14+Lanes(true)*38;
        Map.Height=top+height+14+Lanes(false)*38;
        Map.Width=drawing.States.Length*pitch;
        void Put(UIElement element,double x,double y)
        {
            Canvas.SetLeft(element,x); Canvas.SetTop(element,y); Map.Children.Add(element);
        }
        Border Hit(UIElement content,Brush fill,Brush stroke,double width,double h,Action click,string hint)
        {
            var box=new Border{Width=width,Height=h,CornerRadius=new(9),Background=fill,BorderBrush=stroke,
                BorderThickness=new(1.5),Child=content,Cursor=Cursors.Hand,ToolTip=hint};
            box.MouseLeftButtonUp+=(_,_)=>click();
            return box;
        }
        TextBlock Label(string text,Brush brush,int size)=>new(){Text=text,Foreground=brush,FontSize=size,
            FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Center,
            TextTrimming=TextTrimming.CharacterEllipsis,Margin=new(7,0,7,0)};
        var latest=snapshot.Moves.GroupBy(m=>config.Owner(m.From)).ToDictionary(g=>g.Key,g=>g.First());
        var labels=new List<(Border Label,double X,double Y)>();
        foreach(var link in drawing.Links.OrderBy(l=>l.Lane))
        {
            var recent=latest.GetValueOrDefault(config.Owner(link.Rules[0].From));
            bool hot=recent!=null && link.Rules.Any(r=>r.Same(recent));
            var color=hot?orange:muted;
            int sign=link.Forward?1:-1;
            double offset=40.0/(1+link.Lane*.32);
            double a=(link.Start+.5)*pitch+sign*offset,b=(link.End+.5)*pitch-sign*offset;
            double baseY=top+(link.Forward?0:height);
            double y=baseY-sign*(31+link.Lane*38);
            Put(new Polyline{Stroke=color,StrokeThickness=hot?3:1.6,StrokeLineJoin=PenLineJoin.Round,
                Points=new(){new(a,baseY),new(a,y),new(b,y),new(b,baseY-sign*8)}},0,0);
            Put(new Polygon{Fill=color,Points=new(){new(b,baseY),new(b-6,baseY-sign*11),new(b+6,baseY-sign*11)}},0,0);
            var first=link.Rules[0];
            var caption=hot && recent!=null ? link.Rules.First(r=>r.Same(recent)).Caption : link.Caption;
            var tag=Hit(Label(caption,color,14),hot?ColorOf("#FFF3DE"):ColorOf("#F1F6FA"),color,178,28,
                ()=>SetFilter(first.From,first.To),string.Join("\n",link.Rules.Select(r=>$"{r.Reference}   {r.Caption}   {r.Output}")));
            labels.Add((tag,(a+b)/2-89,y-14));
        }
        foreach(var label in labels) Put(label.Label,label.X,label.Y);
        for(int i=0;i<drawing.States.Length;i++)
        {
            string state=drawing.States[i];
            bool current=snapshot.Machines.Any(m=>m.State==state);
            bool selected=from==state;
            bool isolated=graph.Unreachable.Contains(state);
            var color=current?teal:isolated?orange:ink;
            int loops=graph.Loops.GetValueOrDefault(state);
            var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var notes=new List<string>();
            if(config.Starts.Any(s=>s.State==state)) notes.Add("初期");
            if(current) notes.Add(model==null?"仮の状態":"現在");
            if(isolated) notes.Add("初期から経路なし");
            if(notes.Count==0) notes.Add("状態");
            var statePath=string.Join(" › ",new[]{config.Owner(state)}.Concat(config.Path(state).SkipLast(1)));
            if(config.Explicit) stack.Children.Add(Label(statePath,muted,13));
            stack.Children.Add(Label(string.Join(" ・ ",notes),color,12));
            stack.Children.Add(Label(state,color,19));
            stack.Children.Add(Label($"自己遷移   {loops} 件",color,12));
            var node=Hit(stack,current?ColorOf("#D9F8EF"):selected?ColorOf("#E1EFFF"):Brushes.White,
                selected && !current?ColorOf("#245ABC"):color,card,height,()=>SetFilter(state,null),statePath+" › "+state+" の遷移条件を表示");
            if(current || selected) node.BorderThickness=new(3);
            Put(node,(i+.5)*pitch-card/2,top);
            if(current && state==(scope==null?snapshot.Current.State:snapshot.Machines.First(m=>m.Name==scope).State)
                && (follow || Nearby.IsChecked==true))
            {
                double center=(i+0.5)*pitch;
                Dispatcher.InvokeAsync(()=>{
                    if(!node.IsLoaded || !Map.Children.Contains(node))return;
                    if(Nearby.IsChecked==true)
                    {
                        Viewport.ScrollToHorizontalOffset(Math.Max(0,center*Zoom.Value-Viewport.ViewportWidth/2));
                        Viewport.ScrollToVerticalOffset(Math.Max(0,(top+height/2)*Zoom.Value-Viewport.ViewportHeight/2));
                    }
                    else if(follow) node.BringIntoView();
                },DispatcherPriority.ContextIdle);
            }
        }
        if(model==null) Status.Text=graph.Unreachable.Count==0?"編集中の状態遷移と電圧遷移を表示しています。保存時に製品定義全体を検証します。":
            "初期状態から図上の経路がない状態   "+string.Join("、",graph.Unreachable);
    }
}
