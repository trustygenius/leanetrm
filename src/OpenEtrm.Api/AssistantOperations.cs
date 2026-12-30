using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

// This is an allowlist of the application's ordinary operations, not a URL, SQL or code execution tool.
// A read and a proposed command use the same handler and request type as their page. New endpoints are closed
// to the assistant until their effect, permissions and temporal contract are explicitly classified here.
internal sealed record AssistantOperation(string Id,string Page,string Method,string Path,bool RequiresApproval,
    ImmutableArray<string> Permissions,bool CurrentOnly)
{
    internal bool ReviewedOperatingCash=>!Path.EndsWith("/status",StringComparison.Ordinal)&&(Path.StartsWith("crude/indexed/",StringComparison.Ordinal)||Path.StartsWith("lng/cash/",StringComparison.Ordinal));
    // Current-only is an execution restriction, not a declaration that financial inputs are unnecessary.
    public bool NeedsFinancialContext=>
        OpenEtrm.Api.Modules.HostProductModules.Default.AssistantOperations.Select(c=>c.NeedsFinancialContext(this)).FirstOrDefault(v=>v.HasValue) is { } moduleDecision
        ? moduleDecision
        : !CurrentOnly||Page is "lifecycle" or "facility_quantities" or "crude_parcels" or "gas_setup" or "crude_setup" or "blotter" or "blotter_new_future" or "blotter_new_swap" or "blotter_new_option"||
        Page=="interval_curves"||Path=="portfolio/risk/jobs"&&RequiresApproval||
        Path is "market/closes/register"||
        Path is "custom-curves/save" or "custom-curves/publish" or "custom-curves/activation"||ReviewedOperatingCash||
        // A fit and every option booking or event hydrate the frame they name (D550).
        Path=="vol-surfaces/fit"||Page=="options"&&RequiresApproval;
}

