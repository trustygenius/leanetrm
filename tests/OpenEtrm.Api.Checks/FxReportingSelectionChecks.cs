using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;

internal static class FxReportingSelectionChecks
{
    internal static void Run()
    {
        var refs=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());
        ReferenceKey C(string code)=>new(refs,code);
        var leg=new FxReportingLegSelection(Guid.NewGuid(),"eur_usd","synthetic_fx",1,false);
        var selection=new FxReportingSelection(C("usd"),FxReportingNumerics.Policy,FxReportingSelection.CurrentPv,[new(C("eur"),[leg])]);
        selection.Require();
        void Refuse(FxReportingSelection input)
        {
            try{input.Require();}catch(MarketDataException e)when(e.Code=="fx_reporting_selection"){return;}
            throw new Exception("An ambiguous or unsupported reporting selection was accepted.");
        }
        Refuse(selection with{ValuePolicy="undiscounted_as_spot"});
        Refuse(selection with{Paths=[new(C("eur"),[leg]),new(C("eur"),[leg])]});
        Refuse(selection with{Paths=[new(C("usd"),[leg])]});
        Refuse(selection with{Paths=[new(C("eur"),[])]});
        Refuse(selection with{Paths=[new(C("eur"),[leg,leg,leg])]});
        Refuse(selection with{Paths=[new(new(new(refs.CatalogId,Guid.NewGuid()),"eur"),[leg])]});

        var tableId=Guid.NewGuid();
        var eurLeg=new FxTableLegSelection("eur","usd",false);
        var cadLeg=new FxTableLegSelection("usd","cad",true);
        var tableSel=new FxReportingSelection(C("usd"),FxReportingNumerics.Policy,FxReportingSelection.CurrentPv,[],
            new FxTableSelection(tableId,1,[new(C("eur"),[eurLeg]),new(C("cad"),[cadLeg])]));
        tableSel.Require();
        Refuse(tableSel with{Paths=[new(C("eur"),[leg])]}); // cannot mix CIP paths and table selection
        Refuse(tableSel with{Table=tableSel.Table! with{TableId=Guid.Empty}});
        Refuse(tableSel with{Table=tableSel.Table! with{Revision=0}});
        Refuse(tableSel with{Table=tableSel.Table! with{Paths=[new(C("eur"),[new("eur","eur",false)])]}});
        Refuse(tableSel with{Table=tableSel.Table! with{Paths=[new(C("eur"),[eurLeg]),new(C("eur"),[eurLeg])]}});
        Refuse(tableSel with{Table=tableSel.Table! with{Paths=[new(C("usd"),[eurLeg])]}});
        Refuse(tableSel with{Table=tableSel.Table! with{Paths=[new(C("eur"),[eurLeg,eurLeg,eurLeg])]}});
        Console.WriteLine("PASS explicit FX reporting selection: exact-reference currency, distinct ordered CIP/table paths, versioned numerical/current-PV contracts.");
    }
}
