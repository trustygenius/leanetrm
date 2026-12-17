using System.Collections.Immutable;
using System.Text.Json;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Trading;

internal static class SwapLifecycleScheduleApiChecks
{
    internal static void Run()
    {
        var refRev = new ReferenceRevision(Guid.NewGuid(), Guid.NewGuid());
        var currency = new ReferenceKey(refRev, "usd");
        var quantity = new ReferenceKey(refRev, "mmbtu");
        var unit = new PriceUnit(currency, quantity, ExactDecimal.Parse("1"));
        var occId = Guid.NewGuid();
        var obsKey = new ObservationKey(Guid.NewGuid(), Guid.NewGuid());
        var stateJson = JsonSerializer.SerializeToElement(new
        {
            occurrences = new[]
            {
                new { id = occId, membership_ordinal = 1, delivery_from = "2026-11-01", delivery_to = "2026-12-01" }
            },
            determinations = new object[]
            {
                new
                {
                    id = Guid.NewGuid(),
                    occurrence_id = occId,
                    ordinal = 1,
                    rounded_total = "58.33",
                    exact_numerator = 175,
                    exact_denominator = 3,
                    evidence = new
                    {
                        prices = new[]
                        {
                            new
                            {
                                price = "7/2",
                                unit,
                                state = SchedulePriceState.Actual,
                                lineage = new[] { obsKey }
                            }
                        }
                    }
                },
                new
                {
                    id = Guid.NewGuid(),
                    occurrence_id = occId,
                    ordinal = 2,
                    rounded_total = "68.33",
                    exact_numerator = 205,
                    exact_denominator = 3,
                    evidence = new
                    {
                        resolvedQuantity = "50/3",
                        coefficient = "1",
                        prices = new[]
                        {
                            new
                            {
                                price = "41/10",
                                unit,
                                state = SchedulePriceState.Actual,
                                weight = "1",
                                lineage = new[] { obsKey }
                            }
                        }
                    }
                }
            }
        }, RiskJobs.Json);

        var parsed = SwapStore.DeterminationEvidence(stateJson, currency);
        if (parsed.Length != 1) throw new Exception("Expected one latest determination evidence record per occurrence.");
        var item = parsed[0];
        if (item.MembershipOrdinal != 1 || item.DeliveryFrom != new DateOnly(2026, 11, 1) || item.DeliveryTo != new DateOnly(2026, 12, 1))
            throw new Exception("Occurrence coordinates did not round-trip.");
        if (item.ExactAmount.ToExactString() != "205/3" || item.RoundedAmount.ToExactString() != "68.33")
            throw new Exception("Latest determination exact/rounded totals did not round-trip.");
        if (item.ResolvedQuantity?.ToExactString() != "50/3" || item.Coefficient != ExactDecimal.Parse("1"))
            throw new Exception("Latest determination resolved quantity and coefficient did not round-trip.");
        if (item.Prices.Length != 1 || item.Prices[0].Price.ToExactString() != "4.1" || item.Prices[0].State != SchedulePriceState.Actual ||
            item.Prices[0].Weight != ExactDecimal.Parse("1") || !item.Prices[0].Lineage.SetEquals([obsKey]))
            throw new Exception("Latest determination frozen price, weight and lineage did not round-trip.");

        var defRev = new DefinitionRevision(Guid.NewGuid(), Guid.NewGuid());
        var curveRequest = new CurveRequest(new CurveKey(defRev, "base_forward"), new ContractKey(defRev, Guid.NewGuid()));
        var fixing = new IndexFixing(new ReferenceKey(refRev, "idx"), new ReferenceKey(refRev, "quote"),
            new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 1), new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero),
            new SeriesKey(defRev, Guid.NewGuid()), new ReferenceKey(refRev, "src"), IndexFixing.SupportedImplementation);
        var spread = new UnitPrice(ExactDecimal.Parse("0.25"), unit);
        var projInterval = new ProjectionDelivery(new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 1));
        var termStateJson = JsonSerializer.SerializeToElement(new
        {
            occurrences = new[] { new { id = occId, membership_ordinal = 1, delivery_from = "2026-11-01", delivery_to = "2026-12-01" } },
            determinations = new[]
            {
                new
                {
                    id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "41", exact_numerator = 41, exact_denominator = 1,
                    evidence = new
                    {
                        prices = new[]
                        {
                            new
                            {
                                price = "4.1", unit, state = SchedulePriceState.Actual, weight = "1",
                                lookup = new { market = curveRequest, fixing, projectionInterval = projInterval },
                                contractObservation = (object?)null,
                                spread = new { value = spread.Value, unit = spread.Unit },
                                lineage = new[] { obsKey }
                            }
                        }
                    }
                }
            }
        }, RiskJobs.Json);
        var parsedTerm = SwapStore.DeterminationEvidence(termStateJson, currency).Single().Prices.Single().TermIdentity;
        if (parsedTerm != new SwapDeterminationPriceTermIdentity(curveRequest, fixing, projInterval, null, null, null, spread))
            throw new Exception("Lookup/fixing/spread term identity did not round-trip.");

        // Positive ContractObservationLookup round-trip using the real domain record serialized with RiskJobs.Json (identical to SettlementValue).
        var obsContractKey = new ContractKey(defRev, Guid.NewGuid());
        var obsMarket = new CurveRequest(new CurveKey(defRev, "future"), obsContractKey);
        var obsContract = new MarketContract(obsContractKey, ContractKind.Future, new DateOnly(2026, 12, 1), new DateOnly(2027, 1, 1),
            new DateTimeOffset(2026, 11, 25, 15, 30, 0, TimeSpan.Zero), new ReferenceKey(refRev, "fut_series"));
        var obsQuote = new QuoteSpecification(new ReferenceKey(refRev, "gas_outright"), QuoteKind.Outright, currency, quantity,
            ExactDecimal.Parse("1"), ExactDecimal.Parse("0.001"), ExactDecimal.Parse("0.001"), ExactDecimal.Parse("-1000"), ExactDecimal.Parse("1000"));
        var contractObs = new ContractObservation(2, new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 4),
            new DateTimeOffset(2026, 11, 3, 16, 0, 0, TimeSpan.Zero));
        var obsSeries = new SeriesKey(defRev, Guid.NewGuid());
        var obsLookup = new ContractObservationLookup(obsMarket, obsContract, obsQuote, contractObs,
            contractObs.FixingAt, new ReferenceKey(refRev, "fixture"), obsSeries,
            ObservationRole.DailySettlement, ContractObservationExpiry.RequireLive, ContractObservationLookup.SupportedImplementation);
        obsLookup.Validate();
        var obsStateJson = JsonSerializer.SerializeToElement(new
        {
            occurrences = new[] { new { id = occId, membership_ordinal = 1, delivery_from = "2026-11-01", delivery_to = "2026-12-01" } },
            determinations = new[]
            {
                new
                {
                    id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "13", exact_numerator = 13, exact_denominator = 1,
                    evidence = new
                    {
                        prices = new[]
                        {
                            new
                            {
                                price = "13", unit, state = SchedulePriceState.Actual, weight = "1",
                                lookup = (object?)null,
                                contractObservation = obsLookup,
                                spread = new { value = spread.Value, unit = spread.Unit },
                                lineage = new[] { obsKey }
                            }
                        }
                    }
                }
            }
        }, RiskJobs.Json);
        var parsedObs = SwapStore.DeterminationEvidence(obsStateJson, currency).Single().Prices.Single();
        if (parsedObs.TermIdentity != new SwapDeterminationPriceTermIdentity(null, null, null, obsMarket, contractObs, obsSeries, spread) ||
            parsedObs.Price.ToExactString() != "13" || !parsedObs.Lineage.SetEquals([obsKey]))
            throw new Exception("ContractObservationLookup term identity (market, observation, series, spread) did not round-trip.");

        // Every missing or malformed evidence shape MUST refuse with structured settlement_evidence
        // (including a latest determination missing evidence even when an earlier ordinal had evidence).
        void ExpectInvalid(object[] determinations, object[]? customOccurrences = null)
        {
            var bad = JsonSerializer.SerializeToElement(new
            {
                occurrences = customOccurrences ?? [new { id = occId, membership_ordinal = 0, delivery_from = "2026-11-01", delivery_to = "2026-12-01" }],
                determinations
            }, RiskJobs.Json);
            try { SwapStore.DeterminationEvidence(bad, currency); throw new Exception("Malformed determination evidence must refuse."); }
            catch (MarketDataException e) when (e.Code == "settlement_evidence") { }
        }
        var validPrice = new { price = "1", unit, state = SchedulePriceState.Actual };
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1 }]);
        ExpectInvalid([
            new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { validPrice } } },
            new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 2, rounded_total = "12", exact_numerator = 12, exact_denominator = 1 }
        ]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = "malformed" }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { foo = 1 } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = "malformed" } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = Array.Empty<object>() } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { new { price = "1", unit, state = 99 } } } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { new { price = "1", state = SchedulePriceState.Actual } } } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { new { price = "1", unit = new { bad = true }, state = SchedulePriceState.Actual } } } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { new { unit, state = SchedulePriceState.Actual } } } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { new { price = "not-a-number", unit, state = SchedulePriceState.Actual } } } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { new { price = "1", unit, state = SchedulePriceState.Actual, lineage = "bad" } } } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { new { price = "1", unit, state = SchedulePriceState.Actual, weight = "bad" } } } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { new { price = "1", unit, state = SchedulePriceState.Actual, lookup = "bad" } } } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { new { price = "1", unit, state = SchedulePriceState.Actual, contractObservation = new { bad = true } } } } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { new { price = "1", unit, state = SchedulePriceState.Actual, contractObservation = new { market = new { curve = new { revision = defRev, code = "" }, contract = obsContractKey }, observation = contractObs, series = obsSeries } } } } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { new { price = "1", unit, state = SchedulePriceState.Actual, contractObservation = new { market = obsMarket, observation = contractObs, series = new SeriesKey(defRev, Guid.Empty) } } } } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { new { price = "1", unit, state = SchedulePriceState.Actual, spread = new { value = "bad", unit } } } } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { validPrice }, coefficient = "bad" } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = occId, ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { validPrice }, resolvedQuantity = "bad/0" } }]);
        ExpectInvalid([new { id = Guid.NewGuid(), occurrence_id = Guid.NewGuid(), ordinal = 1, rounded_total = "10", exact_numerator = 10, exact_denominator = 1, evidence = new { prices = new[] { validPrice } } }]);

        Console.WriteLine("PASS swap lifecycle schedule API evidence: latest determination selection, rational prices, term identity, weight/quantity/coefficient and missing/malformed refusals");
    }
}
