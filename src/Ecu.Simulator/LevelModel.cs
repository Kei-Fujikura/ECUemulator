using Ecu.StateMachine;
using LevelExample;
using Ecu.Uart;

namespace Ecu.Simulator;

internal sealed class LevelModel
{
    static Definition Standard() => new(new("Ready", 20), [
        new("Ready", "Read", null, null, "Ready", Update.Keep, Output.Reply),
        new("Ready", "Write", 0, 100, "Ready", Update.Input, Output.Reply)
    ]);

    readonly object gate = new();
    readonly Queue<StateMove> changes=new();
    public DiagramSnapshot Diagram
    {
        get { lock(gate) return new(active,Generation,machine.Current,last,changes.Reverse().ToArray()){Machines=machine.Status}; }
    }
    void Remember(string from,string to,string source,int row,bool voltage=false)
    {
        if(from==to) return;
        if(changes.Count==32) changes.Dequeue();
        changes.Enqueue(new(DateTimeOffset.Now,from,to,source,row,voltage));
    }
    void RecordVoltage(VoltageChange change)
    {
        foreach(var hop in change.Hops) Remember(hop.From,hop.To,change.Cause,hop.Row,true);
    }
    public event Action<UartNotice>? Published;
    public event Action<CanNotice>? CanPublished;
    public CanNotice? LatestCan {get; private set;}
    void OnCommit(string trigger,Transition change)
    {
        if(CanRules==null) return;
        foreach(var p in CanRules.Pushes)
            if(p.State==(change.RuleState??change.Before.State) && p.Event==trigger)
            {
                LatestCan=new(p.Channel,p.Id,trigger,p.Data.Render(change.After.Value));
                CanPublished?.Invoke(LatestCan);
            }
    }
    void Publish(UartNotice notice) => Published?.Invoke(notice);
    public ExcelProduct? Product { get; private set; }
    public string[] NonUartChannels { get; set; } = [];
    public string[]? ClassicChannels { get; set; }
    public CanTable? CanRules { get; private set; }
    public object[] Variables
    {
        get { lock (gate) return Product?.Variables.Select(v=>(object)new {
            v.Name, type=v.Type.ToString(),v.Value,v.Unit,access=v.Access.ToString()
        }).ToArray() ?? []; }
    }
    public string VariableSummary
    {
        get { lock (gate) return Product==null ? "" : string.Join("     ",Product.Variables.Select(v=>$"{v.Name}   {v.Value}{v.Unit}")); }
    }
    public ExcelProduct.TimerInfo[] Timers
    {
        get { lock(gate) return Product?.Timers(Environment.TickCount64) ?? []; }
    }
    public string? Issue { get { lock(gate) return Product?.LastIssue; } }
    public object ActionStatus
    {
        get
        {
            lock(gate) return new {rows=Product?.ActionRows??[],issue=Product?.LastIssue,
                events=Product?.Deliveries.Select(d=>new {d.Machine,d.Event,d.ActionRow,
                    from=d.Change.Before.State,to=d.Change.After.State,row=d.Change.Row}).ToArray()??[]};
        }
    }
    void RecordDeliveries()
    {
        if(Product==null) return;
        foreach(var d in Product.Deliveries)
        {
            var change=d.Change;
            string source=$"Emit {d.Machine} {d.Event}   アクション!{d.ActionRow}";
            Remember(change.Before.State,change.After.State,source,change.Row??0);
            last+=$"    /    {source}   {change.Before.State} → {change.After.State}";
            if(change.Before.State!=change.After.State) reason=$"{source}   {change.Before.State} → {change.After.State}";
        }
    }
    public void Tick()=>TickAt(Environment.TickCount64);
    internal void TickAt(long now)
    {
        lock(gate) Product?.Advance(machine,now,(name,t)=>Trace("Timer "+name,t));
    }
    public object Sync => gate;
    public int Generation { get; private set; }
    Definition active = Standard();
    Machine machine = new(Standard());
    string last = "通信イベントなし";
    string reason = "標準動作の初期状態";
    public (Snapshot State, string Last, string Reason) View
    {
        get { lock (gate) return (machine.Current, last, reason); }
    }
    public PortReading[] Ports { get { lock (gate) return machine.Inputs; } }
    public MachineStatus[] Machines { get { lock(gate) return machine.Status; } }
    public bool Structured { get { lock(gate) return active.Configuration.Explicit; } }
    public string[] States { get { lock (gate) return active.Configuration.Leaves.ToArray(); } }