internal static class AssistantOperations
{
    public const string Permission="UseAssistantWorkspace";
    public static IReadOnlyList<AssistantOperation> Catalog {get;}=Build();
    static IReadOnlyList<AssistantOperation> Build()
    {
        var result=new List<AssistantOperation>();
        void Add(string page,string permissions,bool current,string reads,string commands="")
        {
            foreach(var (paths,write) in new[]{(reads,false),(commands,true)})
                foreach(var entry in paths.Split(' ',StringSplitOptions.RemoveEmptyEntries))
                {
                    var get=entry.StartsWith('!');var path=get?entry[1..]:entry;
                    var id=path.Replace("/{id:guid}",".id",StringComparison.Ordinal).Replace('/','.')+"_v1";
                    if(result.Any(o=>o.Id==id))id=id[..^3]+"_command_v1";
                    result.Add(new(id,page,get?"GET":"POST",path,write,[..permissions.Split('|',StringSplitOptions.RemoveEmptyEntries)],current));
                }
        }
        Add("curves","ReadMarketData",false,"!workspace/navigation !workspace/catalog !curve-names evaluate history market/dates market/curve-shapes market/input-curve-shapes !analytics/overlays !curve-definitions/catalog curve-definitions/preview !close-sessions/catalog");
        Add("dashboard","ReadMarketData",true,"!dashboard/catalog !dashboard/layout","dashboard/widgets/put dashboard/layout");
        Add("curves","ImportObservations",true,"","corrections");
        Add("curves","ReadMarketData",true,"","market/closes/register");
        Add("custom_curves","ReadMarketData",false,"!custom-curves !custom-curves/activation custom-curves/preview custom-curves/compile custom-curves/format custom-curves/compose custom-curves/effective-preview");
        Add("custom_curves","WriteMarketDefinitions",true,"","custom-curves/save");
        Add("custom_curves","SealMarketDefinitions",true,"","custom-curves/publish custom-curves/activation");
        Add("reference_data","ReadMarketData",false,"!reference/catalog !reference/editor units/convert");
        Add("reference_data","WriteReferenceData",true,"","reference/save");
        Add("reference_data","SealReferenceData",true,"","reference/apply");
        Add("parties","ReadTradeParties|ReadMarketData",false,"parties/catalog");
        Add("parties","WriteTradeParties|ReadMarketData",true,"","parties/save");
        Add("gas_setup","ReadMarketData",false,"!gas-setup/catalog");
        Add("gas_setup","ReadMarketData",true,"gas-setup/validate");
        Add("gas_setup","WriteMarketDefinitions",true,"","gas-setup/save");
        Add("gas_setup","SealMarketDefinitions",true,"","gas-setup/publish");
        Add("crude_setup","ReadMarketData",false,"!crude-setup/catalog crude-setup/preview");
        Add("crude_setup","ReadMarketData",true,"crude-setup/validate");
        Add("crude_setup","WriteMarketDefinitions",true,"","crude-setup/save");
        Add("crude_setup","SealMarketDefinitions",true,"","crude-setup/publish");
        Add("facility_quantities","ReadMarketData|ReadTrades|ReadFacilityQuantities",false,"facilities/quantities/directory facilities/quantities/read");
        Add("facility_quantities","ReadMarketData|ReadTrades|ReadFacilityQuantities|RecordFacilityQuantities",false,"facilities/quantities/preview");
        // The native record handler also checks command-specific limit/adoption capabilities.
        Add("facility_quantities","ReadMarketData|ReadTrades|ReadFacilityQuantities",true,"facilities/quantities/status","facilities/quantities/record");
        // Crude parcels and operational landed costs reuse the exact typed native handlers; page context grants no cost-policy authority.
        Add("crude_parcels","ReadMarketData|ReadTrades",false,"crude/parcels/directory crude/parcels/read");
        Add("crude_parcels","ReadMarketData|ReadTrades|AmendTrade",true,"crude/parcels/preview crude/parcels/status","crude/parcels/record");
        Add("crude_parcels","ReadMarketData|ReadTrades|ReadParcelCosts",false,"crude/parcels/cost-scope/workspace crude/parcels/cost-scope/read crude/parcels/cost-scope/coverage crude/parcels/cost-scope/assessment crude/parcels/cost-scope/statement");
        Add("crude_parcels","ReadMarketData|ReadTrades|ReadParcelCosts",true,"crude/parcels/cost-scope/preview crude/parcels/cost-scope/status","crude/parcels/cost-scope/record");
        Add("physical_operations","ReadMarketData|ReadTrades",false,"physical/operations/directory");
        Add("physical_operations","ReadMarketData|ReadTrades",false,"crude/indexed/read");
        foreach(var kind in new[]{"receipt","determination","document","payment","credit_application","fee_invoice","fee_payment"})
        {
            Add("physical_operations","ReadMarketData|ReadTrades",false,"crude/indexed/"+kind+"/preview");
            Add("physical_operations","AmendTrade|ReadMarketData|ReadTrades",true,"","crude/indexed/"+kind);
        }
        Add("physical_operations","ReadMarketData|ReadTrades",false,"lng/cash/read");
        Add("physical_operations","AmendTrade|ReadMarketData|ReadTrades",true,"lng/cash/status");
        foreach(var kind in new[]{"certificate","determination","document","payment","credit_application"})
        {
            Add("physical_operations","ReadMarketData|ReadTrades",false,"lng/cash/"+kind+"/preview");
            Add("physical_operations","AmendTrade|ReadMarketData|ReadTrades",true,"","lng/cash/"+kind);
        }
        Add("lifecycle","ReadMarketData|ReadTrades",false,"lifecycle/view lifecycle/discover lifecycle/policies/read lifecycle/preview");
        // Product-native handlers select their own write/configuration permissions and
        // first-outcome receipts. Assistant approval never substitutes for either.
        Add("lifecycle","ReadMarketData|ReadTrades",true,"","lifecycle/execute lifecycle/policies/save lifecycle/options/configure lifecycle/swaps/configure lifecycle/swaps/net/configure");
        Add("lifecycle","ReadMarketData|ReadTrades|WriteMarketDefinitions",true,"","lifecycle/futures/policies/save");
        Add("lifecycle","ReadMarketData|ReadTrades|AmendTrade",true,"","lifecycle/futures/adopt");
        Add("lifecycle","ReadMarketData|ReadTrades|ReadGasOwnedHoldings",false,"lifecycle/gas/read lifecycle/gas/setup");
        Add("lifecycle","ReadMarketData|ReadTrades|ReadGasOwnedHoldings",true,"","lifecycle/gas/configure");
        Add("lifecycle","ReadMarketData|ReadTrades|ReadGasOwnedHoldings|ConfigureGasOwnedHoldings",true,"","lifecycle/futures/delivery/configure");
        Add("blotter","ReadGasOperations|ReadMarketData|ReadTrades",false,"gas/operations/read gas/operations/preview");
        Add("blotter","ReadGasOperations|ReadMarketData|ReadTrades",true,"gas/operations/status");
        Add("blotter","ConfigureGasServices|ReadGasOperations|ReadMarketData|ReadTrades",true,"","gas/operations/configure");
        Add("blotter","RecordGasOperations|AmendTrade|ReadGasOperations|ReadMarketData|ReadTrades",true,"","gas/operations/record");
        Add("blotter","ReadMarketData|ReadTrades",false,"gas/quantities/read gas/quantities/history gas/billing/read gas/billing/preview");
        Add("blotter","AmendTrade|ReadMarketData|ReadTrades",true,"gas/billing/status","gas/billing/determine");
        Add("blotter","AmendTrade|ReadMarketData|ReadTrades",true,"gas/quantities/status","gas/quantities/record");
        Add("schedules","ReadMarketData",false,"!schedules !date-schedules date-schedules/preview date-schedules/resolve date-schedules/catalog date-schedules/contracts/preview date-schedules/contracts/resolve schedules/observation-contracts schedules/preview schedules/dates/preview schedules/expression schedules/contracts/preview");
        Add("schedules","WriteMarketDefinitions",true,"","date-schedules/save date-schedules/contracts/save");
        Add("schedules","SealMarketDefinitions",true,"","date-schedules/publish date-schedules/contracts/publish");
        Add("interval_series","ReadMarketData",true,"!interval-series interval-series/latest interval-series/values interval-series/changes");
        Add("interval_series","WriteMarketDefinitions",true,"","interval-series/define");
        Add("interval_series","ImportObservations",true,"","interval-series/revise");
        Add("interval_curves","ReadMarketData",true,"interval-curves/catalog interval-curves/values period-curves/values");
        Add("blotter","ReadTrades|ReadMarketData",false,"trading/directory trading/workspace trading/blotter trading/positions trading/position futures/catalog futures/editor futures/blotter futures/holdings swaps/catalog swaps/editor swaps/quantity-schedule swaps/scheduled-periods swaps/contract-observation-preview swaps/observation-options trade-formats/read");
        Add("blotter_new_future","ReadTrades|ReadMarketData",false,"futures/price");
        Add("blotter_new_swap","ReadTrades|ReadMarketData",false,"swaps/price ");
        // The option ticket reads its listed series. A booking the assistant prepares is a proposal of the Options page, approved by the person (D550).
        Add("blotter_new_option","ReadTrades|ReadMarketData",false,"options/catalog");
        Add("blotter_new_future","RunDealRisk|ReadTrades|ReadMarketData",false,"futures/draft-risk");
        Add("blotter_new_swap","RunDealRisk|ReadTrades|ReadMarketData",false,"swaps/draft-risk");
        // Legacy amendment/scheduled-write previews do not forward an exact context id. They stay closed until
        // their ordinary handlers can preserve the question's pin; typed draft pricing above remains available.
        Add("blotter","BookTrade|ReadTrades|ReadMarketData",true,"","futures/book swaps/book");
        Add("blotter","AmendTrade|ReadTrades|ReadMarketData",true,"","futures/amend swaps/amend trade-formats/save");
        Add("blotter","ReadTrades|ReadMarketData",false,"futures/status swaps/status swaps/settlement/preview swaps/settlement/inspect swaps/settlement/pnl swaps/settlement/net-preview swaps/settlement/status");
        Add("blotter_risk","RunScenario|ReadTrades|ReadMarketData",false,"portfolio/risk/catalog portfolio/risk");
        Add("risk_jobs","RunScenario|ReadTrades|ReadMarketData",true,"!portfolio/risk/jobs !portfolio/risk/jobs/{id:guid}","portfolio/risk/jobs portfolio/risk/jobs/{id:guid}/cancel");
        // The page's full VaR catalog, history and report exceed a tool result; these bounded reads run the same calculation.
        Add("risk_jobs","RunScenario|ReadTrades|ReadMarketData",false,"portfolio/risk/statistical/setup portfolio/risk/parametric/summary portfolio/risk/historical/summary portfolio/risk/historical/sample");
        // A saved P&L report is its owner's sealed result between two dates of its own: the directory, the page's full read
        // (read in parts where it exceeds a tool result) and the bounded summary remain distinct reads (D536).
        // A run and a save stay the person's.
        Add("risk_jobs","RunScenario|ReadTrades|ReadMarketData",true,"!portfolio/pnl/saved !portfolio/pnl/saved/{id:guid} !portfolio/pnl/saved/{id:guid}/summary");
        // Volatility surfaces, their definitions and listed options are read through their pages' own handlers at the turn's
        // context. A fit, a draft definition and an option booking are proposals the person approves, and an
        // installation may close any of them in its assistant settings (D549, D550). Close sweep enrollment and publishing a definition stay the person's.
        Add("vol_surfaces","ReadTrades|ReadMarketData",false,"vol-surfaces/read vol-surfaces/axes vol-surfaces/library");
        Add("vol_surfaces","ReadTrades",true,"!vol-surfaces/sweeps/choices");
        Add("vol_surfaces","PublishMarketData|ReadTrades|ReadMarketData",true,"","vol-surfaces/fit");
        Add("vol_surface_definitions","ReadMarketData",false,"!vol-surface-definitions");
        Add("vol_surface_definitions","WriteMarketDefinitions",true,"","vol-surface-definitions/save");
        // Publishing names a draft, which the read at the turn's context does not show; it stays the person's (D550).
        Add("options","ReadTrades|ReadMarketData",false,"options/listings options/positions options/holding options/strategy/setup options/strategy/analyze");
        // Exercise, assignment, instructions and expiry are Lifecycle actions (lifecycle/execute), not these retired routes.
        Add("options","BookTrade|ReadTrades|ReadMarketData",true,"options/status","options/book");
        foreach(var contribution in OpenEtrm.Api.Modules.HostProductModules.Default.AssistantOperations)
            foreach(var spec in contribution.Operations)
                Add(spec.Page,spec.Permissions,spec.CurrentOnly,spec.Reads,spec.Writes);
        Add("jobs","ReadJobs",true,"!jobs !jobs/pilot-close/catalog !jobs/pilot-close/definition !jobs/pilot-close/results !jobs/lifecycle/{id:guid}");
        Add("jobs","RunJobs",true,"","jobs/create jobs/close-book-risk/create jobs/pilot-close/create jobs/lifecycle/create");
        // Own-job control and infrastructure operations also enforce ownership, exact versions and their distinct
        // capabilities inside the ordinary handlers; proposing one never confers any of those rights.
        Add("jobs","ReadJobs",true,"","jobs/control jobs/update jobs/collection/update infrastructure/availability infrastructure/resolve");
        Add("users_access","ManageAccess|ManageIdentities",true,"!admin","admin/create admin/update");
        Add("settings_ai","ManageModelProviders",true,"!settings/ai/providers !settings/ai/models","settings/ai/providers/terms settings/ai/providers/attest settings/ai/providers/enable settings/ai/providers/disable settings/ai/providers/test settings/ai/models/add settings/ai/models/rename settings/ai/models/price settings/ai/models/withdraw settings/ai/models/edit settings/ai/models/enable settings/ai/models/disable");
        Add("settings_ai","ManageAgents",true,"!settings/ai/agents","settings/ai/agents/create settings/ai/agents/publish settings/ai/agents/retire");
        Add("settings_ai","ReadModelUsage",true,"!settings/ai/usage settings/ai/usage/report","settings/ai/usage/export");
        // The assistant reads its own settings but does not propose changing them: they are the installation's alone (D549).
        Add("settings_ai","ManageAssistantPrompts",true,"!settings/ai/page-prompts !settings/ai/page-settings !settings/ai/ask-view","settings/ai/page-prompts/save");
        // A person reports an issue from whatever page they are on, so these belong to no page of their own.
        // Looking a report up, resending it, giving it up and the workspace policy stay the person's own controls.
        Add(IssueReports.Page,IssueReports.Submit,true,"!issue-reports","issue-reports");
        // A person curates their own desk perspectives from any page, so these belong to no single page.
        // Deletion stays the person's own control in the perspective editor.
        Add(Perspectives.Page,Permission,true,"!perspectives/catalog","perspectives/save perspectives/select");
        return result.AsReadOnly();
    }
    public static AssistantOperation? Find(string id)=>Catalog.SingleOrDefault(o=>o.Id==id);
    // Entry pages share their native catalog and booking handler with the Blotter. These are visibility aliases,
    // not new operations: their identity, canonical page, permissions, temporal policy and approval remain intact.
    public static IEnumerable<AssistantOperation> ForPage(string page)
    {
        ImmutableHashSet<string> shared=page switch
        {
            "physical_operations"=>["physical/operations/directory",..Catalog.Where(o=>o.Path.StartsWith("gas/operations/",StringComparison.Ordinal)||o.Path.StartsWith("gas/billing/",StringComparison.Ordinal)||o.Path.StartsWith("gas/quantities/",StringComparison.Ordinal)||o.Path.StartsWith("crude/operations/",StringComparison.Ordinal)).Select(o=>o.Path)],
            "lifecycle"=>["jobs/lifecycle/create","jobs/lifecycle/{id:guid}"],
            "blotter_new_trade"=>["futures/catalog","swaps/catalog"],
            "blotter_new_future"=>["futures/catalog","futures/book"],
            "blotter_new_swap"=>["swaps/catalog","swaps/quantity-schedule","swaps/scheduled-periods","swaps/contract-observation-preview","swaps/observation-options","swaps/book"],
            _=>[]
        };
        return Catalog.Where(o=>page=="all"||o.Page==page||shared.Contains(o.Path));
    }
    // These ordinary single-transaction commands predate request identities. Approval supplies their missing
    // atomic outcome receipt; every other command keeps its existing request-id protocol.
    public static bool NeedsApprovalReceipt(AssistantOperation operation)=>operation.Path is
        "date-schedules/save" or "date-schedules/publish" or "tou-products/save" or "tou-products/publish" or "trade-formats/save" or "portfolio/risk/jobs/{id:guid}/cancel" or "corrections";
    public static AssistantOperation RequireRead(string id)
    {
        var operation=Find(id)??throw new ToolRefusal("tool_arguments_invalid");
        return !operation.RequiresApproval?operation:throw new ToolRefusal("approval_required");
    }
    private static readonly string[] CrudeCostWritePermissions=["ProposeAccountingPolicy","ApproveAccountingPolicy","EnrollParcelCosts","RecordParcelCosts"];
    // Every permission some operation can require, including command-specific crude cost permissions.
    internal static IEnumerable<string> AllPermissions=>Catalog.SelectMany(o=>o.Permissions).Concat(CrudeCostWritePermissions).Distinct();
    public static bool Permitted(AssistantOperation operation,string[] permissions,JsonObject? body=null)
    {
        if(!operation.Permissions.All(permissions.Contains))return false;
        if(operation.Path is not("crude/parcels/cost-scope/preview" or "crude/parcels/cost-scope/record"))return true;
        if(body is null)return CrudeCostWritePermissions.Any(permissions.Contains);
        var kind=body["command"] is JsonObject cmd&&cmd["kind"] is JsonValue kv&&kv.TryGetValue<string>(out var k)?k:null;
        var required=kind switch
        {
            "propose_book"=>"ProposeAccountingPolicy",
            "accept_book" or "withdraw_book"=>"ApproveAccountingPolicy",
            "enroll"=>"EnrollParcelCosts",
            "adopt_acquisition" or "adopt_freight" or "revise_freight" or "record_determination" or "retain_statement"=>"RecordParcelCosts",
            _=>null
        };
        return required is not null&&permissions.Contains(required);
    }

