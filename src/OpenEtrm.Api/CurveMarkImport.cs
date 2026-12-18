using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

public sealed record CurveMarkImportRow(int Row,string Curve,DateOnly DeliveryFrom,DateOnly DeliveryTo,string Value);
// Row 0 is the file as a whole. Column is null when the error concerns the whole row.
public sealed record CurveMarkImportError(int Row,string? Column,string Code,string Message);
public sealed record CurveMarkImportParse(ImmutableArray<CurveMarkImportRow> Rows,ImmutableArray<CurveMarkImportError> Errors);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CurveMarkImportRequest([property:JsonRequired]Guid OperationId,[property:JsonRequired]string OwnerId,
    [property:JsonRequired]PointTraderMarkContext Context,[property:JsonRequired]CatalogueSource Source,
    [property:JsonRequired]string Text,[property:JsonRequired]string Evidence);

// Layout of a forward-curve file. The file names points by curve code and exact
// delivery period; the backend resolves each to exactly one publishable point
// and publishes it through the ordinary direct point market value producer.
public static partial class CurveMarkImport
{
    public const string Format="forward_curve_marks_csv_v1";
    public const int MaximumRows=1000,MaximumRequestBytes=256*1024;
    private static readonly string[] Header=["curve","delivery_from","delivery_to","value"];

    public static CurveMarkImportParse Parse(string? text)
    {
        var lines=(text??"").TrimStart('﻿').Split('\n').Select(l=>l.TrimEnd('\r')).ToList();
        while(lines.Count>0&&lines[^1].Trim().Length==0)lines.RemoveAt(lines.Count-1);
        if(lines.Count==0)return File("curve_import_header","The first line must be the header curve,delivery_from,delivery_to,value.");
        var delimiter=lines[0].Contains('\t')?'\t':',';
        if(!lines[0].Split(delimiter).Select(c=>c.Trim()).SequenceEqual(Header))
            return File("curve_import_header","The first line must be the header curve,delivery_from,delivery_to,value, separated by commas or tabs.");
        if(lines.Count==1)return File("curve_import_empty","The file has a header but no rows.");
        if(lines.Count-1>MaximumRows)return File("curve_import_rows",$"Import at most {MaximumRows:N0} rows at a time.");
        var rows=ImmutableArray.CreateBuilder<CurveMarkImportRow>();
        var errors=ImmutableArray.CreateBuilder<CurveMarkImportError>();
        var seen=new Dictionary<(string,DateOnly,DateOnly),int>();
        for(var index=1;index<lines.Count;index++)
        {
            var row=index+1;var line=lines[index];
            void Fail(string? column,string code,string message)=>errors.Add(new(row,column,code,message));
            if(line.Trim().Length==0){Fail(null,"curve_import_blank_row","Remove the blank row.");continue;}
            if(line.Contains('"')){Fail(null,"curve_import_quote","Remove quotation marks. Values are plain decimals without thousands separators.");continue;}
            var cells=line.Split(delimiter).Select(c=>c.Trim()).ToArray();
            if(cells.Length!=Header.Length){Fail(null,"curve_import_columns",$"Expected 4 columns but found {cells.Length}.");continue;}
            var before=errors.Count;
            if(!CurveCode().IsMatch(cells[0]))Fail("curve","curve_import_curve","Enter the curve code: a lowercase letter followed by up to 63 lowercase letters, digits, dots, dashes or underscores.");
            var from=Date(cells[1],"delivery_from",Fail);var to=Date(cells[2],"delivery_to",Fail);
            if(from is {} f&&to is {} t&&t<f)Fail("delivery_to","curve_import_period","The delivery period cannot end before it starts.");
            if(cells[3].Length==0)Fail("value","curve_import_value","Enter a value. An import never withdraws a mark.");
            else if(!Exact(cells[3]))Fail("value","curve_import_value","Write the value as a plain decimal such as 3.25 or -0.5, with at most 18 decimal places.");
            if(errors.Count>before)continue;
            var key=(cells[0],from!.Value,to!.Value);
            if(seen.TryGetValue(key,out var first)){Fail(null,"curve_import_duplicate",$"Row {first} already gives this curve and delivery period.");continue;}
            seen.Add(key,row);rows.Add(new(row,cells[0],from.Value,to.Value,cells[3]));
        }
        return new(rows.ToImmutable(),errors.ToImmutable());
    }

    // The point search matches the curve code followed by its delivery period, exactly as the native setup indexes it.
    public static string Search(CurveMarkImportRow row)=>$"{row.Curve} {Text(row.DeliveryFrom)} {Text(row.DeliveryTo)}";

    // A row's publication operation depends on the import operation and the point's key only,
    // so retrying an import reaches the same operations and a changed value under it is a conflict.
    public static Guid RowOperation(Guid import,CurveMarkImportRow row)
    {
        var key=Encoding.UTF8.GetBytes(string.Join('\0',Format,import.ToString("D"),row.Curve,Text(row.DeliveryFrom),Text(row.DeliveryTo)));
        var bytes=SHA256.HashData(key)[..16];
        bytes[6]=(byte)(bytes[6]&0x0F|0x80);bytes[8]=(byte)(bytes[8]&0x3F|0x80);
        return new Guid(bytes,bigEndian:true);
    }

    private static string Text(DateOnly date)=>date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    private static DateOnly? Date(string text,string column,Action<string?,string,string> fail)
    {
        if(DateOnly.TryParseExact(text,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))return date;
        fail(column,"curve_import_date","Write the date as YYYY-MM-DD.");return null;
    }
    private static bool Exact(string text)
    {
        try{ExactDecimal.Parse(text);return true;}
        catch(MarketDataException){return false;}
    }
    [System.Text.RegularExpressions.GeneratedRegex("\\A[a-z][a-z0-9_.-]{0,63}\\z",System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex CurveCode();
    private static CurveMarkImportParse File(string code,string message)=>new([],[new(0,"file",code,message)]);
}