    static string Describe(VoltageChange change) => change.Rows.Count == 0 ? change.Cause :
        $"{string.Join(" / ",change.Hops.Select(h=>$"{h.From} → {h.To}"))}    {change.Cause}    電圧遷移 {string.Join("・", change.Rows)} 行目";

    public void Voltage(string name, decimal volts)
    {
        lock (gate)
        {
            Tick();
            var step = Product?.ApplyVoltage(machine,name,volts,Environment.TickCount64)??machine.SetVoltage(name,volts);
            RecordVoltage(step);
            Product?.SyncState(machine,Environment.TickCount64);
            if (step.Rows.Count != 0) reason = Describe(step);
            if(Product?.Deliveries.Count>0) {last=Describe(step); RecordDeliveries();}
        }
    }

    public void Reset()
    {
        lock (gate)
        {
            machine = new(active);
            changes.Clear();
            RecordVoltage(machine.InitialChange);
            Product?.Initialize(machine,Environment.TickCount64);
            LatestCan=null;
            Product?.SyncState(machine,Environment.TickCount64);
            Generation++;
            reason = Describe(machine.InitialChange);
            last = "通信イベントなし";
            RecordDeliveries();
        }
    }

    public void Load(string? path)
    {
        ExcelProduct? next=null;
        ExcelTable.Sheet? canSheet=null,canPush=null;
        var definition = path == null ? Standard() : ExcelProduct.Load(path,out next,(names,read)=>{
            if(names.Any(VariantBook.IsManagementSheet))
                throw new FormatException("シリーズ原本です。「品番・動作」から品番を選択してください。");
            if(names.Contains("CAN通信"))
                canSheet=read("CAN通信",["チャンネル","受信ID","要求","イベント","送信ID","正常応答","拒否応答"]);
            if(names.Contains("CAN自発送信"))
                canPush=read("CAN自発送信",["現在状態","イベント","チャンネル","送信ID","送信本文"]);
        });
        if(canPush!=null && canSheet==null) throw new FormatException("CAN自発送信には CAN通信 シートが必要です。");
        var can=canSheet==null?null:new CanTable(canSheet,definition,next,canPush);
        can?.ValidateChannels(ClassicChannels);
        if (next!=null && next.Profiles.Keys.Intersect(NonUartChannels).Any())
            throw new FormatException("UART設定 の名前が CAN または SOME/IP と重複しています。");
        if (definition.Configuration.Starts.Any(s=>s.Value is <0 or >100)) throw new FormatException("各マシンの初期値は 0～100 です。");
        foreach (var r in definition.Rules)
        {
            bool valid = r.Event switch
            {
                "Read" => r.Min == null,
                "Write" => r.Min >= 0 && r.Max <= 100,
                _ => r.Update == Update.Keep || r.Min >= 0 && r.Max <= 100
            };
            if (!valid) throw new FormatException($"{r.Row} 行目を確認してください。Read は範囲なし、Write と Input は 0～100 の範囲です。");
        }
        if (next == null && can==null && !definition.Configuration.Explicit)
        foreach (var state in definition.Rules.Select(r => r.From).Distinct())
        {
            if (definition.Find(state, "Read") == null) throw new FormatException($"{state} に Read がありません。");
            for (int i = 0; i <= 100; i++)
                if (definition.Find(state, "Write", i) == null)
                    throw new FormatException($"{state} で Write {i} を処理する行がありません。");
        }
        var candidate=new Machine(definition);
        next?.Initialize(candidate,Environment.TickCount64);
        lock (gate)
        {
            machine = candidate;
            active = definition;
            changes.Clear();
            RecordVoltage(machine.InitialChange);
            if (Product!=null) Product.Published-=Publish;
            if (Product!=null) Product.Committed-=OnCommit;
            LatestCan=null;
            Product=next;
            CanRules=can;
            if (Product!=null) Product.Published+=Publish;
            if (Product!=null) Product.Committed+=OnCommit;
            Product?.SyncState(machine,Environment.TickCount64);
            Generation++;
            last = "通信イベントなし";
            reason = definition.Ports.Count > 0 ? Describe(machine.InitialChange) : "表の初期状態";
            RecordDeliveries();
        }
    }

