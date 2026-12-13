using System.Globalization;
using Ecu.StateMachine;
using Sheet = Ecu.StateMachine.ExcelTable.Sheet;

namespace Ecu.Uart;

public sealed partial class ExcelProduct
{
    enum Op { Require, Set, Add, Emit }
    enum Cycle { OneShot, Periodic }
    record Step(int Row,Formula.Evaluate? When,Op Operation,Variable? Target,Formula.Evaluate? Value,string? Destination=null,string? Event=null);
    record Alarm(string State,string Name,int Delay,Cycle Mode,string Event,string? Restart);
    public record TimerInfo(string Name,string Event,long RemainingMs,string Mode);
    readonly Dictionary<(string State,string Event),List<Step>> steps=new();
    readonly List<Alarm> alarms=[];
    readonly Dictionary<Alarm,long> due=new();
    HashSet<string> activeStates=new();
    public string? LastIssue { get; private set; }

    void ReadBehavior(Sheet? actionsSheet,Sheet? timerSheet)
    {
        var names=variables.Values.Where(v=>v.Numeric).Select(v=>v.Name).ToHashSet();
        var states=ruleset.Configuration.Leaves.SelectMany(ruleset.Configuration.Ancestors).ToHashSet();
        foreach(var state in states) names.Add("State."+state);
        foreach (var port in ruleset.Ports)
        {
            names.Add(port.Name+".On");
            names.Add(port.Name+".Voltage");
        }
        if (actionsSheet is { } a)
        foreach (int n in a.Rows)
        {
            string state=a.Get($"A{n}"),trigger=a.Get($"B{n}");
            var matches=ruleset.Rules.Where(r=>r.From==state && r.Event==trigger).ToArray();
            bool lifecycle=trigger is "@Entry" or "@Exit";
            if(lifecycle && (!states.Contains(state) || matches.Length!=0))
                throw new FormatException($"アクション!A{n}:B{n} 状態名または予約イベント名を確認してください。");
            if (!lifecycle && (matches.Length==0 || matches.All(r=>r.Output!=Output.Reply)))
                throw new FormatException($"アクション!A{n}:B{n} に対応する Reply 行がありません。");
            var allowed=new HashSet<string>(names);
            if (!lifecycle && matches.All(r=>r.Min!=null)) allowed.Add("Rx.Value");
            Formula.Evaluate? Read(string key)
            {
                if (!a.Cells.TryGetValue(key,out var expr)) return null;
                try { return Formula.Compile(expr,allowed); }
                catch(FormatException ex) { throw new FormatException($"アクション!{key} {ex.Message}",ex); }
            }
            var condition=Read($"C{n}");
            var op=a.Choice<Op>($"D{n}");
            string target=Cell(a,$"E{n}");
            var key=(state,trigger);
            if (!steps.TryGetValue(key,out var group)) steps.Add(key,group=[]);
            if(op==Op.Emit)
            {
                var evt=a.Get($"F{n}");
                if(!ruleset.Rules.Any(r=>ruleset.Configuration.Owner(r.From)==target &&
                    r.Event==evt && r.Min==null && r.Output==Output.Reply))
                    throw new FormatException($"アクション!E{n}:F{n} 宛先に引数なしの Reply イベントが必要です。");
                group.Add(new(n,condition,op,null,null,target,evt));
                continue;
            }
            variables.TryGetValue(target,out var variable);
            var expr=Read($"F{n}");
            if (op==Op.Require ? condition==null || target!="" || expr!=null :
                variable is not { Access:Access.RAM, Numeric:true } || expr==null)
                throw new FormatException($"アクション!C{n}:F{n} Require は条件のみ、Set と Add は RAM 変数と式が必要です。");
            group.Add(new(n,condition,op,variable,expr));
        }
        if (timerSheet is { } t)
        foreach (int n in t.Rows)
        {
            var alarm=new Alarm(t.Get($"A{n}"),t.Get($"B{n}"),t.Number($"C{n}"),t.Choice<Cycle>($"D{n}"),
                t.Get($"E{n}"),t.Cells.GetValueOrDefault($"F{n}"));
            if (!Identifier(alarm.Name) || alarms.Any(x=>x.Name==alarm.Name) || alarm.Delay is < 10 or > 86400000)
                throw new FormatException($"タイマー!B{n}:C{n} 名前の重複・形式または時間が不正です。");
            if (ruleset.Find(alarm.State,alarm.Event)?.Output!=Output.Reply ||
                actions.Keys.Any(k=>k.Event==alarm.Event))
                throw new FormatException($"タイマー!E{n} 満了イベントは引数なしの Reply 行を定義し、UART と別名にしてください。");
            if (alarm.Restart!=null && (!actions.Keys.Any(k=>k.Event==alarm.Restart) ||
                !ruleset.Rules.Any(r=>r.From==alarm.State && r.Event==alarm.Restart && r.Output==Output.Reply)))
                throw new FormatException($"タイマー!F{n} 再始動する UART イベントを確認してください。");
            alarms.Add(alarm);
        }
    }

    public void SyncState(Machine machine,long now)
    {
        if(alarms.Count==0) return;
        var next=machine.Status.SelectMany(s=>s.Path).ToHashSet();
        if(next.SetEquals(activeStates)) return;
        foreach(var alarm in alarms)
        {
            if(!next.Contains(alarm.State)) due.Remove(alarm);
            else if(!activeStates.Contains(alarm.State)) due[alarm]=now+alarm.Delay;
        }
        activeStates=next;
    }

    public TimerInfo[] Timers(long now) => due.Select(k=>new TimerInfo(k.Key.Name,k.Key.Event,
        Math.Max(0,k.Value-now),k.Key.Mode.ToString())).ToArray();

    // The owner serializes clock pulses, voltage changes and message handling.
    public void Advance(Machine machine,long now,Action<string,Transition>? trace=null)
    {
        SyncState(machine,now);
        while (due.Count!=0)
        {
            var (alarm,deadline)=due.MinBy(k=>k.Value);
            if (deadline>now) return;
            if (alarm.Mode==Cycle.OneShot) due.Remove(alarm);
            else due[alarm]=deadline+((now-deadline)/alarm.Delay+1)*alarm.Delay;
            var transition=Execute(machine,alarm.Event,null,null,null);
            Publish(alarm.Event,transition);
            PublishDeliveries();
            trace?.Invoke(alarm.Name,transition);
            SyncState(machine,now);
        }
    }

}

