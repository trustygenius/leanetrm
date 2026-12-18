using System.Text.Json;
using System.Collections.Immutable;
using OpenEtrm.Api;
using OpenEtrm.Api.Presentation;
using OpenEtrm.MarketData;

internal static class AmountJsonChecks
{
 public static void Run()
 {
  var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);options.Converters.Add(new ExactDecimalJsonConverter());
  var revision=new ReferenceRevision(Guid.NewGuid(),Guid.NewGuid());var key=new ReferenceKey(revision,"energy_quantity");
  var amount=new Quantity(ExactDecimal.Parse("12345678901234567890.123456789012345678"),key);
  var json=JsonSerializer.SerializeToElement(amount,options);
  if(json.GetProperty("amount").GetString()!=amount.Amount.ToString() || json.GetProperty("specification").GetProperty("code").GetString()!=key.Code)
   throw new Exception("The amount wire contract lost exact digits or its quantity specification.");
  if(JsonSerializer.Deserialize<ExactDecimal>("\"1.25\"",options)!=ExactDecimal.Parse("1.25"))throw new Exception("Lost decimal input.");
  try{JsonSerializer.Deserialize<ExactDecimal>("1.25",options);throw new Exception("Accepted an untyped JSON number.");}catch(JsonException){}
  if(DealAmountFormat.Default.Money!=3)throw new Exception("Final money display must default to three places.");
  var displays=JsonSerializer.Deserialize<System.Collections.Immutable.ImmutableArray<DisplayNumberRequest>>("""
   [{"value":"1000","decimalPlaces":3,"tick":null,"trimTrailingZeros":true},
    {"value":"0.95","decimalPlaces":6,"tick":null,"trimTrailingZeros":true},
    {"value":"3.1","decimalPlaces":4,"tick":"0.025","trimTrailingZeros":true},
    {"value":"12345678901234567890.1255","decimalPlaces":3,"tick":null,"trimTrailingZeros":false}]
   """,options);
  if(!UnitOperations.Display(displays).SequenceEqual(new[]{"1,000","0.95","3.100","12,345,678,901,234,567,890.126"}))
   throw new Exception("Compact noncash display must preserve tick places and exact three-place money rounding.");
  Console.WriteLine("PASS money defaults to three places, noncash display is compact and futures retain tick places");
  StickyMoneynessDisplayChecks();
  SwapSettlementCurrencyDisplayChecks();
  Console.WriteLine("PASS typed amounts retain exact canonical decimals and exact unit references in JSON");
  var catalog=new UnitCatalogData(revision,new Dictionary<string,ImmutableArray<JsonElement>>{
   ["units"]=[JsonSerializer.SerializeToElement(new{code="energy",dimension_code="energy_dimension",symbol="old symbol"})],
   ["unit_conversions"]=[],
   ["quantity_specifications"]=[JsonSerializer.SerializeToElement(new{code="energy_quantity",commodity_code="power",basis_code="delivery",unit_code="energy",dimension_code="energy_dimension"})]
  }.ToImmutableDictionary());
  var labels=new ReferenceDisplayData(revision,new(revision.CatalogId,Guid.NewGuid()),1,new Dictionary<string,ImmutableArray<JsonElement>>{
   ["units"]=[JsonSerializer.SerializeToElement(new{code="energy",symbol="MWh"})]
  }.ToImmutableDictionary());
  var converted=JsonSerializer.SerializeToElement(UnitOperations.Convert(catalog,new("2","energy_quantity","energy_quantity",null,null),labels),options);
  if(converted.GetProperty("formatted").GetString()!="2 MWh"||converted.GetProperty("value").GetString()!="2"||
   converted.GetProperty("target").GetProperty("revision").GetProperty("revisionId").GetGuid()!=revision.RevisionId)
   throw new Exception("Applied unit labels must change formatting while preserving the exact quantity and original reference identity.");
  try{UnitOperations.Convert(catalog,new("2","energy_quantity","energy_quantity",null,null),labels with{SourceRevision=new(revision.CatalogId,Guid.NewGuid())});throw new Exception("Accepted mismatched unit display revision.");}
  catch(MarketDataException e)when(e.Code=="reference_display"){}
  Console.WriteLine("PASS applied unit metadata changes formatting only, retaining exact quantity identity and value");
  var referenceRow=ReferenceJson.PreserveNumericLexemes("""
   {"code":"point","latitude":41.123456789012345678,"longitude":-87.987654321098765432,"ordinal":2,"is_business_day":true,"missing":null}
   """);
  if(referenceRow.GetProperty("latitude").GetString()!="41.123456789012345678"||referenceRow.GetProperty("longitude").GetString()!="-87.987654321098765432"||
     referenceRow.GetProperty("ordinal").GetInt32()!=2||!referenceRow.GetProperty("is_business_day").GetBoolean()||referenceRow.GetProperty("missing").ValueKind!=JsonValueKind.Null)
   throw new Exception("Reference presentation must preserve exact numeric lexemes, ordinal ordering, booleans and nulls.");
  Console.WriteLine("PASS common API reference transport preserves numeric lexemes");
 }

 private static void StickyMoneynessDisplayChecks()
 {
  static void Expect(string actual,string expected,string label)
  {
   if(actual!=expected)throw new Exception($"{label}: expected '{expected}', got '{actual}'.");
  }
  static void Reject(string code,Action work,string label)
  {
   try{work();}
   catch(MarketDataException error)when(error.Code==code){return;}
   throw new Exception($"{label}: expected MarketDataException '{code}'.");
  }

  // Real sticky-moneyness P&L explain values: 30-fractional-digit LatticeDecimal vols / smile slide,
  // large-numerator/denominator Greek rationals, and one-day model decay.
  var wideDen=System.Numerics.BigInteger.Pow(10,160)+7;
  var wideNum=wideDen*123456+wideDen*6789/10000;
  var wideRational=$"{wideNum.ToString(System.Globalization.CultureInfo.InvariantCulture)}/{wideDen.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
  if(wideRational.Length<=256)throw new Exception($"Test fixture must exceed 256 chars; got {wideRational.Length}.");

  var max4096=(System.Numerics.BigInteger.One<<4096)-1;
  var max4096Text=max4096.ToString(System.Globalization.CultureInfo.InvariantCulture);
  var negativeMaxRatio=$"-{max4096Text}/{max4096Text}";
  if(negativeMaxRatio.Length!=2470)throw new Exception($"Expected 2470-char 4096-bit rational boundary, got {negativeMaxRatio.Length}.");

  var requests=ImmutableArray.Create(
   new DisplayNumberRequest("0.000175481938913519679966531929",6,null,true),
   new DisplayNumberRequest("-0.000175481938913519679966531929",6,null,true),
   new DisplayNumberRequest("0.549812345678901234567890123456",6,null,true),
   new DisplayNumberRequest("0.000174500000000000000000000000",6,null,true),
   new DisplayNumberRequest("0.000174500000000000000000000001",6,null,true),
   new DisplayNumberRequest("0.000175500000000000000000000000",6,null,true),
   new DisplayNumberRequest("-0.000174500000000000000000000001",6,null,true),
   new DisplayNumberRequest("-0.000000000000000000000000000001",6,null,true),
   new DisplayNumberRequest("-0.000000000000000000000000000000",3,null,false),
   new DisplayNumberRequest("0.400000000000000000000000000000",6,null,true),
   new DisplayNumberRequest("111559817144503455859/497000000000000000",3,null,false),
   new DisplayNumberRequest("-4500188209039799630727950060251926939852123/200000000000000000000000000000000000000000",3,null,false),
   new DisplayNumberRequest("-1836.68237404654315",3,null,false),
   new DisplayNumberRequest(wideRational,3,null,false),
   new DisplayNumberRequest(negativeMaxRatio,3,null,false));

  var formatted=UnitOperations.Display(requests);
  var expected=new[]{
   "0.000175",
   "-0.000175",
   "0.549812",
   "0.000174",
   "0.000175",
   "0.000176",
   "-0.000175",
   "0",
   "0.000",
   "0.4",
   "224.466",
   "-22.501",
   "-1,836.682",
   "123,456.679",
   "-1.000"};
  for(var i=0;i<expected.Length;i++)Expect(formatted[i],expected[i],$"display[{i}] ({requests[i].Value})");

  // Exact 4096-bit boundary enforcement on both rationals and plain decimals.
  var over4096=(System.Numerics.BigInteger.One<<4096).ToString(System.Globalization.CultureInfo.InvariantCulture);
  Reject("numeric_range",()=>UnitOperations.Display([new($"{over4096}/1",3,null,false)]),"4097-bit rational numerator");
  Reject("numeric_range",()=>UnitOperations.Display([new($"1/{over4096}",3,null,false)]),"4097-bit rational denominator");
  Reject("numeric_range",()=>UnitOperations.Display([new("0."+new string('0',1233)+"1",6,null,true)]),"1234-fractional-digit decimal exceeds 4096-bit denominator");
  Reject("numeric_format",()=>UnitOperations.Display([new(new string('9',2471),3,null,false)]),"oversized input length");

  // Non-canonical and malformed inputs remain strictly rejected.
  foreach(var invalid in new[]{""," 1","1 ","1\n","+1","01","-01","1.",".5","1e5","1,000","1/0","1/02","+1/2","01/2","1/2/3","1/2\n"})
   Reject("numeric_format",()=>UnitOperations.Display([new(invalid,3,null,false)]),$"invalid display input '{invalid}'");

  Console.WriteLine("PASS UnitOperations.Display formats >18-digit decimals and large exact rationals up to 4096 bits with exact half-to-even rounding");
 }

 private static void SwapSettlementCurrencyDisplayChecks()
 {
  var requests=ImmutableArray.Create(
   new DisplayNumberRequest("111559817144503455859/497000000000000000",2,null,false),
   new DisplayNumberRequest("-4500188209039799630727950060251926939852123/200000000000000000000000000000000000000000",2,null,false),
   new DisplayNumberRequest("-1836.68237404654315",2,null,false),
   new DisplayNumberRequest("12345.67890123456789",2,null,false),
   new DisplayNumberRequest("-1/3",2,null,false),
   new DisplayNumberRequest("-1/1000",2,null,false),
   new DisplayNumberRequest("2.005",2,null,false),
   new DisplayNumberRequest("2.015",2,null,false),
   new DisplayNumberRequest("-2.005",2,null,false),
   new DisplayNumberRequest("-2.015",2,null,false),
   new DisplayNumberRequest("5/200",2,null,false),
   new DisplayNumberRequest("7/200",2,null,false),
   new DisplayNumberRequest("-1000",2,null,false),
   new DisplayNumberRequest("0",2,null,false),
   new DisplayNumberRequest("2469/2",0,null,false),
   new DisplayNumberRequest("-2467/2",0,null,false),
   new DisplayNumberRequest("1234.6",0,null,false));
  var formatted=UnitOperations.Display(requests);
  var expected=new[]{
   "224.47","-22.50","-1,836.68","12,345.68","-0.33","0.00",
   "2.00","2.02","-2.00","-2.02","0.02","0.04","-1,000.00","0.00",
   "1,234","-1,234","1,235"};
  for(var i=0;i<expected.Length;i++)
   if(formatted[i]!=expected[i])throw new Exception($"settlement display[{i}] ({requests[i].Value} @ {requests[i].DecimalPlaces}dp): expected '{expected[i]}', got '{formatted[i]}'.");
  Console.WriteLine("PASS UnitOperations.Display formats swap settlement fractions, 15-decimal values, negatives and ties-to-even at currency precision");
 }
}
