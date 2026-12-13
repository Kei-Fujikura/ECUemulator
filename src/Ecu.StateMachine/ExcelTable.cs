using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Ecu.StateMachine;

/// <summary>Reads the fixed transition table layout without executing Excel, macros or formulas.</summary>
public static class ExcelTable
{
    public static Definition Load(string path) => Load(path, null);

    public static Definition Load(string path, Action<string[],Func<string,string[],Sheet>>? readExtra)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(file);
        XDocument Read(string part)
        {
            var item = zip.GetEntry(part) ?? throw new InvalidDataException($"Excel 内の {part} がありません。");
            if (item.Length > 8 * 1024 * 1024) throw new InvalidDataException("定義シートが大きすぎます。");
            using var stream = item.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings {
                XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 8_388_608 });
            return XDocument.Load(reader);
        }
        XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        string Text(XElement e) => string.Concat(e.Descendants(x + "t")
            .Where(t => t.Parent?.Name != x + "rPh").Select(t => t.Value));
        var shared = zip.GetEntry("xl/sharedStrings.xml") == null ? [] :
            Read("xl/sharedStrings.xml").Descendants(x + "si").Select(Text).ToArray();
        var sheets = Read("xl/workbook.xml").Descendants(x + "sheet").ToArray();
        Sheet ReadSheet(string name, params string[] headers)
        {
            var sheet = sheets.SingleOrDefault(e => (string?)e.Attribute("name") == name)
                ?? throw new FormatException($"シート「{name}」がありません。");
            var id = (string?)sheet.Attribute(rel + "id") ?? throw new FormatException("シート ID がありません。");
            var link = Read("xl/_rels/workbook.xml.rels").Root!.Elements().Single(e => (string?)e.Attribute("Id") == id);
            var target = (string?)link.Attribute("Target") ?? "";
            string part = target.StartsWith('/') ? target[1..] : "xl/" + target;
            if (!part.StartsWith("xl/worksheets/", StringComparison.Ordinal) || part.Contains(".."))
                throw new InvalidDataException("シート参照が不正です。");
            var cells = new Dictionary<string, string>();
            var rows = new SortedSet<int>();
            foreach (var c in Read(part).Descendants(x + "sheetData").Elements(x + "row").Elements(x + "c"))
            {
                var key = (string?)c.Attribute("r") ?? "";
                if(key.Length<2 || key[0]<'A' || key[0]>='A'+headers.Length ||
                    !int.TryParse(key.AsSpan(1),out int n) || n<4) continue;
                if (c.Element(x + "f") != null) throw new FormatException($"{name} {key} は数式です。固定値に変更してください。");
                string raw = (string?)c.Element(x + "v") ?? "";
                string value = (string?)c.Attribute("t") switch
                {
                    "s" when int.TryParse(raw, out int i) && i >= 0 && i < shared.Length => shared[i],
                    "inlineStr" => Text(c),
                    null or "n" or "str" => raw,
                    _ => throw new FormatException($"{name} {key} のセル形式を確認してください。")
                };
                if (string.IsNullOrWhiteSpace(value)) continue;
                if (!cells.TryAdd(key, value.Trim())) throw new FormatException($"{name} {key} が重複しています。");
                if (n >= 7) rows.Add(n);
            }
            for (int i = 0; i < headers.Length; i++)
                if (cells.GetValueOrDefault($"{(char)('A'+i)}6") != headers[i])
                    throw new FormatException($"{name} の 6 行目の列名と並びを確認してください。");
            return new(name, cells, rows);
        }

        readExtra?.Invoke(sheets.Select(s => (string?)s.Attribute("name") ?? "").ToArray(), ReadSheet);
        var main = ReadSheet("状態遷移", "現在状態","イベント","下限","上限","次状態","値の更新","出力");
        var rules = main.Rows.Select(n => new Rule(main.Get($"A{n}"), main.Get($"B{n}"),
            main.OptionalInt($"C{n}"), main.OptionalInt($"D{n}"), main.Cells.GetValueOrDefault($"E{n}",main.Get($"A{n}")),
            main.Cells.ContainsKey($"F{n}")?main.Choice<Update>($"F{n}"):Update.Keep, main.Choice<Output>($"G{n}"), n));
        var initial = new Snapshot(main.Get("B4"), main.Number("D4"));
        StateNode[]? nodes=null;
        if(sheets.Any(s=>(string?)s.Attribute("name")=="状態構成"))
        {
            var tree=ReadSheet("状態構成","マシン名","状態名","親状態","初期子状態","初期値");
            nodes=tree.Rows.Select(n=>new StateNode(tree.Get($"A{n}"),tree.Get($"B{n}"),
                tree.Cells.GetValueOrDefault($"C{n}"),tree.Cells.GetValueOrDefault($"D{n}"),tree.OptionalInt($"E{n}"),n)).ToArray();
        }
        if (!sheets.Any(s => (string?)s.Attribute("name") is "電圧ポート" or "電圧遷移"))
            return new Definition(initial, rules,null,null,nodes);
        var ports = ReadSheet("電圧ポート", "ポート名","最小 V","最大 V","初期 V","ON 以上 V","OFF 以下 V");
        var transitions = ReadSheet("電圧遷移", "現在状態","ON 条件","OFF 条件","次状態");
        if (ports.Rows.Count == 0 || transitions.Rows.Count == 0)
            throw new FormatException("電圧ポート・電圧遷移にはそれぞれ定義行が必要です。");
        return new Definition(initial, rules, ports.Rows.Select(n => new AnalogPort(
            ports.Get($"A{n}"), ports.Volts($"B{n}"), ports.Volts($"C{n}"), ports.Volts($"D{n}"),
            ports.Volts($"E{n}"), ports.Volts($"F{n}"), n)),
            transitions.Rows.Select(n => new VoltageRule(transitions.Get($"A{n}"),
                transitions.Cells.GetValueOrDefault($"B{n}", ""), transitions.Cells.GetValueOrDefault($"C{n}", ""),
                transitions.Get($"D{n}"), n)),nodes);
    }

    public sealed record Sheet(string Name, Dictionary<string, string> Cells, SortedSet<int> Rows)
    {
        public string Get(string key) => Cells.TryGetValue(key, out var v) ? v : throw new FormatException($"{Name} {key} が空です。");
        public int Number(string key) => int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? v : throw new FormatException($"{Name} {key} は整数で指定してください。");
        public int? OptionalInt(string key) => Cells.ContainsKey(key) ? Number(key) : null;
        public decimal Volts(string key) => decimal.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v : throw new FormatException($"{Name} {key} は電圧値で指定してください。");
        public T Choice<T>(string key) where T : struct, Enum => Enum.GetNames<T>().Contains(Get(key))
            ? Enum.Parse<T>(Get(key)) : throw new FormatException($"{Name} {key} は {string.Join(" / ", Enum.GetNames<T>())} のいずれかです。");
    }
}



