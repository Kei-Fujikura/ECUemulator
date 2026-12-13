using System.Globalization;
using System.Text.RegularExpressions;

namespace Ecu.StateMachine;

/// <summary>Bounded expression parser. Only named data supplied by the caller can be read.</summary>
public static class Formula
{
    public delegate decimal Evaluate(IReadOnlyDictionary<string,decimal> values);

    static readonly Regex Token = new(@"\G(?:\s+|\d+(?:\.\d+)?|[\p{L}_][\p{L}_0-9]*(?:\.[\p{L}_][\p{L}_0-9]*)?|==|!=|<=|>=|&&|\|\||[()+\-*/%<>!])");
    static int Priority(string op) => op switch
    {
        "||"=>1, "&&"=>2, "==" or "!="=>3, "<" or "<=" or ">" or ">="=>4,
        "+" or "-"=>5, "*" or "/" or "%"=>6, _=>0
    };

    public static Evaluate Compile(string expression,ISet<string> names)
    {
        if (expression.Length>512) throw new FormatException("式は512文字以内です。");
        var tokens=new List<string>();
        for (int pos=0;pos<expression.Length;)
        {
            var m=Token.Match(expression,pos);
            if (!m.Success) throw new FormatException($"式の {pos+1} 文字目が不正です。");
            pos+=m.Length;
            if (!string.IsNullOrWhiteSpace(m.Value)) tokens.Add(m.Value);
        }
        if (tokens.Count>128) throw new FormatException("式を短くしてください。");
        int index=0;
        string Peek()=>index<tokens.Count ? tokens[index] : "";
        Evaluate Parse(int min)
        {
            string token=Peek();
            if (token=="") throw new FormatException("式が未完です。");
            index++;
            Evaluate left;
            if (token=="(")
            {
                left=Parse(1);
                if (Peek()!=")") throw new FormatException("閉じ括弧が必要です。");
                index++;
            }
            else if (token is "-" or "!" or "+")
            {
                var operand=Parse(7);
                left=x=>token switch { "-"=>-operand(x), "!"=>operand(x)==0?1:0, _=>operand(x) };
            }
            else if (decimal.TryParse(token,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var d))
                left=_=>d;
            else if (names.Contains(token)) left=x=>x[token];
            else throw new FormatException($"未定義または不正な項目 {token}");
            while (Priority(Peek())>=min)
            {
                string op=tokens[index++];
                var a=left;
                var b=Parse(Priority(op)+1);
                left=x=>op switch
                {
                    "+"=>a(x)+b(x), "-"=>a(x)-b(x), "*"=>a(x)*b(x), "/"=>a(x)/b(x), "%"=>a(x)%b(x),
                    ">"=>a(x)>b(x)?1:0, "<"=>a(x)<b(x)?1:0, ">="=>a(x)>=b(x)?1:0, "<="=>a(x)<=b(x)?1:0,
                    "=="=>a(x)==b(x)?1:0, "!="=>a(x)!=b(x)?1:0,
                    "&&"=>a(x)!=0 && b(x)!=0?1:0, "||"=>a(x)!=0 || b(x)!=0?1:0,
                    _=>throw new InvalidOperationException(op)
                };
            }
            return left;
        }
        var result=Parse(1);
        if (Peek()!="") throw new FormatException($"余分な項目 {Peek()}");
        return result;
    }
}
