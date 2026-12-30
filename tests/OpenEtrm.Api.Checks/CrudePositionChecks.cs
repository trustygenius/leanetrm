using System.Collections.Immutable;
using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;

internal static class CrudePositionChecks
{
 internal static void Run()
 {
  var trade=Guid.NewGuid();var instrument=Guid.NewGuid();var book=Guid.NewGuid();var definition=Guid.NewGuid();
  JsonElement Row(Guid? selectedBook=null,Guid? selectedDefinition=null,int revision=1)=>JsonSerializer.SerializeToElement(new{trade_id=trade,binding_id=instrument,book_id=selectedBook??book,definition_revision_id=selectedDefinition??definition,revision,trade_reference=17});
  ImmutableArray<JsonElement> inventory=[Row()];
  PositionInventory.Require(inventory,[Row()],Missing);
  Reject(inventory,[]);
  Reject(inventory,[Row(),Row()]);
  Reject(inventory,[Row(revision:2)]);
  Reject(inventory,[Row(selectedBook:Guid.NewGuid())]);
  Reject(inventory,[Row(selectedDefinition:Guid.NewGuid())]);
  var reference=Guid.NewGuid();
  var result=ToolResults.Trade(new{head=new{trade_id=trade,revision=1,trade_reference=17},physical=new{reference_catalog_id=reference,grade_code="synthetic_grade"}},"physical_crude",null);
  if(result.Rows!=1||result.Displayed||result.Value["instrumentType"]!.GetValue<string>()!="physical_crude"||
   !result.Access.SequenceEqual(new[]{new ReadAccess("reference_access",reference,"ReadMarketData")}))throw new Exception("Crude agent reads must retain the exact physical source authority.");
  var target=NavigationTargets.Issue(new(AgentTools.Operation("trades.trade_v1"),new TradeArguments(trade,"physical_crude",1)),result.Value,1).Single().Target;
  if(target.Page!="blotter"||target.Selection!["revision"]!.GetValue<int>()!=1||target.Selection["instrumentType"]!.GetValue<string>()!="physical_crude")throw new Exception("Crude tool navigation must reopen the exact retained revision.");
  OneTankManyRevisions();
  Console.WriteLine("PASS crude position completeness: missing, duplicated, revised, moved-book and replaced-source facts refuse before valuation");
 }
 // Two purchases booked under different revisions of the reference data share one tank: 3,000 at 80 and 2,000 at 80 are 400,000.
 private static void OneTankManyRevisions()
 {
  var catalog=Guid.NewGuid();
  CrudePosition Purchase()=>new(JsonSerializer.SerializeToElement(new{trade_id=Guid.NewGuid(),instrument_id=Guid.NewGuid()}),JsonSerializer.SerializeToElement(new{id=catalog}),
   JsonSerializer.SerializeToElement(new{reference_catalog_id=catalog,reference_revision_id=Guid.NewGuid(),quantity_code="synthetic_barrel",currency_code="usd"}));
  ImmutableArray<(CrudePosition Position,Quantity Barrels)> owned=[..new[]{"3000","2000"}.Select(q=>{var p=Purchase();return(p,new Quantity(ExactDecimal.Parse(q),p.Quantity));})];
  var values=owned.Zip(new[]{"240000","160000"}).ToDictionary(p=>(p.First.Position.Trade,p.First.Position.StoreBinding),p=>((string?)p.Second,(string?)null));
  var total=CrudeInventoryStore.Value(owned,values);
  if(total.Value?.ToExactString()!="400000"||total.Barrels?.Amount!=ExactDecimal.Parse("5000")||total.Reason is not null)throw new Exception("One tank must have one total, whichever reference revision each purchase was booked under.");
 }
 private static MarketDataException Missing()=>new("position_facts","Incomplete retained position inventory.");
 private static void Reject(ImmutableArray<JsonElement> inventory,ImmutableArray<JsonElement> rows)
 {
  try{PositionInventory.Require(inventory,rows,Missing);}catch(MarketDataException e)when(e.Code=="position_facts"){return;}
  throw new Exception("Incomplete or conflicting crude facts were admitted.");
 }
}
