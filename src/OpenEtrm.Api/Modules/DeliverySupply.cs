using System.Collections.Immutable;
using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api.Modules;

// The host connects a consumer to authorized delivery evidence in the caller's
// bound trading context. Only the delivering module resolves obligation ownership.
internal sealed record DeliveryRevision(Guid TradeId, Guid ObligationId, Guid Id, string Kind, string Status,
    int Revision, DateTimeOffset EffectiveAt, DateTimeOffset KnownAt, ExactDecimal? Amount);

internal sealed record DeliverySupply(ReferenceKey Point, ReferenceKey Clock, int StartMinute,
    ImmutableArray<DeliveryRevision> Revisions);

internal delegate Task<DeliverySupply> ReadDeliverySupply(
    NpgsqlConnection connection, PreviewDatabase database, Guid definition, string assignment,
    ReferenceKey quantity, DateOnly day, Guid[] obligations, CancellationToken ct);
