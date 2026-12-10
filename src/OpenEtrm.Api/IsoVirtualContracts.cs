using System.Text.Json.Serialization;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IsoVirtualSlotInput(
    string HourStartUtc,
    string HourEndUtc,
    int HourBeginning,
    int DstOccurrence,
    string ClearedMw,
    string ClearedDaPrice,
    string? ClearedDaSourcePrice = null,
    string? ClearedDaSinkPrice = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IsoVirtualCurveInput(
    string CurveCode,
    Guid ContractId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IsoVirtualCurvesInput(
    IsoVirtualCurveInput? RtNodeCurve = null,
    IsoVirtualCurveInput? RtSinkCurve = null,
    IsoVirtualCurveInput? RtSourceCurve = null,
    IsoVirtualCurveInput? RtSinkLossCurve = null,
    IsoVirtualCurveInput? RtSourceLossCurve = null,
    IsoVirtualCurveInput? DartSpreadCurve = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BookIsoVirtualRequest(
    Guid RequestId,
    Guid? SnapshotId,
    Guid? TradeId,
    Guid BookId,
    Guid? DefinitionRevisionId,
    Guid? IsoReferenceCatalogId,
    Guid? IsoReferenceRevisionId,
    string IsoMarketCode,
    Guid IsoAccountId,
    string OperatingDate,
    string VirtualKind,
    Guid SourceNodeId,
    Guid? SinkNodeId,
    string SettlementPolicy,
    string RtSourcePolicy,
    string ValuationPolicy,
    string PaymentAtUtc,
    string TradeDate,
    Guid LegalEntityId,
    int LegalEntityRevision,
    Guid CounterpartyId,
    int CounterpartyRevision,
    IsoVirtualSlotInput[] Slots,
    IsoVirtualCurvesInput? Curves = null,
    string? QuantityScale = null,
    string? ExternalStripId = null,
    string? Memo = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ImportIsoVirtualAwardsRequest(
    Guid RequestId,
    Guid? IsoReferenceCatalogId,
    Guid? IsoReferenceRevisionId,
    string IsoMarketCode,
    string ProvenanceKind,
    string FileFormat,
    string FileContent,
    Guid? NetworkModelId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BookStagedVirtualStripSelection(
    Guid BatchId,
    string StripKey,
    Guid AccountMappingId,
    IsoVirtualCurvesInput? Curves = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BookStagedIsoVirtualAwardsRequest(
    Guid RequestId,
    Guid? SnapshotId,
    Guid? DefinitionRevisionId,
    string TradeDate,
    string PaymentAtUtc,
    BookStagedVirtualStripSelection[] Strips,
    string? Memo = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RecordIsoVirtualDeterminationRequest(
    Guid RequestId,
    Guid? SnapshotId,
    Guid TradeId,
    string? DeterminedAtUtc = null);
