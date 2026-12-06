using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Iso;

public enum IsoNodeKind
{
    Hub = 1,
    Zone = 2,
    Interface = 3,
    Aggregate = 4,
    Generator = 5,
    Load = 6,
    Bus = 7,
    ResourceNode = 8,
    TradingHub = 9,
}

public sealed record IsoNetworkModel
{
    public Guid Id { get; }
    public ReferenceRevision Reference { get; }
    public string IsoMarketCode { get; }
    public string ModelCode { get; }
    public DateOnly EffectiveFrom { get; }
    public DateOnly? EffectiveTo { get; }
    public string SourceCode { get; }

    public IsoNetworkModel(Guid id, ReferenceRevision reference, string isoMarketCode, string modelCode,
        DateOnly effectiveFrom, DateOnly? effectiveTo, string sourceCode)
    {
        if (id == Guid.Empty || reference.CatalogId == Guid.Empty || reference.RevisionId == Guid.Empty)
            throw new MarketDataException("iso_network_model", "Supply exact network model and sealed reference identities.");
        if (string.IsNullOrWhiteSpace(isoMarketCode) || string.IsNullOrWhiteSpace(modelCode) || modelCode.Length > 80 ||
            string.IsNullOrWhiteSpace(sourceCode) || sourceCode.Length > 64)
            throw new MarketDataException("iso_network_model", "Supply explicit ISO market, model code, and source code.");
        if (effectiveTo is not null && effectiveTo <= effectiveFrom)
            throw new MarketDataException("iso_network_model", "Network model effective end date must follow effective start date.");
        Id = id;
        Reference = reference;
        IsoMarketCode = isoMarketCode;
        ModelCode = modelCode;
        EffectiveFrom = effectiveFrom;
        EffectiveTo = effectiveTo;
        SourceCode = sourceCode;
    }
}

public sealed record IsoPricingNode
{
    public Guid Id { get; }
    public Guid NetworkModelId { get; }
    public string IsoMarketCode { get; }
    public string ExternalNodeId { get; }
    public string NodeCode { get; }
    public string DisplayName { get; }
    public IsoNodeKind NodeKind { get; }
    public string? SettlementPointType { get; }
    public Guid? ParentZoneNodeId { get; }
    public DateOnly ActiveFrom { get; }
    public DateOnly? ActiveTo { get; }

    public IsoPricingNode(Guid id, Guid networkModelId, string isoMarketCode, string externalNodeId, string nodeCode,
        string displayName, IsoNodeKind nodeKind, string? settlementPointType, Guid? parentZoneNodeId,
        DateOnly activeFrom, DateOnly? activeTo)
    {
        if (id == Guid.Empty || networkModelId == Guid.Empty)
            throw new MarketDataException("iso_pricing_node", "Supply exact pricing node and network model identities.");
        if (string.IsNullOrWhiteSpace(isoMarketCode) || string.IsNullOrWhiteSpace(externalNodeId) || externalNodeId.Length > 80 ||
            string.IsNullOrWhiteSpace(nodeCode) || nodeCode.Length > 80 || string.IsNullOrWhiteSpace(displayName) || displayName.Length > 160)
            throw new MarketDataException("iso_pricing_node", "Supply explicit non-empty ISO node identifiers and display name.");
        if (!Enum.IsDefined(nodeKind))
            throw new MarketDataException("iso_pricing_node", "Choose a supported ISO pricing node kind.");
        if (settlementPointType is not null && !IsoPricingTopology.IsSupportedErcotSettlementPointType(settlementPointType))
            throw new MarketDataException("iso_pricing_node", "Unsupported ERCOT settlement point type.");
        if (parentZoneNodeId == id)
            throw new MarketDataException("iso_pricing_node", "A pricing node cannot reference itself as its parent zone.");
        if (activeTo is not null && activeTo <= activeFrom)
            throw new MarketDataException("iso_pricing_node", "Pricing node active end date must follow active start date.");
        Id = id;
        NetworkModelId = networkModelId;
        IsoMarketCode = isoMarketCode;
        ExternalNodeId = externalNodeId;
        NodeCode = nodeCode;
        DisplayName = displayName;
        NodeKind = nodeKind;
        SettlementPointType = settlementPointType;
        ParentZoneNodeId = parentZoneNodeId;
        ActiveFrom = activeFrom;
        ActiveTo = activeTo;
    }
}

