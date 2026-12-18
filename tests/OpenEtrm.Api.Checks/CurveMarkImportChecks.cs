using OpenEtrm.Api;

internal static class CurveMarkImportChecks
{
    internal static void Run()
    {
        var parsed=CurveMarkImport.Parse("﻿curve,delivery_from,delivery_to,value\r\nsynthetic_gas,2027-01-01,2027-01-31,3.25\r\nsynthetic_gas,2027-02-01,2027-02-28,-0.5\r\n\r\n");
        if(parsed.Errors.Length!=0||parsed.Rows.Length!=2||parsed.Rows[0]!=new CurveMarkImportRow(2,"synthetic_gas",new(2027,1,1),new(2027,1,31),"3.25")||
            parsed.Rows[1].Row!=3||parsed.Rows[1].Value!="-0.5")
            throw new Exception("A CSV file with a byte-order mark, CRLF endings and trailing blank lines must parse to exact rows numbered by file line.");
        var pasted=CurveMarkImport.Parse("curve\tdelivery_from\tdelivery_to\tvalue\nsynthetic_power\t2027-03-01\t2027-03-31\t0\n");
        if(pasted.Errors.Length!=0||pasted.Rows is not [{Curve:"synthetic_power",Value:"0"}])
            throw new Exception("Rows pasted from a spreadsheet are tab-separated, and an explicit zero is a value.");

        Errors("","file","curve_import_header");
        Errors("curve,from,to,value\nsynthetic_gas,2027-01-01,2027-01-31,1\n","file","curve_import_header");
        Errors("curve,delivery_from,delivery_to,value\n","file","curve_import_empty");
        // Every row is checked, so one reply lists every problem in the file.
        var many=CurveMarkImport.Parse("curve,delivery_from,delivery_to,value\n"+
            "synthetic_gas,2027-01-01,2027-01-31\n"+
            ",2027-01-01,2027-01-31,1\n"+
            "synthetic_gas,01/02/2027,2027-02-28,1\n"+
            "synthetic_gas,2027-03-01,2027-02-28,1\n"+
            "synthetic_gas,2027-04-01,2027-04-30,1e2\n"+
            "synthetic_gas,2027-05-01,2027-05-31,\n"+
            "synthetic_gas,2027-06-01,2027-06-30,\"1,234.5\"\n"+
            "\n"+
            "synthetic_gas,2027-07-01,2027-07-31,4\n"+
            "synthetic_gas,2027-07-01,2027-07-31,4\n"+
            "Synthetic Gas,2027-08-01,2027-08-31,4\n");
        Expect(many,(2,null,"curve_import_columns"),(3,"curve","curve_import_curve"),(4,"delivery_from","curve_import_date"),
            (5,"delivery_to","curve_import_period"),(6,"value","curve_import_value"),(7,"value","curve_import_value"),
            (8,null,"curve_import_quote"),(9,null,"curve_import_blank_row"),(11,null,"curve_import_duplicate"),(12,"curve","curve_import_curve"));
        if(many.Rows.Length!=1||many.Rows[0].Row!=10)
            throw new Exception("Valid rows are retained alongside the errors of other rows.");
        var limit=string.Join("\n",Enumerable.Range(0,CurveMarkImport.MaximumRows+1).Select(i=>$"c{i},2027-01-01,2027-01-31,1"));
        Errors("curve,delivery_from,delivery_to,value\n"+limit,"file","curve_import_rows");

        var row=parsed.Rows[0];var import=Guid.Parse("44444444-4444-4444-4444-444444444444");
        if(CurveMarkImport.RowOperation(import,row)!=CurveMarkImport.RowOperation(import,row with{Row=9,Value="7"})||
            CurveMarkImport.RowOperation(import,row)==CurveMarkImport.RowOperation(import,row with{DeliveryTo=new(2027,2,1)})||
            CurveMarkImport.RowOperation(import,row)==CurveMarkImport.RowOperation(Guid.Parse("55555555-5555-5555-5555-555555555555"),row)||
            CurveMarkImport.RowOperation(import,row)==Guid.Empty)
            throw new Exception("A row's operation follows the import operation and the point's key only, so a retried import reaches the same row operations and a changed value is a conflict.");
        if(CurveMarkImport.Search(row)!="synthetic_gas 2027-01-01 2027-01-31")
            throw new Exception("The point search names the exact curve code followed by its delivery period.");
        Console.WriteLine("PASS curve mark import: exact header, every row checked, explicit values, file-line row numbers and deterministic row operations");
    }
    static void Errors(string text,string column,string code)
    {
        var parsed=CurveMarkImport.Parse(text);
        if(parsed.Rows.Length!=0||parsed.Errors is not [{Row:0} error]||error.Column!=column||error.Code!=code)
            throw new Exception($"Expected the file to be refused with {code}.");
    }
    static void Expect(CurveMarkImportParse parsed,params (int Row,string? Column,string Code)[] expected)
    {
        var actual=parsed.Errors.Select(e=>(e.Row,e.Column,e.Code)).ToArray();
        if(!actual.SequenceEqual(expected)||parsed.Errors.Any(e=>string.IsNullOrWhiteSpace(e.Message)))
            throw new Exception("Unexpected row errors: "+string.Join("; ",actual.Select(a=>$"{a.Row}/{a.Column}/{a.Code}")));
    }
}
