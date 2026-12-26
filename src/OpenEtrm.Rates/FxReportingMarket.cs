using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.Rates;

// Endpoint is the rate at a report instant measured from that instant, and DatedEndpoint the rate at the same instant for
// a value discounted by UTC date. An observed table states one rate for a date and is read under Endpoint alone.
public enum FxPnlRateUse { Endpoint=1,Cash,Transfer,DatedEndpoint }
public sealed record FxPnlRateQuery(ReferenceKey Currency,DateTimeOffset At,DateTimeOffset KnownAt,FxPnlRateUse Use);
public sealed record FxReportingLeg(FxForwardQuote? Quote,bool Inverse,FxTableQuote? TableQuote=null);
public sealed class FxReportingRate
{
    public ReferenceKey Source{get;}
    public ReferenceKey Target{get;}
    public DateTimeOffset At{get;}
    public DateTimeOffset KnownAt{get;}
    public SignedRatio Factor{get;}
    public ImmutableArray<FxReportingLeg> Legs{get;}
    private FxReportingRate(ReferenceKey source,ReferenceKey target,DateTimeOffset at,DateTimeOffset knownAt,
        SignedRatio factor,ImmutableArray<FxReportingLeg> legs)
    {Source=source;Target=target;At=at;KnownAt=knownAt;Factor=FxReportingNumerics.Require(factor);Legs=legs;}
    public static FxReportingRate FromQuote(FxForwardQuote quote,bool inverse,DateTimeOffset knownAt)
    {
        if(quote?.Fixing?.Snapshot?.Knowledge is not {} knowledge||quote.Factor.Numerator<=0)
            throw new MarketDataException("fx_rate_context","Supply the complete retained FX quote and its knowledge context.");
        if(!TradingInstant.IsSupported(knownAt)||new[]{quote.Fixing.Snapshot,quote.Bundle.BaseSource,quote.Bundle.QuoteSource}
            .Any(s=>s?.Knowledge is null||s.Knowledge.KnownAt>knownAt)||quote.Fixing.KnownAt>knownAt)
            throw new MarketDataException("fx_bundle_knowledge","Select the reporting cutoff explicitly; every retained bundle input must be eligible by it.");
        var pair=quote.Fixing.Pair;
        return new(inverse?pair.QuoteCurrency:pair.BaseCurrency,inverse?pair.BaseCurrency:pair.QuoteCurrency,
            quote.At,knownAt,inverse?FxReportingNumerics.Divide(new(1,1),quote.Factor):quote.Factor,[new(quote,inverse)]);
    }
    public static FxReportingRate FromTableQuote(FxTableQuote quote,bool inverse,DateTimeOffset at,DateTimeOffset knownAt)
    {
        if(quote is null||quote.Rate.Numerator<=0||!TradingInstant.IsSupported(at)||!TradingInstant.IsSupported(knownAt))
            throw new MarketDataException("fx_rate_context","Supply a positive retained FX table quote and valid UTC timestamps.");
        if(quote.KnownAt>knownAt)
            throw new MarketDataException("fx_bundle_knowledge","Select the reporting cutoff explicitly; the FX table revision must be known by it.");
        return new(inverse?quote.QuoteCurrency:quote.BaseCurrency,inverse?quote.BaseCurrency:quote.QuoteCurrency,
            at,knownAt,inverse?FxReportingNumerics.Divide(new(1,1),quote.Rate):quote.Rate,[new(null,inverse,quote)]);
    }
    public FxReportingRate Then(FxReportingRate next)
    {
        if(next is null||Target!=next.Source||At!=next.At||KnownAt!=next.KnownAt||Legs.Length+next.Legs.Length!=2||Source==next.Target)
            throw new MarketDataException("fx_path","Triangulation requires two explicitly ordered legs with one exact intermediate currency, common value instant and knowledge cutoff.");
        return new(Source,next.Target,At,KnownAt,FxReportingNumerics.Multiply(Factor,next.Factor),Legs.AddRange(next.Legs));
    }
}

// Why a prepared query has no rate. SourceState identifies the retained source the reader had resolved when it failed:
// each leg's fixing day with the close in force there, or that none is. It is null when the reader could not establish it.
public sealed record FxMissingRate(string Code,string Detail,string? SourceState);

