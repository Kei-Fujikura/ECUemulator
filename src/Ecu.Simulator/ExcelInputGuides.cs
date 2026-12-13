using System.IO.Compression;
using System.Xml.Linq;
using Ecu.Uart;

namespace Ecu.Simulator;

internal sealed partial class VariantBook
{
    // All references are to source sheets that survive export to a single product.
    static void ApplyInputGuides(ZipArchive zip,XElement sheets,int warning)
    {
        var names=sheets.Elements().Select(s=>(string)s.Attribute("name")!).ToHashSet();
        bool hierarchical=names.Contains("状態構成");
        foreach(string name in names)
        {
            if(name is not ("状態構成" or "状態遷移" or "電圧遷移" or "UART通信" or "CAN通信" or "ホスト通信"
                or "内部変数" or "データ構造" or "タイマー" or "アクション" or "自発送信" or "CAN自発送信"
                or "フレーム拡張" or "UART設定")) continue;
            var (doc,part)=WorkbookXml.OpenSheet(zip,name,allowReadOnly:true);
            var root=doc.Root!;
            if(root.Element(X+"sheetProtection")!=null || root.Element(X+"tableParts")!=null) continue;
            var rules=root.Element(X+"dataValidations")??new XElement(X+"dataValidations");
            var priority=root.Descendants(X+"cfRule").Select(e=>(int?)e.Attribute("priority")??0).DefaultIfEmpty().Max();
            var highlights=new List<XElement>();

            void Highlight(string range,string formula)
            {
                if(warning<0) return;
                highlights.Add(new XElement(X+"conditionalFormatting",new XAttribute("sqref",range),
                    new XElement(X+"cfRule",new XAttribute("type","expression"),new XAttribute("priority",++priority),
                        new XAttribute("dxfId",warning),new XElement(X+"formula",formula))));
            }

            void ListRule(string col,string formula,string hint,bool strict=true)
            {
                // Preserve custom validation, including ranges covering multiple columns.
                int start=7;
                foreach(var rule in rules.Elements(X+"dataValidation"))
                foreach(var range in ((string?)rule.Attribute("sqref")??"").Replace("$","").Split(' ',StringSplitOptions.RemoveEmptyEntries))
                {
                    var ends=range.Split(':');
                    var first=ends[0]; var last=ends[^1];
                    if(first.Length==0 || last.Length==0 || first[0]>col[0] || last[0]<col[0]) continue;
                    if(!int.TryParse(last.AsSpan(1),out var row)) return;
                    start=Math.Max(start,row+1);
                }
                if(start>1006) return;
                rules.Add(new XElement(X+"dataValidation",new XAttribute("type","list"),
                    new XAttribute("allowBlank",1),new XAttribute("showInputMessage",1),
                    new XAttribute("prompt",hint),new XAttribute("showErrorMessage",strict?1:0),
                    new XAttribute("error","候補または参照元の定義を確認してください。"),
                    new XAttribute("sqref",$"{col}{start}:{col}1006"),new XElement(X+"formula1",formula)));
            }
            void Choices(string col,string options,string hint)=>ListRule(col,"\""+options+"\"",hint);
            void Reference(string col,string source,string key,bool strict=true,string hint="")
            {
                if(!names.Contains(source)) return;
                string list=$"INDIRECT(\"'{source}'!${key}$7:${key}$1006\")";
                ListRule(col,list,hint==""?$"{source} の {key} 列から選択します。":hint,strict);
                if(strict) Highlight($"{col}7:{col}1006",$"AND(${col}7<>\"\",ISNA(MATCH(${col}7,{list},0)))");
            }
            void State(string col)
            {
                if(hierarchical) Reference(col,"状態構成","B");
                else Reference(col,"状態遷移","A",false,"現在状態を候補に表示します。新しい状態も直接入力できます。");
            }
            void Event(string col)=>Reference(col,"状態遷移","B");
            void Variable(string col)=>Reference(col,"内部変数","A");
            void Channel(string col)=>Reference(col,"UART設定","A");
            switch(name)
            {
                case "状態構成":
                    Reference("C",name,"B"); Reference("D",name,"B");
                    break;
                case "状態遷移":
                    if(hierarchical) State("A");
                    State("E");
                    Choices("F","Keep,Input","空欄は Keep。値を書き換える場合は Input を選択します。");
                    Choices("G","Reply,Reject,Silent","出力は必須です。");
                    Highlight("A7:G1006","AND(COUNTA($A7:$G7)>0,OR($A7=\"\",$B7=\"\",$G7=\"\",($C7=\"\")<>($D7=\"\"),$C7>$D7))");
                    break;
                case "電圧遷移": State("A"); State("D"); break;
                case "UART通信":
                    Channel("A"); Event("C"); Variable("D");
                    Choices("E","Keep,Input,Set","対象変数の更新方法を選択します。");
                    Highlight("A7:H1006","AND(COUNTA($A7:$H7)>0,OR($A7=\"\",$B7=\"\",$C7=\"\",$E7=\"\",$G7=\"\"))");
                    break;
                case "CAN通信":
                    Event("D");
                    Highlight("A7:G1006","AND(COUNTA($A7:$G7)>0,COUNTBLANK($A7:$G7)>0)");
                    break;
                case "内部変数":
                    Choices("B",string.Join(",",Enum.GetNames<ExcelProduct.Kind>()),"型を選択します。");
                    Choices("F","RAM,ROM","書き換える変数は RAM にします。");
                    Highlight("A7:A1006","AND($A7<>\"\",COUNTIF($A$7:$A$1006,$A7)>1)");
                    break;
                case "データ構造": Variable("B"); break;
                case "ホスト通信":
                    Channel("B"); Reference("C","UART通信","C");
                    Choices("E","Text,Hex","受信データの解釈を選択します。");
                    break;
                case "タイマー":
                    State("A"); Choices("D","OneShot,Periodic","単発または周期を選択します。");
                    Event("E"); Reference("F","UART通信","C");
                    break;
                case "自発送信": State("A"); Event("B"); Channel("C"); Variable("D"); break;
                case "CAN自発送信":
                    State("A"); Event("B"); Reference("C","CAN通信","A",false); break;
                case "アクション":
                    State("A");
                    Reference("B","状態遷移","B",false,"イベントのほか @Entry と @Exit を直接入力できます。");
                    Reference("E","内部変数","A",false,"Emit のときは宛先マシン名を入力します。");
                    Choices("D","Require,Set,Add,Emit","操作を選択します。");
                    break;
                case "フレーム拡張": Channel("A"); break;
                case "UART設定": Choices("B","ASCII,UTF-8,shift_jis","文字コードを選択します。"); break;
            }
            // SpreadsheetML requires conditional formatting before validation and page settings.
            if(rules.Parent==null && rules.HasElements)
            {
                var after=root.Elements().Last(e=>e.Name.LocalName is "sheetData" or "sheetCalcPr" or "sheetProtection"
                    or "protectedRanges" or "scenarios" or "autoFilter" or "sortState" or "dataConsolidate" or "customSheetViews"
                    or "mergeCells" or "phoneticPr" or "conditionalFormatting");
                after.AddAfterSelf(rules);
            }
            if(rules.Parent!=null)
            {
                rules.SetAttributeValue("count",rules.Elements(X+"dataValidation").Count());
                rules.AddBeforeSelf(highlights);
                Save(zip,part,doc);
            }
        }
    }
}
