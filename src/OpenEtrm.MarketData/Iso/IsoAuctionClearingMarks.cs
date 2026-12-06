using System.Text.RegularExpressions;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Iso;

public enum IsoAuctionKind
{
    Annual = 1,
    Monthly = 2,
    BalanceOfPlanningPeriod = 3,
    LongTerm = 4,
    Seasonal = 5,
    CapacityBra = 6,
    CapacityIncremental = 7,
    CapacityStrip = 8,
    CapacityMonthly = 9,
    CapacitySpot = 10,
}

public enum IsoRightType { Obligation = 1, Option = 2 }

public enum IsoPriceUnitBasis
{
    PerMwHour = 1,
    PerMwPeriod = 2,
    PerMwCalendarDay = 3,
}

public sealed record IsoAuctionDefinition
{
    public Guid Id { get; }
    public string IsoMarketCode { get; }
    public IsoAuctionKind AuctionKind { get; }
    public string AuctionCode { get; }
    public int RoundNumber { get; }
    public DateOnly DeliveryFrom { get; }
    public DateOnly DeliveryTo { get; }
    public DateTimeOffset ClearingKnownAt { get; }
    public string Status { get; }

    public IsoAuctionDefinition(Guid id, string isoMarketCode, IsoAuctionKind auctionKind, string auctionCode,
        int roundNumber, DateOnly deliveryFrom, DateOnly deliveryTo, DateTimeOffset clearingKnownAt, string status)
    {
        if (id == Guid.Empty)
            throw new MarketDataException("iso_auction", "Supply an exact auction identity.");
        if (string.IsNullOrWhiteSpace(isoMarketCode) || string.IsNullOrWhiteSpace(auctionCode) || auctionCode.Length > 80)
            throw new MarketDataException("iso_auction", "Supply explicit ISO market and auction code.");
        if (!Enum.IsDefined(auctionKind) || roundNumber is < 1 or > 64)
            throw new MarketDataException("iso_auction", "Supply a supported auction kind and round number 1–64.");
        if (deliveryTo <= deliveryFrom || deliveryFrom.Year < 2000 || deliveryTo.Year > 2100)
            throw new MarketDataException("iso_auction", "Auction delivery window must be ordered within 2000–2100.");
        if (!TradingInstant.IsSupported(clearingKnownAt))
            throw new MarketDataException("iso_auction", "Supply a supported UTC clearing knowledge instant.");
        if (status is not ("scheduled" or "cleared" or "finalized" or "cancelled"))
            throw new MarketDataException("iso_auction", "Choose a supported auction status.");
        Id = id;
        IsoMarketCode = isoMarketCode;
        AuctionKind = auctionKind;
        AuctionCode = auctionCode;
        RoundNumber = roundNumber;
        DeliveryFrom = deliveryFrom;
        DeliveryTo = deliveryTo;
        ClearingKnownAt = clearingKnownAt;
        Status = status;
    }
}