public sealed record IsoNodeRemap
{
    public Guid Id { get; }
    public string IsoMarketCode { get; }
    public Guid RemapGroupId { get; }
    public Guid FromNodeId { get; }
    public Guid ToNodeId { get; }
    public ExactRatio Weight { get; }
    public DateOnly EffectiveDate { get; }
    public string ReasonCode { get; }

    public IsoNodeRemap(Guid id, string isoMarketCode, Guid remapGroupId, Guid fromNodeId, Guid toNodeId,
        ExactRatio weight, DateOnly effectiveDate, string reasonCode)
    {
        if (id == Guid.Empty || remapGroupId == Guid.Empty || fromNodeId == Guid.Empty || toNodeId == Guid.Empty)
            throw new MarketDataException("iso_node_remap", "Supply exact remap, group, source, and target node identities.");
        if (fromNodeId == toNodeId)
            throw new MarketDataException("iso_node_remap", "A node remap cannot target the same node.");
        if (string.IsNullOrWhiteSpace(isoMarketCode) || string.IsNullOrWhiteSpace(reasonCode) || reasonCode.Length > 240)
            throw new MarketDataException("iso_node_remap", "Supply explicit ISO market and remap reason.");
        if (weight is null || weight.Numerator > weight.Denominator)
            throw new MarketDataException("iso_node_remap_weights", "Each node remap weight must be a positive rational fraction at most 1.");
        if (effectiveDate.Year is < 2000 or > 2100)
            throw new MarketDataException("iso_node_remap", "Supply an explicit effective operating date within 2000–2100.");
        Id = id;
        IsoMarketCode = isoMarketCode;
        RemapGroupId = remapGroupId;
        FromNodeId = fromNodeId;
        ToNodeId = toNodeId;
        Weight = weight;
        EffectiveDate = effectiveDate;
        ReasonCode = reasonCode;
    }
}

public sealed record IsoResolvedNodeWeight(Guid NodeId, ExactRatio Weight);

public static class IsoPricingTopology
{
    private static readonly HashSet<string> ErcotHubOrLoadZone = new(StringComparer.Ordinal) { "HU", "SH", "AH", "LZ", "LZ_DC" };
    private static readonly HashSet<string> ErcotResourceNode = new(StringComparer.Ordinal) { "RN", "PCCRN", "LCCRN", "PUN" };

    public static bool IsSupportedErcotSettlementPointType(string? type) =>
        type is not null && (ErcotHubOrLoadZone.Contains(type) || ErcotResourceNode.Contains(type));

    public static bool IsErcotHubOrLoadZone(string? type) => type is not null && ErcotHubOrLoadZone.Contains(type);

    public static bool IsErcotResourceNode(string? type) => type is not null && ErcotResourceNode.Contains(type);

    public static IsoNodeKind ParseNodeKind(string? value) => value switch
    {
        "hub" => IsoNodeKind.Hub,
        "zone" => IsoNodeKind.Zone,
        "interface" => IsoNodeKind.Interface,
        "aggregate" => IsoNodeKind.Aggregate,
        "generator" => IsoNodeKind.Generator,
        "load" => IsoNodeKind.Load,
        "bus" => IsoNodeKind.Bus,
        "resource_node" => IsoNodeKind.ResourceNode,
        "trading_hub" => IsoNodeKind.TradingHub,
        _ => throw new MarketDataException("iso_pricing_node", "Choose a supported ISO pricing node kind.")
    };

    public static string Wire(IsoNodeKind kind) => kind switch
    {
        IsoNodeKind.Hub => "hub",
        IsoNodeKind.Zone => "zone",
        IsoNodeKind.Interface => "interface",
        IsoNodeKind.Aggregate => "aggregate",
        IsoNodeKind.Generator => "generator",
        IsoNodeKind.Load => "load",
        IsoNodeKind.Bus => "bus",
        IsoNodeKind.ResourceNode => "resource_node",
        IsoNodeKind.TradingHub => "trading_hub",
        _ => throw new MarketDataException("iso_pricing_node", "Unsupported ISO pricing node kind.")
    };
}

public static class IsoNodeRemapResolver
{
    public const int MaxChainDepth = 32;

