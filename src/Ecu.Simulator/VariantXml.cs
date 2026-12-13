using System.IO;
using System.IO.Compression;
using System.Xml.Linq;

namespace Ecu.Simulator;

internal sealed partial class VariantBook
{
    static readonly XNamespace X="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    static readonly XNamespace R="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    const string Book="xl/workbook.xml", Links="xl/_rels/workbook.xml.rels", Types="[Content_Types].xml";

    static void Save(ZipArchive zip,string part,XDocument doc)
    {
        using var stream=(zip.GetEntry(part)??zip.CreateEntry(part)).Open();
        stream.SetLength(0);
        doc.Save(stream,SaveOptions.DisableFormatting);
    }
    static XElement Row(int row,params string[] values) =>
        new(X+"row",new XAttribute("r",row),values.Select((v,i)=>new XElement(X+"c",
            new XAttribute("r",Column(i+1)+row),new XAttribute("t","inlineStr"),
            new XElement(X+"is",new XElement(X+"t",v)))));

    static string Label(Field f)
    {
        if(f.Sheet=="タイマー") return f.Key[6..^3]+" の時間 (ms)";
        if(f.Sheet=="内部変数") return f.Key[9..^8]+" の初期値";
        int split=f.Key.IndexOf('.');
        return f.Key[..split]+" ／ "+f.Key[(split+1)..].Replace("."," ／ ");
    }

    // Append styles only. Indices already used by product sheets must remain stable.
    static (int Title,int Header,int Input,int Reference,int Warning) Styles(ZipArchive zip)
    {
        const string part="xl/styles.xml";
        if(zip.GetEntry(part)==null) return (-1,-1,-1,-1,-1);
        var doc=WorkbookXml.Read(zip,part);
        var root=doc.Root!;
        int Append(string group,XElement child)
        {
            var parent=root.Element(X+group)!;
            int id=parent.Elements().Count();
            parent.Add(child);
            parent.SetAttributeValue("count",id+1);
            return id;
        }
        int Style(string color,string fill,int size,bool bold)
        {
            int font=Append("fonts",new XElement(X+"font",bold?new XElement(X+"b"):null,
                new XElement(X+"sz",new XAttribute("val",size)),new XElement(X+"color",new XAttribute("rgb","FF"+color)),
                new XElement(X+"name",new XAttribute("val","Yu Gothic UI"))));
            int bg=Append("fills",new XElement(X+"fill",new XElement(X+"patternFill",new XAttribute("patternType","solid"),
                new XElement(X+"fgColor",new XAttribute("rgb","FF"+fill)),new XElement(X+"bgColor",new XAttribute("indexed",64)))));
            return Append("cellXfs",new XElement(X+"xf",new XAttribute("fontId",font),new XAttribute("fillId",bg),
                new XAttribute("borderId",0),new XAttribute("numFmtId",49),new XAttribute("xfId",0),
                new XAttribute("applyNumberFormat",1),new XAttribute("applyFont",1),new XAttribute("applyFill",1)));
        }
        int title=Style("163B55","FFFFFF",15,true), header=Style("FFFFFF","185B70",11,true);
        int input=Style("174D91","F0F7FF",11,false), reference=Style("445667","F1F3F5",11,false);
        if(root.Element(X+"dxfs")==null)
        {
            var dxfs=new XElement(X+"dxfs");
            var next=root.Elements().FirstOrDefault(e=>e.Name.LocalName is "tableStyles" or "colors" or "extLst");
            if(next==null) root.Add(dxfs); else next.AddBeforeSelf(dxfs);
        }
        int warning=Append("dxfs",new XElement(X+"dxf",new XElement(X+"fill",new XElement(X+"patternFill",
            new XElement(X+"bgColor",new XAttribute("rgb","FFFFD6CD"))))));
        Save(zip,part,doc);
        return (title,header,input,reference,warning);
    }