    Transition Trace(string source, Transition t)
    {
        foreach(var item in t.All()) Remember(item.Before.State,item.After.State,source,item.Row??0);
        Product?.SyncState(machine,Environment.TickCount64);
        last = $"{source}   {t.Before.State} → {t.After.State}    {t.Output}" +
            (t.Row > 0 ? $"   Excel {t.Row} 行目" : "");
        if (t.Before.State != t.After.State) reason = last;
        foreach(var step in t.Others)
        {
            last+=$"   /   {step.Before.State} → {step.After.State}   {step.Output}   Excel {step.Row} 行目";
            if(step.Before.State!=step.After.State) reason=last;
        }
        RecordDeliveries();
        return t;
    }

    public Transition VirtualUart(string channel,string trigger,int? input,FieldValues? fields=null)
    {
        lock (gate)
        {
            Tick();
            return Trace(channel+" "+trigger,Product==null ? machine.Apply(trigger,input) :
            Product.Apply(machine,channel,trigger,input,fields:fields));
        }
    }

    public Transition Uart(string trigger, int? input)
    {
        lock (gate) return Trace("UART " + trigger, Product?.ApplyEvent(machine,trigger,input,null)??machine.Apply(trigger,input));
    }

    public Transition SomeIp(int? input)
    {
        lock (gate) return Trace("SOME/IP", Product?.ApplyEvent(machine,input==null?"Read":"Write",input,null)??machine.Apply(input == null ? "Read" : "Write", input));
    }

    public (uint Id,byte[] Data)? Can(string channel,uint id,byte[] payload,bool fd=false)
    {
        lock(gate)
        {
            if(id>0x7ff || payload.Length>(fd?64:8)) throw new FormatException("CAN ID またはデータ長が範囲外です。");
            if(CanRules==null)
                return VirtualCan.Encode(Trace($"模擬 CAN {id:X3}", VirtualCan.Receive(
                    (trigger,n)=>Product?.ApplyEvent(machine,trigger,n,null)??machine.Apply(trigger,n),id,payload)));
            var rule=CanRules.Entries.FirstOrDefault(e=>!fd && e.Channel==channel && e.Id==id && e.Request.Matches(payload));
            if(rule==null)
            {
                last=$"{channel}   0x{id:X3}   該当する CAN通信 の要求なし";
                return null;
            }
            Tick();
            int? value=rule.Request.Index<0?null:payload[rule.Request.Index];
            var t=Trace($"{rule.Label}   CAN通信!{rule.Row}",Product==null ? machine.Apply(rule.Event,value) :
                Product.ApplyEvent(machine,rule.Event,value,rule.Request.Decode(payload)));
            last+=$"    RX {Convert.ToHexString(payload)}";
            if(t.Output==Output.Silent) return null;
            var response=t.Output==Output.Reply?rule.Reply:rule.Reject;
            var data=response.Render(t.After.Value);
            last+=$"    TX 0x{rule.ResponseId:X3} {Convert.ToHexString(data)}";
            return (rule.ResponseId,data);
        }
    }
}