// An operation prepares exact endpoint and event-effective rates before this
// consumer runs. Missing entries cannot trigger source discovery or stale carry.
public sealed class FxReportingMarket
{
    public ReferenceKey Currency{get;}
    public string NumericalPolicy{get;}
    public ImmutableDictionary<FxPnlRateQuery,FxReportingRate> Rates{get;}
    public ImmutableDictionary<FxPnlRateQuery,FxMissingRate> Missing{get;}
    public FxReportingMarket(ReferenceKey currency,string numericalPolicy,IEnumerable<KeyValuePair<FxPnlRateQuery,FxReportingRate>> rates,
        IEnumerable<KeyValuePair<FxPnlRateQuery,FxMissingRate>>? missing=null)
    {
        _=ExactMoney.Parse("0",currency);FxReportingNumerics.Select(numericalPolicy);
        if(rates is null)throw new MarketDataException("fx_rate_context","Supply the exact prepared FX selections explicitly.");
        var selected=rates.ToArray();var absent=(missing??[]).ToArray();
        if(selected.Select(p=>p.Key).Distinct().Count()!=selected.Length||selected.Any(p=>p.Key is null||p.Value is null||
            !Enum.IsDefined(p.Key.Use)||p.Key.Currency!=p.Value.Source||currency!=p.Value.Target||p.Key.At!=p.Value.At||p.Key.KnownAt!=p.Value.KnownAt||
            p.Value.Legs.Any(l=>l.Quote is {} quote&&quote.DateBasis!=(p.Key.Use==FxPnlRateUse.DatedEndpoint))))
            throw new MarketDataException("fx_rate_context","Every selected conversion must match one distinct exact currency, instant, purpose, timing basis and knowledge cutoff.");
        // The reporting currency converts at one, so it has no rate to be missing.
        if(absent.Any(p=>p.Key is null||p.Value is null||p.Key.Currency==currency||string.IsNullOrWhiteSpace(p.Value.Code)||string.IsNullOrWhiteSpace(p.Value.Detail)||
                p.Value.SourceState is not null&&string.IsNullOrWhiteSpace(p.Value.SourceState))||
            absent.Select(p=>p.Key).Concat(selected.Select(p=>p.Key)).Distinct().Count()!=absent.Length+selected.Length)
            throw new MarketDataException("fx_rate_context","A query is either one selected conversion or one stated reason it has none.");
        Currency=currency;NumericalPolicy=numericalPolicy;Rates=selected.ToImmutableDictionary();Missing=absent.ToImmutableDictionary();
    }
    public ExactMoney Convert(ExactMoney amount,DateTimeOffset at,DateTimeOffset knownAt,FxPnlRateUse use)
    {
        if(amount is null||!TradingInstant.IsSupported(at)||!TradingInstant.IsSupported(knownAt)||!Enum.IsDefined(use))
            throw new MarketDataException("fx_rate_context","Supply one native amount and its exact effective/knowledge context.");
        if(amount.Currency==Currency)return FxReportingNumerics.Translate(amount,Currency,new(1,1),NumericalPolicy);
        if(!Rates.TryGetValue(new(amount.Currency,at,knownAt,use),out var rate))
            throw new MarketDataException("fx_rate_missing","A required exact currency conversion is unavailable at this effective instant and knowledge cutoff.");
        return FxReportingNumerics.Translate(amount,Currency,rate.Factor,NumericalPolicy);
    }
    // Two cutoffs that both fail to read one instant's rate, for the same reason, from the same retained source state.
    // Whatever that rate is, it is the same rate under both, so an unchanged amount converted at both differs by nothing.
    public bool SameSourceMissing(FxPnlRateQuery first,FxPnlRateQuery second,out FxMissingRate reason)
    {
        reason=null!;
        if(first is null||second is null||(first.Currency,first.At,first.Use)!=(second.Currency,second.At,second.Use)||
            !Missing.TryGetValue(first,out var before)||!Missing.TryGetValue(second,out var after)||
            before.SourceState is null||before.SourceState!=after.SourceState||before.Code!=after.Code)return false;
        reason=after;return true;
    }
}
