using System.Collections.Immutable;
using System.Text.Json;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

internal static class PowerSidePresentation
{
    internal static InstrumentSideGroup Operating(OperatingPosition position, ImmutableArray<RetainedSideProgram> programs)
    {
        var members = position.Head.GetProperty("members").EnumerateArray().ToArray();
        if (members.Length != programs.Length) throw RetainedInstrumentSidePresentation.Invalid();
        var labels = ImmutableArray.CreateBuilder<InstrumentSideLabels>();
        var composition = OperatingComposition(position);
        if (composition is not null && composition.Sides.Length != programs.Length) throw RetainedInstrumentSidePresentation.Invalid();
        foreach (var program in programs)
        {
            var selected = members.Where(member => member.GetProperty("slot").GetInt32() == program.Slot).ToArray();
            if (selected.Length != 1 || selected[0].Id("sideId") != program.SideId) throw RetainedInstrumentSidePresentation.Invalid();
            var member = selected[0];
            var name = member.Text("name");
            if (composition is not null)
            {
                if (program.Slot < 0 || program.Slot >= composition.Sides.Length) throw RetainedInstrumentSidePresentation.Invalid();
                var declaration = composition.Sides[program.Slot];
                var direction = RetainedInstrumentSidePresentation.Sign(declaration.Coefficient);
                var delivery = declaration.Kind == "delivery";
                if (name != declaration.Name || RetainedInstrumentSidePresentation.Sign(member.Text("coefficient")) != direction)
                    throw RetainedInstrumentSidePresentation.Invalid();
                var quoteUnit = OperatingSideProgramProof.Require(position, declaration, program.Program);
                var guards = program.Program.Document.Instructions.Where(row => row.Output.Operation == "output_guard").ToArray();
                if (guards.Length == 0 || guards.Any(row => row.Output.Parameters.GetValueOrDefault("lifecycle") != (delivery ? OperatingContractScheduleSource.DeliveryLifecycle : "undue_payment_v1") ||
                    delivery && row.Output.Parameters.GetValueOrDefault("paymentRule") != "not_applicable_delivery_v1" ||
                    !row.Inputs.TryGetValue("amount", out var amount) || amount.Length != 1 ||
                    !program.Program.Document.Roots.Any(root => root.Row == amount[0] && root.Measure == (delivery ? "physical_value" : "contractual_amount"))))
                    throw RetainedInstrumentSidePresentation.Invalid();
                var label = RetainedInstrumentSidePresentation.Label(program.Slot, declaration.Name, delivery ? "Operating-right delivery" : "Operating-right payment", direction, delivery, position.Quantity, position.Currency);
                labels.Add(label with { OverviewSections = label.OverviewSections.Add(OperatingTerms(declaration, quoteUnit)) });
                continue;
            }
            var sign = name switch { "discharging_energy" or "energy_output" or "payment_energy" => 1, "charging_energy" or "fuel_input" or "variable_fee" or "access_fee" => -1, _ => throw RetainedInstrumentSidePresentation.Invalid() };
            if (RetainedInstrumentSidePresentation.Sign(member.Text("coefficient")) != sign) throw RetainedInstrumentSidePresentation.Invalid();
            labels.Add(RetainedInstrumentSidePresentation.Label(program.Slot, name.Replace('_', ' '), "Operating-right " + name.Replace('_', ' '), sign, false, position.Quantity, position.Currency));
        }
        return RetainedInstrumentSidePresentation.Compose(
            position.Binding, position.Quantity, position.Currency, programs,
            [.. programs.Select(program => new RetainedInstrumentSidePresentation.Membership(program.Slot, ExactDecimal.Parse(members.Single(member => member.GetProperty("slot").GetInt32() == program.Slot).Text("coefficient"))))],
            labels.ToImmutable(), "Retained operating-right composition");
    }