    public static void ValidateGroup(IReadOnlyList<IsoNodeRemap> group)
    {
        if (group is null || group.Count == 0)
            throw new MarketDataException("iso_node_remap_weights", "A node remap group requires at least one target node.");
        var first = group[0];
        if (group.Any(r => r.RemapGroupId != first.RemapGroupId || r.FromNodeId != first.FromNodeId ||
                           r.IsoMarketCode != first.IsoMarketCode || r.EffectiveDate != first.EffectiveDate))
            throw new MarketDataException("iso_node_remap", "Every row in a remap group must share the same group, market, source node, and effective date.");
        if (group.Select(r => r.ToNodeId).Distinct().Count() != group.Count)
            throw new MarketDataException("iso_node_remap", "A remap group cannot repeat the same target node.");
        var total = group[0].Weight;
        for (var i = 1; i < group.Count; i++) total = total.Add(group[i].Weight);
        if (total != ExactRatio.One)
            throw new MarketDataException("iso_node_remap_weights", "Node remap weights within a group must sum to exactly 1.");
    }

    public static ImmutableArray<IsoResolvedNodeWeight> Resolve(Guid nodeId, DateOnly effectiveDate, IReadOnlyList<IsoNodeRemap> remaps)
    {
        if (nodeId == Guid.Empty || effectiveDate.Year is < 2000 or > 2100)
            throw new MarketDataException("iso_node_remap", "Supply a valid node identity and operating date.");
        if (remaps is null || remaps.Count == 0)
            return [new IsoResolvedNodeWeight(nodeId, ExactRatio.One)];

        // Group active remaps (effective_date <= effectiveDate) by FromNodeId; pick the latest effective group per node.
        var activeGroups = remaps
            .Where(r => r.EffectiveDate <= effectiveDate)
            .GroupBy(r => (r.FromNodeId, r.RemapGroupId))
            .Select(g => g.ToArray())
            .ToArray();
        foreach (var g in activeGroups) ValidateGroup(g);

        var latestByFrom = new Dictionary<Guid, IsoNodeRemap[]>();
        foreach (var byNode in activeGroups.GroupBy(g => g[0].FromNodeId))
        {
            var ordered = byNode.OrderByDescending(g => g[0].EffectiveDate).ToArray();
            if (ordered.Length > 1 && ordered[0][0].EffectiveDate == ordered[1][0].EffectiveDate)
                throw new MarketDataException("iso_node_remap", "Ambiguous concurrent node remap groups for the same node and effective date.");
            latestByFrom[byNode.Key] = ordered[0];
        }

        // Memoized O(V + E) DAG resolution preserving exact rational weights, cycle rejection, and chain depth cap.
        var memo = new Dictionary<Guid, (Dictionary<Guid, ExactRatio> Weights, int MaxSubtreeDepth)>();
        var visiting = new HashSet<Guid>();

        (Dictionary<Guid, ExactRatio> Weights, int MaxSubtreeDepth) ResolveSubtree(Guid current, int depth)
        {
            if (depth > MaxChainDepth)
                throw new MarketDataException("iso_node_remap_cycle", "Node remap chain exceeds maximum supported depth.");
            if (memo.TryGetValue(current, out var cached))
            {
                if (depth + cached.MaxSubtreeDepth > MaxChainDepth)
                    throw new MarketDataException("iso_node_remap_cycle", "Node remap chain exceeds maximum supported depth.");
                return cached;
            }
            if (!visiting.Add(current))
                throw new MarketDataException("iso_node_remap_cycle", "Node remap graph contains a cycle.");
            try
            {
                if (!latestByFrom.TryGetValue(current, out var edges))
                {
                    var leaf = (new Dictionary<Guid, ExactRatio> { [current] = ExactRatio.One }, 0);
                    memo[current] = leaf;
                    return leaf;
                }
                var combined = new Dictionary<Guid, ExactRatio>();
                var maxSubtree = 0;
                foreach (var edge in edges)
                {
                    var (childWeights, childDepth) = ResolveSubtree(edge.ToNodeId, depth + 1);
                    if (1 + childDepth > maxSubtree) maxSubtree = 1 + childDepth;
                    if (depth + maxSubtree > MaxChainDepth)
                        throw new MarketDataException("iso_node_remap_cycle", "Node remap chain exceeds maximum supported depth.");
                    foreach (var (targetId, childWeight) in childWeights)
                    {
                        var scaled = edge.Weight.Times(childWeight);
                        combined[targetId] = combined.TryGetValue(targetId, out var existing)
                            ? existing.Add(scaled)
                            : scaled;
                    }
                }
                var resolved = (combined, maxSubtree);
                memo[current] = resolved;
                return resolved;
            }
            finally
            {
                visiting.Remove(current);
            }
        }

        var (terminal, _) = ResolveSubtree(nodeId, 0);
        return [..terminal.OrderBy(kv => kv.Key).Select(kv => new IsoResolvedNodeWeight(kv.Key, kv.Value))];
    }
}