    void AddSheets(ZipArchive zip,bool demo)
    {
        var book=WorkbookXml.Read(zip,Book);
        if(book.Root!.Element(X+"workbookProtection")!=null) throw new FormatException("保護されたブックにはシートを追加できません。");
        var links=WorkbookXml.Read(zip,Links);
        var types=WorkbookXml.Read(zip,Types);
        var sheets=book.Root!.Element(X+"sheets")!;
        var styles=Styles(zip);
        ApplyInputGuides(zip,sheets,styles.Warning);
        bool stream=demo && fields.ContainsKey("UART通知.UART1.Active.CountTick");
        string pattern=stream?"周期通知変更":demo?"短時間起動":"派生1";
        var aliases=new Dictionary<Field,string>();
        var taken=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in Fields)
        {
            string name=Label(f);
            for(int i=2;!taken.Add(name);i++) name=Label(f)+" ("+i+")";
            aliases.Add(f,name);
        }
        int limit=Math.Max(1006,6+fields.Count);
        XElement Select(string col,string source) =>
            new(X+"dataValidation",new XAttribute("type","list"),new XAttribute("allowBlank",1),
                new XAttribute("showErrorMessage",1),new XAttribute("error","一覧にある名称を選択してください。"),
                new XAttribute("sqref",col+"7:"+col+"1048576"),
                new XElement(X+"formula1",$"INDIRECT(\"'{source}'!$A$7:$A${limit}\")"));
        int originalCount=sheets.Elements().Count();
        void Append(string name,string hint,string[] headers,int[] widths,IEnumerable<string[]> records,
            string invalid,params XElement[] validation)
        {
            int id=sheets.Elements().Max(e=>(int)e.Attribute("sheetId")!)+1;
            while(zip.GetEntry($"xl/worksheets/variant{id}.xml")!=null ||
                links.Root!.Elements().Any(e=>(string?)e.Attribute("Id")=="rVariant"+id)) id++;
            string rid="rVariant"+id, target=$"worksheets/variant{id}.xml";
            sheets.Add(new XElement(X+"sheet",new XAttribute("name",name),new XAttribute("sheetId",id),new XAttribute(R+"id",rid)));
            links.Root!.Add(new XElement(links.Root.Name.Namespace+"Relationship",new XAttribute("Id",rid),
                new XAttribute("Type",R.NamespaceName+"/worksheet"),new XAttribute("Target",target)));
            types.Root!.Add(new XElement(types.Root.Name.Namespace+"Override",new XAttribute("PartName","/xl/"+target),
                new XAttribute("ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
            int StyleFor(int i)=>name==Catalog && i>0 ? styles.Reference:styles.Input;
            var data=new XElement(X+"sheetData");
            void Line(int n,params string[] values)
            {
                var row=Row(n,values);
                row.SetAttributeValue("ht",n==1?28:21);
                row.SetAttributeValue("customHeight",1);
                int i=0;
                foreach(var c in row.Elements())
                {
                    int style=n switch {1=>styles.Title,6=>styles.Header,<6=>0,_=>StyleFor(i++)};
                    if(style>=0)c.SetAttributeValue("s",style);
                }
                data.Add(row);
            }
            Line(1,name);
            Line(2,hint);
            Line(3,"青は入力欄。6 行目の見出しを残し、7 行目から編集します。");
            Line(6,headers);
            int last=6;
            foreach(var record in records) Line(++last,record);
            int end=Math.Max(1006,last);
            var range=$"A7:{Column(widths.Length)}{end}";
            var sheet=new XElement(X+"worksheet",
                new XElement(X+"sheetViews",new XElement(X+"sheetView",new XAttribute("workbookViewId",0),
                    new XElement(X+"pane",new XAttribute("xSplit",1),new XAttribute("ySplit",6),
                        new XAttribute("topLeftCell","B7"),new XAttribute("activePane","bottomRight"),new XAttribute("state","frozen")))),
                new XElement(X+"cols",widths.Select((width,i)=>new XElement(X+"col",new XAttribute("min",i+1),new XAttribute("max",i+1),
                    new XAttribute("width",width),new XAttribute("customWidth",1),StyleFor(i)<0?null:new XAttribute("style",StyleFor(i))))),data,
                new XElement(X+"autoFilter",new XAttribute("ref","A6:"+Column(widths.Length)+end)));
            if(styles.Warning>=0) sheet.Add(new XElement(X+"conditionalFormatting",new XAttribute("sqref",range),
                new XElement(X+"cfRule",new XAttribute("type","expression"),new XAttribute("priority",1),
                    new XAttribute("dxfId",styles.Warning),new XElement(X+"formula",invalid.Replace("#",end.ToString())))));
            if(validation.Length>0) sheet.Add(new XElement(X+"dataValidations",new XAttribute("count",validation.Length),validation));
            Save(zip,"xl/"+target,new XDocument(sheet));
        }
        Append(Parts,"品番を追加し、動作を選択します。",["品番","動作","製品名・備考（任意）"],[32,42,42],
            [["CAM-01",Standard],["CAM-02",pattern],["CAM-03",pattern]],
            "AND(COUNTA($A7:$B7)>0,OR($A7=\"\",$B7=\"\",COUNTIF($A$7:$A$#,$A7)>1))",Select("B",Patterns));
        string[][] changes=stream?[[pattern,aliases[fields["UART通知.UART1.Active.CountTick"]],"なし"],
                                   [pattern,aliases[fields["UART正常.UART1.Alive"]],"text:ACK"]]:
            demo?[[pattern,aliases[fields["Timer.Boot.ms"]],"500"],[pattern,aliases[fields["Variable.Offset.initial"]],"12"]]:[];
        Append(Diff,"同じ動作の変更を 1 項目ずつ追加。設定値を空にすると共通値を使います。",["動作","設定項目","設定値","変更理由（任意）"],[28,58,28,40],
            changes,
            "AND(COUNTA($A7:$C7)>0,OR($A7=\"\",$B7=\"\",$A7=\"標準\",COUNTIFS($A$7:$A$#,$A7,$B$7:$B$#,$B7)>1))",
            Select("A",Patterns),Select("B",Catalog));
        Append(Patterns,"動作名は重複不可。「標準」は残します。",["動作","用途（任意）"],[34,60],
            [[Standard],[pattern]],"AND($A7<>\"\",COUNTIF($A$7:$A$#,$A7)>1)");
        Append(Catalog,"名称を変える場合は動作差分も更新。共通値は元シートで管理します。",["設定項目","対象キー","元シート","入力の目安"],[58,52,22,34],
            Fields.Select(f=>new[]{aliases[f],f.Key,f.Sheet,f.Kind switch{
                FieldKind.Notification=>"あり / なし",FieldKind.Reply=>"元シートと同じ応答形式",_=>$"{f.Min} ～ {f.Max} の整数"}}),
            "AND(COUNTA($A7:$D7)>0,OR($A7=\"\",$B7=\"\",COUNTIF($A$7:$A$#,$A7)>1,COUNTIF($B$7:$B$#,$B7)>1))");
        // Keep local defined names (print ranges, filter ranges) attached to the original sheets.
        var added=sheets.Elements().Skip(originalCount).ToArray();
        foreach(var sheet in added) sheet.Remove();
        sheets.AddFirst(added);
        foreach(var name in book.Descendants(X+"definedName"))
            if((int?)name.Attribute("localSheetId") is int index)
                name.SetAttributeValue("localSheetId",index+added.Length);
        foreach(var view in book.Descendants(X+"workbookView"))
        {
            view.SetAttributeValue("activeTab",0);
            view.SetAttributeValue("firstSheet",0);
        }
        Save(zip,Book,book); Save(zip,Links,links); Save(zip,Types,types);
    }

    static void Apply(ZipArchive zip,Dictionary<Field,string> changes)
    {
        foreach(var group in changes.Where(p=>p.Key.Kind!=FieldKind.Notification || p.Value=="なし").GroupBy(p=>p.Key.Sheet))
        {
            var (doc,part)=WorkbookXml.OpenSheet(zip,group.Key);
            var cells=doc.Descendants(X+"c").ToDictionary(c=>(string)c.Attribute("r")!);
            foreach(var (field,value) in group)
            {
                if(field.Kind==FieldKind.Notification)
                {
                    foreach(int row in field.NotificationRows!) cells["A"+row].Parent!.Remove();
                    continue;
                }
                var cell=cells[field.Address];
                if(field.Kind==FieldKind.Reply)
                {
                    cell.SetAttributeValue("t","inlineStr");
                    cell.ReplaceNodes(new XElement(X+"is",new XElement(X+"t",value)));
                }
                else
                {
                    cell.SetAttributeValue("t","n");
                    cell.ReplaceNodes(new XElement(X+"v",value));
                }
            }
            WorkbookXml.SaveSheet(zip,doc,part);
        }
    }
    static void RemoveSheets(ZipArchive zip)
    {
        var book=WorkbookXml.Read(zip,Book);
        if(book.Root!.Element(X+"workbookProtection")!=null) throw new FormatException("保護されたブックは単品に展開できません。");
        var links=WorkbookXml.Read(zip,Links);
        var types=WorkbookXml.Read(zip,Types);
        var sheets=book.Root!.Element(X+"sheets")!.Elements().ToList();
        for(int i=sheets.Count-1;i>=0;i--)
        {
            var sheet=sheets[i];
            if(!IsManagementSheet((string?)sheet.Attribute("name"))) continue;
            var link=links.Root!.Elements().Single(e=>(string?)e.Attribute("Id")==sheet.Attribute(R+"id")!.Value);
            var target=(string)link.Attribute("Target")!;
            var part=target.StartsWith('/')?target:"/xl/"+target;
            if(!part.StartsWith("/xl/worksheets/",StringComparison.Ordinal)||part.Contains("..")) throw new InvalidDataException(part);
            zip.GetEntry(part[1..])!.Delete();
            types.Root!.Elements().Where(e=>(string?)e.Attribute("PartName")==part).Remove();
            foreach(var name in book.Descendants(X+"definedName").ToList())
            {
                if((int?)name.Attribute("localSheetId") is not int index) continue;
                if(index==i) name.Remove();
                else if(index>i) name.SetAttributeValue("localSheetId",index-1);
            }
            sheet.Remove();
            link.Remove();
        }
        foreach(var view in book.Descendants(X+"workbookView"))
        {
            view.SetAttributeValue("activeTab",0);
            view.SetAttributeValue("firstSheet",0);
        }
        Save(zip,Book,book); Save(zip,Links,links); Save(zip,Types,types);
    }
}