    // The reason for conflicting roles is recorded as the administrator's own words (D651), so a model is not shown the field
    // and cannot fill it in. A proposal of such roles is refused when approved, and the person gives the reason themselves.
    static bool PersonGiven(string field)=>string.Equals(field,nameof(AdminUpdate.ConflictReason),StringComparison.OrdinalIgnoreCase);
    internal static void RequireNoPersonGivenField(AssistantOperation operation,JsonNode? body)
    {
        if(operation.Path is "admin/create" or "admin/update"&&body is JsonObject fields&&fields.Any(f=>PersonGiven(f.Key)))throw new ToolRefusal("tool_arguments_invalid");
    }

    // Schemas describe the actual handler signature. They do not validate or authorize a business operation;
    // the original handler still binds the request and runs all of its ordinary managed/database checks.
    public static JsonObject Schema(MethodInfo handler)
    {
        var query=new JsonObject();Type? body=null;
        foreach(var parameter in handler.GetParameters())
        {
            var type=parameter.ParameterType;
            if(type==typeof(HttpContext)||type==typeof(CancellationToken)||parameter.GetCustomAttribute<FromServicesAttribute>() is not null)continue;
            if(Simple(type))query[parameter.Name!]=Describe(type,[]);
            else if(!type.IsInterface)body=type;
        }
        return new(){["body"]=body is null?new JsonObject{["type"]="null"}:Describe(body,[]),["parameters"]=query};
    }
    static bool Simple(Type type)=>type.IsPrimitive||type==typeof(string)||type==typeof(Guid)||type==typeof(DateTimeOffset)||type==typeof(DateOnly)||Nullable.GetUnderlyingType(type) is {} inner&&Simple(inner);
    static JsonNode Describe(Type type,ImmutableHashSet<Type> path)
    {
        type=BodyContract(type);
        if(Nullable.GetUnderlyingType(type) is {} nullable)return new JsonObject{["nullable"]=true,["value"]=Describe(nullable,path)};
        if(type==typeof(string)||type==typeof(Guid)||type==typeof(DateOnly)||type==typeof(DateTimeOffset))
            return new JsonObject{["type"]="string",["format"]=type==typeof(Guid)?"uuid":type==typeof(DateOnly)?"date":type==typeof(DateTimeOffset)?"date-time":null};
        if(type==typeof(bool))return new JsonObject{["type"]="boolean"};
        if(type==typeof(ExactDecimal))return new JsonObject{["type"]="string",["format"]="exact-decimal"};
        if(type.IsPrimitive||type==typeof(decimal))return new JsonObject{["type"]="number"};
        if(type.IsEnum)return new JsonObject{["values"]=JsonSerializer.SerializeToNode(Enum.GetNames(type))};
        if(type==typeof(JsonElement)||type==typeof(JsonNode)||path.Contains(type))return new JsonObject{["type"]="object",["contract"]=type.Name};
        if(type.IsArray)return new JsonObject{["type"]="array",["items"]=Describe(type.GetElementType()!,path)};
        var dictionary=type.GetInterfaces().Append(type).FirstOrDefault(t=>t.IsGenericType&&
            (t.GetGenericTypeDefinition()==typeof(IDictionary<,>)||t.GetGenericTypeDefinition()==typeof(IReadOnlyDictionary<,>)));
        if(dictionary is not null)return new JsonObject{["type"]="object",["additionalProperties"]=Describe(dictionary.GetGenericArguments()[1],path.Add(type))};
        if(type.IsGenericType&&type.GetInterfaces().Any(i=>i.IsGenericType&&i.GetGenericTypeDefinition()==typeof(IEnumerable<>)))
            return new JsonObject{["type"]="array",["items"]=Describe(type.GetGenericArguments()[0],path)};
        var properties=new JsonObject();var required=new JsonArray();
        foreach(var property in type.GetProperties().Where(p=>p.GetMethod is not null&&p.GetCustomAttribute<JsonIgnoreAttribute>() is not {Condition:JsonIgnoreCondition.Always}))
        {
            if((type==typeof(AdminCreate)||type==typeof(AdminUpdate))&&PersonGiven(property.Name))continue;
            if(property.GetCustomAttribute<JsonRequiredAttribute>() is not null)required.Add(JsonNamingPolicy.CamelCase.ConvertName(property.Name));
            if(type==typeof(GasOperationPreviewRequest)&&property.Name==nameof(GasOperationPreviewRequest.Details)){
                var variants=new JsonObject();foreach(var entry in GasDeliveryOperationsStore.DetailTypes)variants[entry.Key]=Describe(entry.Value,path.Add(type));
                properties["details"]=new JsonObject{["type"]="object",["discriminator"]="kind",["contracts"]=variants};
            }else if(type==typeof(GasOwnedConfigurationRequest)&&property.Name==nameof(GasOwnedConfigurationRequest.Selection)){
                var variants=new JsonObject();foreach(var command in GasOwnedOperations.ConfigurationCommands)
                    variants[command]=Describe(GasOwnedOperations.SelectionTypes[command],path.Add(type));
                properties["selection"]=new JsonObject{["type"]="object",["discriminator"]="action",["contracts"]=variants};
            }else if(type==typeof(LifecycleActionRequest)&&property.Name==nameof(LifecycleActionRequest.Selection)){
                var variants=new JsonObject
                {
                    ["listed_option"]=Describe(typeof(OptionActionSelection),path.Add(type)),
                    ["financial_swap"]=Describe(typeof(SwapActionSelection),path.Add(type)),
                    ["financial_swap_net"]=Describe(typeof(SwapNetActionSelection),path.Add(type)),
                    ["futures"]=Describe(typeof(FuturesMarginActionSelection),path.Add(type))
                };
                var gas=new JsonObject();foreach(var action in GasOwnedOperations.Commands)
                    gas[action.Key]=Describe(GasOwnedOperations.SelectionTypes[action.Value],path.Add(type));
                variants[GasFuturesDeliveryActions.Handler]=new JsonObject{["type"]="object",["discriminator"]="action",["contracts"]=new JsonObject{
                    ["gas.futures.delivery"]=Describe(typeof(GasFuturesPerformanceSelection),path.Add(type)),
                    ["gas.cash.record_payment"]=Describe(typeof(GasFuturesPaymentSelection),path.Add(type))}};
                variants[GasOwnedOperations.Handler]=new JsonObject{["type"]="object",["discriminator"]="action",["contracts"]=gas};
                variants[GasFuturesReconciliationActions.Handler]=Describe(typeof(GasFuturesQuantityReconciliationSelection),path.Add(type));
                variants[GasFuturesQuantityBatchActions.Handler]=Describe(typeof(GasFuturesQuantityBatchSelection),path.Add(type));
                variants[GasOwnedQuantityReconciliationActions.Handler]=Describe(typeof(GasOwnedQuantityReconciliationSelection),path.Add(type));
                variants[GasQuantityBundleActions.Handler]=Describe(typeof(GasQuantityBundleSelection),path.Add(type));
                variants[GasLoanQuantityReconciliationActions.Handler]=Describe(typeof(GasLoanQuantityReconciliationSelection),path.Add(type));
                variants[GasLoanFeeActions.Handler]=Describe(typeof(GasLoanFeeSelection),path.Add(type));
                variants[GasOperatorQuantityActions.Handler]=Describe(typeof(GasOperatorQuantitySelection),path.Add(type));
                properties["selection"]=new JsonObject{["type"]="object",["discriminator"]="target.handler",["contracts"]=variants};
            }else
            {
                var name=JsonNamingPolicy.CamelCase.ConvertName(property.Name);
                var inheritedPolicy=property.PropertyType==typeof(SideCalendarPolicyInput)&&path.Contains(typeof(SwapScheduledPeriodInput));
                var inheritedCalendar=property.IsDefined(typeof(OpenEtrm.Api.Modules.InheritedSideCalendarAttribute))||
                    property.Name=="Calendar"&&(type==typeof(SwapPaymentInput)||type==typeof(SwapObservationScheduleInput)||
                    type==typeof(SwapPowerScheduleInput)||type==typeof(PpaPaymentInput));
                var description=inheritedPolicy||inheritedCalendar
                    ?new JsonObject{["type"]="null",["description"]="Uses the owning Side calendar policy."}
                    :Describe(property.PropertyType,path.Add(type));
                if(property.GetCustomAttribute<JsonRequiredAttribute>() is null&&
                    property.PropertyType==typeof(SideCalendarPolicyInput)&&!inheritedPolicy&&property.Name!="FeeCalendarPolicy")required.Add(name);
                if(property.PropertyType==typeof(SideCalendarPolicyInput)&&property.Name=="FeeCalendarPolicy")
                    description["requiredWhen"]=type==typeof(PhysicalGasTerms)?"usageFee or usageTariffCode is present":"handlingFee is present";
                if(type==typeof(SideCalendarPolicyInput)&&property.Name==nameof(SideCalendarPolicyInput.Implementation))
                    description["const"]=OpenEtrm.MarketData.Trading.SideCalendarPolicy.Implementation;
                // A workspace read that names no booking catalog is refused, so the contract requires one of its catalogs.
                if(type==typeof(TradingWorkspaceRequest)&&property.Name==nameof(TradingWorkspaceRequest.BookingCatalog))
                {
                    required.Add(name);description["values"]=JsonSerializer.SerializeToNode(TradingBlotter.BookingCatalogs);
                }
                if(!property.PropertyType.IsValueType&&new NullabilityInfoContext().Create(property).ReadState==NullabilityState.Nullable)
                    description["nullable"]=true;
                properties[name]=description;
            }
        }
        var result=new JsonObject{["type"]="object",["properties"]=properties,["contract"]=type.Name,["required"]=required};
        if(type.GetCustomAttribute<JsonUnmappedMemberHandlingAttribute>()?.UnmappedMemberHandling==JsonUnmappedMemberHandling.Disallow)
            result["additionalProperties"]=false;
        return result;
    }
    internal static Type BodyContract(Type type)=>type.IsGenericType&&type.GetGenericTypeDefinition()==typeof(ReviewedCashRequest<>)?type.GetGenericArguments()[0]:type;
}
