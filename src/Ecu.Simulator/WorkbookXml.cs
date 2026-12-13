using System.IO;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Ecu.Simulator;

internal static class WorkbookXml
{
    internal static XDocument Read(ZipArchive zip,string part)
    {
        using var stream=(zip.GetEntry(part)??throw new InvalidDataException(part)).Open();
        using var xml=XmlReader.Create(stream,new XmlReaderSettings{XmlResolver=null,DtdProcessing=DtdProcessing.Prohibit,
            MaxCharactersInDocument=8388608});
        return XDocument.Load(xml,LoadOptions.PreserveWhitespace);
    }

    internal static (XDocument Doc,string Part) OpenSheet(ZipArchive zip,string name,bool allowReadOnly=false)
    {
        XNamespace x="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace rel="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XDocument ReadPart(string part) => Read(zip,part);
        var sheet=ReadPart("xl/workbook.xml").Descendants(x+"sheet").SingleOrDefault(e=>(string?)e.Attribute("name")==name)
            ??throw new FormatException($"{name} シートがありません。");
        var id=(string?)sheet.Attribute(rel+"id")??throw new FormatException(name);
        var target=(string?)ReadPart("xl/_rels/workbook.xml.rels").Root!.Elements()
            .Single(e=>(string?)e.Attribute("Id")==id).Attribute("Target")??"";
        string part=target.StartsWith('/')?target[1..]:"xl/"+target;
        if(!part.StartsWith("xl/worksheets/",StringComparison.Ordinal)||part.Contains("..")) throw new InvalidDataException(part);
        var doc=ReadPart(part);
        var root=doc.Root!;
        if(!allowReadOnly && (root.Element(x+"sheetProtection")!=null || root.Element(x+"tableParts")!=null))
            throw new FormatException($"{name} シートは保護中またはテーブル形式のため追記できません。");
        return (doc,part);
    }
    internal static void SaveSheet(ZipArchive zip,XDocument doc,string part)
    {
        doc.Root!.Element(doc.Root.Name.Namespace+"dimension")?.Remove();
        using var output=zip.GetEntry(part)!.Open();
        output.SetLength(0);
        doc.Save(output,SaveOptions.DisableFormatting);
    }
    internal static int Append(ZipArchive zip,string name,object?[][] lines)
    {
        var (doc,part)=OpenSheet(zip,name);
        var root=doc.Root!;
        var x=root.Name.Namespace;
        var data=root.Element(x+"sheetData")!;
        var rows=data.Elements(x+"row").ToArray();
        var last=rows.Last(r=>r.Elements(x+"c").Any(c=>c.Elements().Any()));
        int first=(int)last.Attribute("r")!+1;
        if(first+lines.Length-1>1048576) throw new FormatException($"{name} に空き行がありません。");
        for(int i=0;i<lines.Length;i++)
        {
            int n=first+i;
            var row=rows.FirstOrDefault(r=>(int?)r.Attribute("r")==n);
            if(row==null)
            {
                row=new XElement(x+"row",new XAttribute("r",n));
                var next=rows.FirstOrDefault(r=>(int?)r.Attribute("r")>n);
                if(next!=null) next.AddBeforeSelf(row); else data.Add(row);
            }
            if(last.Attribute("ht")!=null && row.Attribute("ht")==null)
            {
                row.SetAttributeValue("ht",last.Attribute("ht")!.Value);
                row.SetAttributeValue("customHeight",1);
            }
            for(int j=0;j<lines[i].Length;j++)
            {
                var value=lines[i][j];
                if(value==null) continue;
                string col=((char)('A'+j)).ToString();
                var cell=row.Elements(x+"c").FirstOrDefault(c=>(string?)c.Attribute("r")==col+n);
                if(cell==null)
                {
                    cell=new XElement(x+"c",new XAttribute("r",col+n));
                    var next=row.Elements(x+"c").FirstOrDefault(c=>((string)c.Attribute("r")!)[0]>col[0]);
                    if(next!=null) next.AddBeforeSelf(cell); else row.Add(cell);
                }
                var original=last.Elements(x+"c").FirstOrDefault(c=>(string?)c.Attribute("r")==col+(first-1));
                if(first>7 && original?.Attribute("s") is {} style) cell.SetAttributeValue("s",style.Value);
                cell.SetAttributeValue("t",value is int?"n":"inlineStr");
                cell.Add(value is int?new XElement(x+"v",value):new XElement(x+"is",new XElement(x+"t",value)));
            }
        }
        SaveSheet(zip,doc,part);
        return first;
    }
}