public sealed record IsoAuctionClearingPrice
{
    private static readonly Regex Sha256Pattern = new(@"^[0-9a-f]{64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public Guid Id { get; }
    public Guid AuctionId { get; }
    public string TouClassCode { get; }
    public IsoRightType RightType { get; }
    public Guid? NodeId { get; }
    public Guid? SourceNodeId { get; }
    public Guid? SinkNodeId { get; }
    public ExactDecimal ClearingPrice { get; }
    public IsoPriceUnitBasis PriceUnitBasis { get; }
    public ReferenceKey Currency { get; }
    public string ProvenanceKind { get; }
    public string DocumentSha256 { get; }

    public IsoAuctionClearingPrice(
        Guid id,
        Guid auctionId,
        string touClassCode,
        IsoRightType rightType,
        Guid? nodeId,
        Guid? sourceNodeId,
        Guid? sinkNodeId,
        ExactDecimal clearingPrice,
        IsoPriceUnitBasis priceUnitBasis,
        ReferenceKey currency,
        string provenanceKind,
        string documentSha256)
    {
        if (id == Guid.Empty || auctionId == Guid.Empty)
            throw new MarketDataException("iso_auction_mark", "Supply exact clearing price and auction identities.");
        if (string.IsNullOrWhiteSpace(touClassCode) || touClassCode.Length > 64)
            throw new MarketDataException("iso_auction_mark", "Supply an explicit TOU class code.");
        if (!Enum.IsDefined(rightType) || !Enum.IsDefined(priceUnitBasis))
            throw new MarketDataException("iso_auction_mark", "Supply explicit supported right type and price unit basis.");
        if (rightType == IsoRightType.Obligation)
        {
            if (nodeId is null || nodeId == Guid.Empty || sourceNodeId is not null || sinkNodeId is not null)
                throw new MarketDataException("iso_auction_mark", "Obligation auction clearing prices must specify one pricing node only.");
        }
        else
        {
            if (nodeId is not null || sourceNodeId is null || sourceNodeId == Guid.Empty ||
                sinkNodeId is null || sinkNodeId == Guid.Empty || sourceNodeId == sinkNodeId)
                throw new MarketDataException("iso_auction_mark", "Option auction clearing prices must specify distinct source and sink nodes.");
        }
        if (currency.Revision.CatalogId == Guid.Empty || currency.Revision.RevisionId == Guid.Empty || string.IsNullOrWhiteSpace(currency.Code))
            throw new MarketDataException("iso_auction_mark", "Supply an exact currency reference.");
        if (provenanceKind is not ("OfficialIsoApi" or "OperatorRetainedFile" or "SyntheticFixture"))
            throw new MarketDataException("iso_auction_mark", "Supply an explicit supported provenance kind.");
        if (string.IsNullOrWhiteSpace(documentSha256) || !Sha256Pattern.IsMatch(documentSha256))
            throw new MarketDataException("iso_auction_mark", "Supply a 64-character lowercase SHA-256 document digest.");

        Id = id;
        AuctionId = auctionId;
        TouClassCode = touClassCode;
        RightType = rightType;
        NodeId = nodeId;
        SourceNodeId = sourceNodeId;
        SinkNodeId = sinkNodeId;
        ClearingPrice = clearingPrice;
        PriceUnitBasis = priceUnitBasis;
        Currency = currency;
        ProvenanceKind = provenanceKind;
        DocumentSha256 = documentSha256;
    }
}

public static class IsoAuctionMarkNormalizer
{
    public static IsoAuctionKind ParseAuctionKind(string? value) => value switch
    {
        "annual" => IsoAuctionKind.Annual,
        "monthly" => IsoAuctionKind.Monthly,
        "balance_of_planning_period" => IsoAuctionKind.BalanceOfPlanningPeriod,
        "long_term" => IsoAuctionKind.LongTerm,
        "seasonal" => IsoAuctionKind.Seasonal,
        "capacity_bra" => IsoAuctionKind.CapacityBra,
        "capacity_incremental" => IsoAuctionKind.CapacityIncremental,
        "capacity_strip" => IsoAuctionKind.CapacityStrip,
        "capacity_monthly" => IsoAuctionKind.CapacityMonthly,
        "capacity_spot" => IsoAuctionKind.CapacitySpot,
        _ => throw new MarketDataException("iso_auction", "Choose a supported ISO auction kind.")
    };

    public static string Wire(IsoAuctionKind kind) => kind switch
    {
        IsoAuctionKind.Annual => "annual",
        IsoAuctionKind.Monthly => "monthly",
        IsoAuctionKind.BalanceOfPlanningPeriod => "balance_of_planning_period",
        IsoAuctionKind.LongTerm => "long_term",
        IsoAuctionKind.Seasonal => "seasonal",
        IsoAuctionKind.CapacityBra => "capacity_bra",
        IsoAuctionKind.CapacityIncremental => "capacity_incremental",
        IsoAuctionKind.CapacityStrip => "capacity_strip",
        IsoAuctionKind.CapacityMonthly => "capacity_monthly",
        IsoAuctionKind.CapacitySpot => "capacity_spot",
        _ => throw new MarketDataException("iso_auction", "Unsupported ISO auction kind.")
    };

    public static IsoRightType ParseRightType(string? value) => value switch
    {
        "obligation" => IsoRightType.Obligation,
        "option" => IsoRightType.Option,
        _ => throw new MarketDataException("iso_auction_mark", "Choose obligation or option.")
    };

    public static string Wire(IsoRightType value) => value switch
    {
        IsoRightType.Obligation => "obligation",
        IsoRightType.Option => "option",
        _ => throw new MarketDataException("iso_auction_mark", "Unsupported right type.")
    };

    public static IsoPriceUnitBasis ParsePriceUnitBasis(string? value) => value switch
    {
        "per_mw_hour" => IsoPriceUnitBasis.PerMwHour,
        "per_mw_period" => IsoPriceUnitBasis.PerMwPeriod,
        "per_mw_calendar_day" => IsoPriceUnitBasis.PerMwCalendarDay,
        _ => throw new MarketDataException("iso_price_unit_basis", "Choose a supported price unit basis (per MW-hour, per MW-period, or per MW-calendar day).")
    };

    public static string Wire(IsoPriceUnitBasis value) => value switch
    {
        IsoPriceUnitBasis.PerMwHour => "per_mw_hour",
        IsoPriceUnitBasis.PerMwPeriod => "per_mw_period",
        IsoPriceUnitBasis.PerMwCalendarDay => "per_mw_calendar_day",
        _ => throw new MarketDataException("iso_price_unit_basis", "Unsupported price unit basis.")
    };

    public static ExactUnitPrice NormalizeToHourlyRate(
        IsoMarketContract market,
        IsoAuctionClearingPrice mark,
        IsoAuctionDefinition auction,
        PowerClock clock,
        TimeOfUse touMask,
        DateOnly[] holidays,
        PriceUnit energyPriceUnit)
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(mark);
        ArgumentNullException.ThrowIfNull(auction);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(touMask);
        ArgumentNullException.ThrowIfNull(holidays);
        ArgumentNullException.ThrowIfNull(energyPriceUnit);

