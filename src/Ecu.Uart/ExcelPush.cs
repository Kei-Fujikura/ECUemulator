using System.Globalization;
using Ecu.StateMachine;
using Sheet = Ecu.StateMachine.ExcelTable.Sheet;

namespace Ecu.Uart;

public sealed record UartNotice(string Channel,string Event,byte[] Data);

public sealed partial class ExcelProduct
{
    record Publication(string Channel,Variable? Source,Func<int,string,byte[]> Render);
    readonly Dictionary<(string State,string Event),List<Publication>> publications=new();
    public event Action<UartNotice>? Published;

    static Dictionary<string,UartWire> LoadWires(Sheet? wire,Sheet channels)
    {
        Dictionary<string,UartWire> result=new();
        if (wire!=null)
        foreach (int n in wire.Rows)
        {
            string name=wire.Get($"A{n}");
            var spec=new UartWire(wire.Choice<SizeField>($"B{n}"),wire.Choice<CheckField>($"C{n}"),wire.Number($"D{n}"));
            if (!channels.Rows.Any(i=>channels.Get($"A{i}")==name) || !result.TryAdd(name,spec))
                throw new FormatException($"フレーム拡張!A{n} チャンネル未定義または重複");
        }
        return result;
    }

    void LoadPublications(Sheet? sheet)
    {
        if (sheet==null) return;
        foreach (var n in sheet.Rows)
        {
            var state=sheet.Get($"A{n}");
            var trigger=sheet.Get($"B{n}");
            var channel=sheet.Get($"C{n}");
            var source=Cell(sheet,$"D{n}");
            variables.TryGetValue(source,out var variable);
            if (!profiles.TryGetValue(channel,out var profile) ||
                !ruleset.Rules.Any(r=>r.From==state && r.Event==trigger && r.Output==Output.Reply) ||
                source!="" && (variable==null || !variable.Scalar))
                throw new FormatException($"自発送信!A{n}:D{n} 送信元状態・Reply イベント・チャンネル・数値変数を確認してください。");
            try
            {
                var render=profile.Notification(sheet.Get($"E{n}"));
                _=render(255,state);
                if (!publications.TryGetValue((state,trigger),out var list)) publications[(state,trigger)]=list=[];
                list.Add(new(channel,variable,render));
            }
            catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
            { throw new FormatException($"自発送信!E{n} {e.Message}",e); }
        }
    }

    void Publish(string trigger,Transition result)
    {
        foreach(var t in result.All()) PublishOne(trigger,t);
    }
    void PublishOne(string trigger,Transition t)
    {
        if (t.Output!=Output.Reply) return;
        Committed?.Invoke(trigger,t);
        if (!publications.TryGetValue((t.RuleState??t.Before.State,trigger),out var list)) return;
        foreach (var row in list)
        {
            try
            {
                int value=row.Source==null ? t.After.Value : int.Parse(row.Source.Value,CultureInfo.InvariantCulture);
                var bytes=row.Render(value,t.After.State);
                Published?.Invoke(new(row.Channel,trigger,bytes));
            }
            catch (Exception e) when (e is OverflowException or System.Text.EncoderFallbackException)
            { LastIssue=$"{row.Channel} 自発送信の変換失敗 {e.Message}"; }
        }
    }
}

