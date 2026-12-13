using Ecu.StateMachine;
using System.Globalization;
using System.Text.RegularExpressions;
using Sheet = Ecu.StateMachine.ExcelTable.Sheet;

namespace Ecu.Uart;

/// <summary>A workbook instance belongs to one ECU. The caller serializes access with other bus adapters.</summary>
public sealed partial class ExcelProduct
{
    public enum Kind { UInt8, Bool, String, Bytes, UInt16, Int16, UInt32, Int32, Float32 }
    public enum Access { RAM, ROM }
    public enum Operation { Keep, Input, Set }
    public record Variable(string Name, Kind Type, string Initial, double? Min, double? Max, Access Access, string Unit)
    {
        public string Value { get; internal set; } = Initial;
        public bool Numeric => Type is not (Kind.String or Kind.Bytes);
        public bool Scalar => Type is Kind.UInt8 or Kind.Bool;
        public bool Allows(int n) => Numeric && n >= Min && n <= Max;
        public bool Accepts(string text) => Numeric &&
            double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out double n) &&
            double.IsFinite(n) && n>=Min && n<=Max &&
            (Type==Kind.Float32 || Math.Truncate(n)==n);
    }

    readonly Definition ruleset;
    readonly Dictionary<string,Variable> variables = new();
    readonly Dictionary<string,Profile> profiles = new();
    readonly Dictionary<(string Channel,string Event),(Variable? Target,Operation Op,int? Constant)> actions = new();
    public IReadOnlyDictionary<string,Profile> Profiles => profiles;
    public IReadOnlyCollection<Variable> Variables => variables.Values;
    public IReadOnlyDictionary<string,BinaryLayout> Layouts {get;}
    public event Action<string,Transition>? Committed;
    public void Reset()
    {
        due.Clear();
        activeStates.Clear();
        ClearChain();
        foreach (var v in variables.Values) v.Value=v.Initial;
    }

    public static Definition Load(string path,out ExcelProduct? product,
        Action<string[],Func<string,string[],Sheet>>? readExtra=null)
    {
        Sheet? vars=null, channels=null, commands=null, actionsSheet=null, timerSheet=null,wire=null,push=null,layout=null;
        var definition=ExcelTable.Load(path,(names,read)=>{
            readExtra?.Invoke(names,read);
            if (!names.Any(n=>n is "内部変数" or "UART設定" or "UART通信" or "アクション" or "タイマー" or "フレーム拡張" or "自発送信" or "データ構造")) return;
            if (names.Contains("アクション")) actionsSheet=read("アクション",["現在状態","イベント","条件式","操作","変数","式"]);
            if (names.Contains("タイマー")) timerSheet=read("タイマー",["現在状態","タイマー名","時間ms","種類","満了イベント","再始動イベント"]);
            if (names.Contains("フレーム拡張")) wire=read("フレーム拡張",["チャンネル","長さ欄","検査値","応答遅延ms"]);
            if (names.Contains("自発送信")) push=read("自発送信",["現在状態","イベント","チャンネル","対象変数","送信本文"]);
            if(names.Contains("データ構造")) layout=read("データ構造",["構造名","変数名","バイト順","長さ方式","最大バイト","位置","ビット"]);
            vars=!names.Contains("内部変数") && names.Contains("状態構成") && !names.Contains("UART通信")
                ?new Sheet("内部変数",new(),new())
                :read("内部変数",["変数名","型","初期値","最小","最大","属性","単位"]);
            if((names.Contains("CAN通信") || names.Contains("状態構成")) && !names.Contains("UART設定") && !names.Contains("UART通信") && wire==null && push==null) return;
            channels=read("UART設定",["チャンネル","文字コード","受信ヘッダ","受信終端","本文長","送信ヘッダ","送信終端","間隔ms"]);
            commands=read("UART通信",["チャンネル","要求","イベント","対象変数","操作","定数","正常応答","拒否応答"]);
        });
        product=vars==null ? null : new ExcelProduct(definition,vars,channels,commands,wire,layout);
        product?.ReadBehavior(actionsSheet,timerSheet);
        product?.LoadPublications(push);
        return definition;
    }

    string Resolve(string name) => variables.TryGetValue(name,out var v) ? v.Value :
        throw new FormatException($"未定義の変数 {name}");
    static string Cell(Sheet s,string key) => s.Cells.GetValueOrDefault(key,"");
    static bool Identifier(string name) => Regex.IsMatch(name,@"^[A-Za-z_][A-Za-z0-9_]{0,63}$");

    ExcelProduct(Definition definition,Sheet vars,Sheet? channels,Sheet? commands,Sheet? wire,Sheet? layout)
    {
        ruleset=definition;
        foreach (int n in vars.Rows)
        {
            var name=vars.Get($"A{n}");
            var kind=vars.Choice<Kind>($"B{n}");
            var initial=Cell(vars,$"C{n}");
            (double low,double high)=kind switch
            {
                Kind.Bool=>(0,1), Kind.Int16=>(short.MinValue,short.MaxValue),
                Kind.UInt16=>(0,ushort.MaxValue), Kind.UInt32=>(0,uint.MaxValue),
                Kind.Int32=>(int.MinValue,int.MaxValue), Kind.Float32=>(-3.4028235e38,3.4028235e38),
                _=>(0,255)
            };
            bool numeric=kind is not (Kind.String or Kind.Bytes);
            double? Bound(string col,double fallback)
            {
                if (!vars.Cells.TryGetValue(col+n,out var raw)) return numeric?fallback:null;
                if (!numeric || !double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out var d) ||
                    !double.IsFinite(d) || d<low || d>high || kind!=Kind.Float32 && d!=Math.Truncate(d))
                    throw new FormatException($"内部変数!{col}{n} 型の範囲外です。");
                return d;
            }
            var min=Bound("D",low);
            var max=Bound("E",high);
            if (kind==Kind.Bytes)
            {
                try { initial=Convert.ToHexString(Profile.Bytes(initial)); }
                catch(FormatException e) { throw new FormatException($"内部変数!C{n} HEX が不正です。",e); }
            }
            if(numeric && double.TryParse(initial,NumberStyles.Float,CultureInfo.InvariantCulture,out var num))
                initial=kind==Kind.Float32 ? ((float)num).ToString("R",CultureInfo.InvariantCulture)
                    : num.ToString("R",CultureInfo.InvariantCulture);
            var v=new Variable(name,kind,initial,min,max,vars.Choice<Access>($"F{n}"),Cell(vars,$"G{n}"));
            if (!Identifier(name) || name is "state" or "value" || !variables.TryAdd(name,v))
                throw new FormatException($"内部変数!A{n} 変数名が不正、予約済み、または重複しています。");
            if (numeric && !v.Accepts(initial))
                throw new FormatException($"内部変数!C{n} 初期値または上下限が不正です。");
        }
        Layouts=BinaryLayout.Read(layout,variables);
        if(channels==null || commands==null) return;
        var options=LoadWires(wire,channels);
        if (channels.Rows.Count==0) throw new FormatException("UART設定 に行がありません。");
        foreach (int i in channels.Rows)
        {
            var name=channels.Get($"A{i}");
            if (!Identifier(name) || profiles.ContainsKey(name)) throw new FormatException($"UART設定!A{i} 名前が不正または重複しています。");
            var framing=options.GetValueOrDefault(name);
            Settings Config(Command[] rules)=>new(name,9600,rules,Encoding:channels.Get($"B{i}"),
                RxHeaderHex:Cell(channels,$"C{i}"), RxTerminatorHex:Cell(channels,$"D{i}"),
                RxBodyBytes:channels.OptionalInt($"E{i}"), TxHeaderHex:Cell(channels,$"F{i}"),
                TxTerminatorHex:Cell(channels,$"G{i}"), InterByteTimeoutMs:channels.OptionalInt($"H{i}")??500);
            List<Command> rules=[];
            foreach (int n in commands.Rows.Where(n=>commands.Get($"A{n}")==name))
            {
                var trigger=commands.Get($"C{n}");
                string target=Cell(commands,$"D{n}");
                var op=commands.Choice<Operation>($"E{n}");
                var constant=commands.OptionalInt($"F{n}");
                var request=commands.Get($"B{n}");
                bool capture=request.Contains("{value}");
                var argRules=definition.Rules.Where(r=>r.Event==trigger).ToArray();
                if (capture && argRules.Any(r=>r.Min<0 || r.Max>(request.StartsWith("hex:") ? 255 : 999)))
                    throw new FormatException($"UART通信!B{n} 条件範囲が要求形式に収まりません。");
                if (argRules.Length==0 || argRules.Any(r=>(r.Min!=null)!=capture))
                    throw new FormatException($"UART通信!C{n} イベントが未定義、または入力の有無が状態遷移と一致しません。");
                variables.TryGetValue(target,out var variable);
                if (target!="" && variable==null || op!=Operation.Keep && variable is not {Scalar:true} || request.StartsWith("struct:",StringComparison.Ordinal) && (op!=Operation.Keep || target!="") || op!=Operation.Keep && variable is not { Access:Access.RAM }
                    || op==Operation.Input && !capture || (op==Operation.Set)!=(constant!=null)
                    || constant is int number && variable?.Allows(number)!=true)
                    throw new FormatException($"UART通信!D{n}:F{n} 操作、変数名、書込権限、定数の範囲を確認してください。");
                var action=(variable,op,constant);
                if (!actions.TryAdd((name,trigger),action) && actions[(name,trigger)]!=action)
                    throw new FormatException($"UART通信!C{n} 同じイベントの変数操作が異なります。");
                rules.Add(new Command(request,trigger,commands.Get($"G{n}"),commands.Cells.GetValueOrDefault($"H{n}")));
                try { _=new Profile(Config([rules[^1]]),Resolve,framing,Layouts); }
                catch (Exception e) when (e is FormatException or ArgumentException)
                { throw new FormatException($"UART設定!{i} / UART通信!{n} {e.Message}",e); }
            }
            if (rules.Count==0) throw new FormatException($"UART設定!A{i} に対する要求がありません。");
            try { profiles.Add(name,new Profile(Config(rules.ToArray()),Resolve,framing,Layouts)); }
            catch (FormatException ex) { throw new FormatException($"UART通信 {name} {ex.Message}",ex); }
        }
        foreach (int n in commands.Rows)
            if (!profiles.ContainsKey(commands.Get($"A{n}"))) throw new FormatException($"UART通信!A{n} 未定義のチャンネルです。");
    }

    public Transition Apply(Machine machine,string channel,string trigger,int? input,long? at=null,FieldValues? fields=null)
    {
        var (v,op,constant)=actions[(channel,trigger)];
        long now=at??Environment.TickCount64;
        SyncState(machine,now);
        LastIssue=null;
        int? update=op switch { Operation.Input=>input, Operation.Set=>constant, _=>null };
        var t=Execute(machine,trigger,input,v,update,fields);
        SyncState(machine,now);
        if (t.Output==Output.Reply)
            foreach (var alarm in alarms.Where(a=>activeStates.Contains(a.State) && a.Restart==trigger))
                due[alarm]=now+alarm.Delay;
        Publish(trigger,t);
        PublishDeliveries();
        // The selected byte is projected only for formatting the UART response.
        if (v is {Scalar:true})
            t=t with { After=t.After with {Value=int.Parse(v.Value,CultureInfo.InvariantCulture)} };
        return t;
    }

    public Transition ApplyEvent(Machine machine,string trigger,int? input,FieldValues? fields)
    {
        LastIssue=null;
        var t=Execute(machine,trigger,input,null,null,fields);
        SyncState(machine,Environment.TickCount64);
        Publish(trigger,t);
        PublishDeliveries();
        return t;
    }
}