        if (auction.IsoMarketCode != market.Code)
            throw new MarketDataException("iso_auction", "Auction ISO market does not match the selected ISO market contract.");
        if (mark.AuctionId != auction.Id)
            throw new MarketDataException("iso_auction_mark", "Clearing price does not belong to the selected auction.");
        if (mark.RightType == IsoRightType.Option && !market.FtrSupportsOptions)
            throw new MarketDataException("iso_option_unsupported", $"ISO market '{market.Name}' does not admit option clearing prices.");
        if (mark.Currency != market.Currency || energyPriceUnit.Currency != market.Currency ||
            energyPriceUnit.Quantity != market.EnergyQuantity || energyPriceUnit.Multiplier != ExactDecimal.Parse("1"))
            throw new MarketDataException("iso_auction_mark", "Auction clearing price currency and energy price unit must match the ISO market contract with multiplier 1.");

        var raw = ExactUnitPrice.FromPrice(new UnitPrice(mark.ClearingPrice, energyPriceUnit));
        return mark.PriceUnitBasis switch
        {
            IsoPriceUnitBasis.PerMwHour => raw,
            IsoPriceUnitBasis.PerMwPeriod => DivideByEligibleHours(raw, market, auction, clock, touMask, holidays),
            IsoPriceUnitBasis.PerMwCalendarDay => ScaleByCalendarDaysOverEligibleHours(raw, market, auction, clock, touMask, holidays),
            _ => throw new MarketDataException("iso_price_unit_basis", "Unsupported price unit basis.")
        };
    }

    public static ExactUnitPrice ComputeObligationPathClearingRate(
        IsoMarketContract market,
        IsoAuctionClearingPrice sourceMark,
        IsoAuctionClearingPrice sinkMark,
        IsoAuctionDefinition auction,
        PowerClock clock,
        TimeOfUse touMask,
        DateOnly[] holidays,
        PriceUnit energyPriceUnit)
    {
        if (sourceMark.RightType != IsoRightType.Obligation || sinkMark.RightType != IsoRightType.Obligation)
            throw new MarketDataException("iso_auction_mark", "Nodal obligation path clearing requires two obligation marks.");
        if (sourceMark.TouClassCode != sinkMark.TouClassCode)
            throw new MarketDataException("iso_auction_mark", "Source and sink clearing marks must share the exact TOU class.");
        if (sourceMark.NodeId == sinkMark.NodeId)
            throw new MarketDataException("iso_auction_mark", "Source and sink nodes must be distinct.");

        var srcRate = NormalizeToHourlyRate(market, sourceMark, auction, clock, touMask, holidays, energyPriceUnit);
        var sinkRate = NormalizeToHourlyRate(market, sinkMark, auction, clock, touMask, holidays, energyPriceUnit);
        var diff = sinkRate.Subtract(srcRate);
        return market.CongestionPayoffSign == 1 ? diff : diff.Scale(ExactDecimal.Parse("-1"));
    }

    public static ExactMoney ComputePeriodValue(ExactUnitPrice hourlyRate, int eligibleHours, ExactDecimal mwQuantity)
    {
        ArgumentNullException.ThrowIfNull(hourlyRate);
        if (eligibleHours < 0)
            throw new MarketDataException("iso_auction_mark", "Eligible hours cannot be negative.");
        if (eligibleHours == 0)
            return ExactMoney.Zero(hourlyRate.Unit.Currency);
        var totalMwh = mwQuantity * ExactDecimal.Parse(eligibleHours.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return hourlyRate.ExactTimes(new Quantity(totalMwh, hourlyRate.Unit.Quantity));
    }

    private static ExactUnitPrice DivideByEligibleHours(ExactUnitPrice raw, IsoMarketContract market, IsoAuctionDefinition auction,
        PowerClock clock, TimeOfUse touMask, DateOnly[] holidays)
    {
        var eligibleHours = market.CountEligibleTouHours(auction.DeliveryFrom, auction.DeliveryTo, clock, touMask, holidays);
        if (eligibleHours <= 0)
            throw new MarketDataException("iso_auction_mark", "Auction delivery window contains zero eligible TOU hours.");
        return raw.Divide(eligibleHours);
    }

    private static ExactUnitPrice ScaleByCalendarDaysOverEligibleHours(ExactUnitPrice raw, IsoMarketContract market, IsoAuctionDefinition auction,
        PowerClock clock, TimeOfUse touMask, DateOnly[] holidays)
    {
        var calendarDays = auction.DeliveryTo.DayNumber - auction.DeliveryFrom.DayNumber;
        var eligibleHours = market.CountEligibleTouHours(auction.DeliveryFrom, auction.DeliveryTo, clock, touMask, holidays);
        if (calendarDays <= 0 || eligibleHours <= 0)
            throw new MarketDataException("iso_auction_mark", "Auction delivery window must contain positive calendar days and eligible TOU hours.");
        return raw.ScaleFraction(calendarDays, eligibleHours);
    }
}
