using Ecu.StateMachine;
using Ecu.Uart;
using UartHost481;
using System.IO;

namespace Ecu.Simulator;

internal sealed class WorkbookReview
{
    public bool HasUart { get; }
    public List<string> Issues { get; } = [];
    public List<string> Hints { get; } = [];
    public List<string> Preview { get; } = [];

    public WorkbookReview(string path, string[] reserved)
    {
        try
        {
            var stamp=File.GetLastWriteTimeUtc(path);
            CheckReferences(path);
            var requests=ExcelRequest.Inspect(path,Issues);
            var model=new LevelModel { NonUartChannels=reserved };
            model.Load(path);
            if (File.GetLastWriteTimeUtc(path)!=stamp) throw new IOException("保存中です。完了後に再確認してください。");
            Hints.Add($"初期状態   {model.View.State.State}     状態数   {model.States.Length}");
            if(model.Structured)
                foreach(var m in model.Machines) Hints.Add($"{m.Name}    {string.Join(" › ",m.Path)}   初期値 {m.Value}");
            if(model.CanRules is {} can)
                foreach(var e in can.Entries)
                    Preview.Add($"{e.Label}    →   0x{e.ResponseId:X3}    CAN通信!{e.Row}");
            if (model.Product is not {} product) return;
            HasUart=product.Profiles.Count>0;
            if(model.CanRules is {} table)
                foreach(var p in table.Pushes) Preview.Add($"{p.Event}   →   {p.Channel}   0x{p.Id:X3}   CAN自発送信!{p.Row}");
            if(!HasUart) return;
            Hints.Add("変数   "+string.Join("、",product.Variables.Select(v=>$"{v.Name} ({v.Type})")));
            foreach(var pair in product.Profiles)
            {
                Hints.Add(pair.Key+"   "+string.Join("  /  ",pair.Value.Commands));
            }
            if(requests.Count==0)
            {
                Preview.Add("ホスト通信 の定義がないため、ECU の要求例を表示します。{value} には 1 を使用します。");
                foreach(var (name,p) in product.Profiles)
                {
                    var commands=p.Commands;
                    for(int i=0;i<commands.Count;i++)
                    {
                        try { Preview.Add($"{name}   {commands[i]}    {Convert.ToHexString(p.Example(i,1))}"); }
                        catch(Exception e) { Preview.Add($"{name}   {commands[i]}    例の生成不可   {e.Message}"); }
                    }
                }
                return;
            }
            // Each trial owns its initial state; no network traffic or live ECU mutation.
            foreach(var req in requests)
            {
                try
                {
                    model.Reset();
                    var p=product.Profiles[req.Channel];
                    string? matched=null;
                    var rx=new Receiver(p,(trigger,n)=>model.VirtualUart(req.Channel,matched=trigger,n),
                        (trigger,f)=>model.VirtualUart(req.Channel,matched=trigger,null,f));
                    var frames=rx.Feed(req.Data,Environment.TickCount64);
                    if(rx.Pending || frames.Count!=1 || matched!=req.Event)
                    {
                        Issues.Add($"{req.Name}   要求が指定イベントと一致しません。終端・本文長・UART通信を確認してください。");
                        continue;
                    }
                    var frame=frames[0];
                    string reply=frame.Response==null?"無応答":req.Decode(frame.Response);
                    Preview.Add($"{req.Name}   /   {req.Channel}   /   {req.TimeoutMs} ms\n送信   {Convert.ToHexString(req.Data)}\n受信   {reply}    {frame.Detail}\n");
                }
                catch(Exception e) { Issues.Add($"{req.Name}   {e.Message}"); }
            }
        }
        catch(Exception e) { if(!Issues.Contains(e.Message)) Issues.Add(e.Message); }
    }

    void CheckReferences(string path)
    {
        ExcelTable.Load(path,(names,read)=>{
            if(!names.Contains("UART通信")) return;
            var ports=read("UART設定",["チャンネル"]);
            var vars=read("内部変数",["変数名","型"]);
            var rules=read("状態遷移",["現在状態","イベント"]);
            var uart=read("UART通信",["チャンネル","要求","イベント","対象変数","操作"]);
            HashSet<string> Keys(ExcelTable.Sheet sheet,string column) =>
                sheet.Rows.Select(n=>sheet.Cells.GetValueOrDefault(column+n,"")).Where(v=>v!="").ToHashSet();
            var channels=Keys(ports,"A");
            var variables=Keys(vars,"A");
            var events=Keys(rules,"B");
            Hints.Add("チャンネル   "+string.Join("、",channels));
            Hints.Add("イベント   "+string.Join("、",events));
            void Check(ExcelTable.Sheet sheet,string cell,IEnumerable<string> options,bool optional=false)
            {
                var value=sheet.Cells.GetValueOrDefault(cell,"");
                if ((optional && value=="") || options.Contains(value)) return;
                Issues.Add($"{sheet.Name}!{cell}   「{value}」を確認してください。候補   {string.Join(" / ",options.Take(15))}");
            }
            foreach(int n in vars.Rows) Check(vars,"B"+n,Enum.GetNames<ExcelProduct.Kind>());
            foreach(int n in uart.Rows)
            {
                Check(uart,"A"+n,channels);
                Check(uart,"C"+n,events);
                Check(uart,"D"+n,variables,true);
                Check(uart,"E"+n,Enum.GetNames<ExcelProduct.Operation>());
            }
            if(names.Contains("データ構造"))
            {
                var layout=read("データ構造",["構造名","変数名","バイト順","長さ方式"]);
                foreach(int n in layout.Rows)
                {
                    Check(layout,"B"+n,variables);
                    Check(layout,"C"+n,["BE","LE"]);
                    Check(layout,"D"+n,["Fixed","U8","U16"]);
                }
            }
        });
    }
}




