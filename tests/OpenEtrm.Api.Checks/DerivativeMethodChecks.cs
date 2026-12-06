using System.Collections.Immutable;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

internal static class DerivativeMethodChecks
{
    internal static void Run()
    {
        var revision=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());
        var contract=new UnitPricingContract(Guid.NewGuid(),"synthetic_value_only_v1",[],new(revision,"quantity"),new(revision,"currency")){
            Time=ValuationTimeDependency.Independent,StaticDerivatives=new(StaticDerivativeRestriction.Version,"synthetic_unqualified_model")};
        var request=new PortfolioRiskRequest(new(Guid.NewGuid(),"trading_workspace_v1","current"),[],[],[],PortfolioRiskPreview.Convention,RiskEngine.ExactNumericalPolicy,null!);
        var parametric=new ParametricRiskPolicy(ParametricRiskPolicy.Version1,ParametricRiskPolicy.Numerics,ParametricRiskPolicy.Sample,ParametricRiskPolicy.Centered,
            ParametricRiskPolicy.Zero,ParametricRiskPolicy.Session,ParametricRiskPolicy.Signed,"0.99");
        var finite=new ParametricFiniteDifference(ParametricFiniteDifference.Version1,1,new("0","0"));
        var configured=new ParametricFiniteDifference(ParametricFiniteDifference.Configured,null,new("0.001","0.02"));
        PortfolioRiskPreview.ValidateParametricFiniteDifference(configured);
        PortfolioRiskPreview.ValidateParametricFiniteDifference(finite);
        var configuredVol=new VolSurfaceBumpRequest(new(Guid.NewGuid(),Kind:"curve_vol",Curve:"synthetic"),"absolute","",
            ConnectedVolatilityBump.AbsoluteConvention,Settings:new(VolatilityRiskSettingsSelection.Version1,"configured"));
        var volAxis=new PortfolioSensitivityAxisRequest("vol",null,new("0","0"),new("0","0"),configuredVol);
        var joint=new PortfolioJointRiskRequest(PortfolioJointRiskRequest.Version1,null,new(ConnectedFiniteDifferenceRequest.HalfNominalDouble,[volAxis],[]));
        PortfolioJointRisk.Validate(joint,configuredVolatility:true);
        foreach(var broken in new[]{volAxis with{Id="other",DeltaTolerance=null!},volAxis with{Id="other",GammaTolerance=null!},(PortfolioSensitivityAxisRequest)null!})
        {
            try{PortfolioJointRisk.Validate(joint with{Derivatives=joint.Derivatives! with{Axes=[volAxis,broken]}},configuredVolatility:true);}
            catch(MarketDataException error)when(error.Code=="risk_joint_contract"){continue;}
            throw new Exception("Configured volatility must still validate every axis and explicit tolerance before sizing.");
        }
        var factor=new CurveRiskAxisRequest("market_quote",new("contract",new(new(Guid.NewGuid(),Guid.NewGuid()),"synthetic")));
        var selection=new CurveRiskSettingsSelection(CurveRiskSettingsSelection.Version1,[new(factor,"0.05",ConnectedRiskBump.Convention)]);
        var receipt=new CurveRiskSettingsReceipt(factor,"native-axis","override","0.05",ConnectedRiskBump.Convention,default!,null,null,[],[]);
        CurveRiskSettings.ValidateReceiptSelection(selection,[receipt],_=>"native-axis");
        foreach(var wrong in new[]{receipt with{Size="0.25"},receipt with{Selection="configured"},receipt with{AxisId="another-axis"}})
        {
            try{CurveRiskSettings.ValidateReceiptSelection(selection,[wrong],_=>"native-axis");}
            catch(MarketDataException error)when(error.Code=="risk_settings_receipt"){continue;}
            throw new Exception("A retained override must match its exact admitted factor, selection and size.");
        }
        foreach(var invalid in new[]{configured with{TradingTicks=1},finite with{TradingTicks=null},configured with{DeltaTolerance=new("-1","0")}})
        {
            try{PortfolioRiskPreview.ValidateParametricFiniteDifference(invalid);}
            catch(MarketDataException error)when(error.Code=="risk_parametric_delta"){continue;}
            throw new Exception("Configured native FD must carry no report-wide ticks and must retain explicit absolute tolerances.");
        }
        // This dispatch consumes already validated envelopes; history loading
        // and policy qualification are checked by their existing native suites.
        var staticRequests=new[]{request with{Parametric=new(null!,parametric,finite)},
            request with{Joint=new(PortfolioJointRiskRequest.Version1,null,new(ConnectedFiniteDifferenceRequest.HalfNominalDouble,[],[]))},
            request with{Historical=new(null!,null!,new(parametric,finite))},
            request with{MonteCarlo=new(null!,null!,Analysis:new("synthetic","synthetic","synthetic","synthetic","synthetic","synthetic",1,1,"0","0","0"))}};
        foreach(var selected in staticRequests)
        {
            try{PortfolioRiskPreview.RequireStaticMethod(selected,[contract]);}
            catch(MarketDataException e)when(e.Code=="risk_static_derivatives_unavailable"){continue;}
            throw new Exception("A portfolio static method admitted a model without qualified derivatives.");
        }
        foreach(var selected in new[]{request,request with{Historical=new(null!,null!)},request with{MonteCarlo=new(null!,null!)}})
            PortfolioRiskPreview.RequireStaticMethod(selected,[contract]);
        foreach(var selected in staticRequests)PortfolioRiskPreview.RequireStaticMethod(selected,[contract with{StaticDerivatives=null}]);
        Console.WriteLine("PASS selected model derivative method admission: parametric, comparison, joint and hybrid refuse without blocking full PV");
    }
}