    static StructuredPowerCompositionInput? OperatingComposition(OperatingPosition position)
    {
        try
        {
            var plan = position.Head.GetProperty("request").GetProperty("plan");
            var options = TradingJson.Web;
            var valuation = plan.GetProperty("valuation");
            if (!plan.TryGetProperty("composition", out var saved))
            {
                var legacy = valuation.Deserialize<StructuredPowerValuationInput>(options) ?? throw RetainedInstrumentSidePresentation.Invalid();
                StructuredPowerPreview.ValidateValuationProfile(legacy.Perspective, legacy.Measure, legacy.Discounting);
                if (legacy.EnergyPrice is null || legacy.PaymentRule is null || legacy.CurrencyCode != position.Currency.Code || legacy.RightQuantityCode != position.Quantity.Code)
                    throw RetainedInstrumentSidePresentation.Invalid();
                _ = ReferenceLookups.OperatingPayment(legacy.PaymentRule);
                return null;
            }
            if (valuation.ValueKind != JsonValueKind.Null) throw RetainedInstrumentSidePresentation.Invalid();
            var composition = saved.Deserialize<StructuredPowerCompositionInput>(options) ?? throw RetainedInstrumentSidePresentation.Invalid();
            StructuredPowerPreview.ValidateComposition(composition, position.Physical.Text("kind"));
            if (composition.CurrencyCode != position.Currency.Code || composition.RightQuantityCode != position.Quantity.Code)
                throw RetainedInstrumentSidePresentation.Invalid();
            return composition;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or MarketDataException)
        {
            throw RetainedInstrumentSidePresentation.Invalid();
        }
    }

    static InstrumentSideSection OperatingTerms(StructuredPowerOperatingSideInput side, PriceUnit quoteUnit)
    {
        var price = side.Price;
        var values = ImmutableArray.CreateBuilder<InstrumentSideValue>();
        values.Add(new("Side key", side.Key));
        values.Add(new("Quantity source", side.QuantitySource));
        values.Add(new("Side kind", side.Kind));
        values.Add(new("Price policy", price.Mode));
        values.Add(new("Quote", price.QuoteCode));
        values.Add(new("Quote quantity", quoteUnit.Quantity.Code));
        values.Add(new("Quote multiplier", quoteUnit.Multiplier.ToString()));
        if (price.Mode == "fixed" && price.FixedPrice is { } amount && price.CurveCode is null && price.ContractId is null)
            values.Add(new("Fixed price", amount));
        else if (price.Mode == StructuredPowerPreview.GasDayProjection && price.CurveCode is { } fuelCurve &&
            price.FixedPrice is null && price.ContractId is null && side.QuantitySource is "guaranteed_fuel" or "consumption_fuel")
        {
            values.Add(new("Market curve", fuelCurve));
            values.Add(new("Gas day starts", "09:00 Central (America/Chicago)"));
        }
        else if (price.Mode == "selected_contract_flat_v1" && price.FixedPrice is null && price.CurveCode is { } curve && price.ContractId is { } contract)
        {
            values.Add(new("Market curve", curve));
            values.Add(new("Market contract", contract.ToString("D")));
        }
        else throw RetainedInstrumentSidePresentation.Invalid();
        if (side.Kind == "payment")
        {
            var payment = side.PaymentRule!;
            _ = ReferenceLookups.OperatingPayment(payment);
            values.Add(new("Payment policy", payment.Implementation));
            values.Add(new("Payment rule", payment.Rule));
            values.Add(new("Payment days after delivery month", payment.Days!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            values.Add(new("Payment day basis", payment.DayBasis!));
            values.Add(new("Date adjustment", payment.Adjustment));
        }
        else values.Add(new("Payment rule", "Not applicable to delivery"));
        return new("Retained operating Side terms", values.ToImmutable());
    }

    internal static InstrumentSideGroup Rec(RecPosition position, ImmutableArray<RetainedSideProgram> programs)
    {
        var members = position.Head.GetProperty("members").EnumerateArray().ToArray();
        if (programs.Length != 2 || members.Length != 2) throw RetainedInstrumentSidePresentation.Invalid();
        var labels = ImmutableArray.CreateBuilder<InstrumentSideLabels>();
        foreach (var program in programs)
        {
            var selected = members.Where(member => member.GetProperty("slot").GetInt32() == program.Slot).ToArray();
            if (selected.Length != 1 || selected[0].Id("sideId") != program.SideId) throw RetainedInstrumentSidePresentation.Invalid();
            labels.Add(RetainedInstrumentSidePresentation.Label(
                program.Slot, program.Slot == 0 ? "Certificate delivery" : "Consideration",
                program.Slot == 0 ? "Contractual certificate delivery" : "Contractual cash consideration",
                RetainedInstrumentSidePresentation.Sign(selected[0].Text("coefficient")),
                program.Slot == 0, position.Quantity, position.Currency));
        }
        return RetainedInstrumentSidePresentation.Compose(
            position.InstrumentId, position.Quantity, position.Currency, programs,
            [.. programs.Select(program => new RetainedInstrumentSidePresentation.Membership(program.Slot, ExactDecimal.Parse(members.Single(member => member.GetProperty("slot").GetInt32() == program.Slot).Text("coefficient"))))],
            labels.ToImmutable(), "Retained REC forward composition", bindingId: position.Binding);
    }
}
