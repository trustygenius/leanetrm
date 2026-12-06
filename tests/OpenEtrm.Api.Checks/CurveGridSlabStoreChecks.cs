using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Npgsql;
using OpenEtrm.Api;
using OpenEtrm.Api.Presentation;
using OpenEtrm.MarketData;

internal static class CurveGridSlabStoreChecks
{
    public static void Run()
    {
        CheckTypedObservationRowJsonWireParity();
        CheckStoreNullArgumentGuards();
        Console.WriteLine("PASS p48b api checks: typed binary observation wire parity and store null guards");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void CheckStoreNullArgumentGuards()
    {
        var store = new CurveGridSlabStore(Guid.NewGuid());
        bool threw = false;
        try
        {
            store.DefineGrid(null!, Guid.NewGuid(), Guid.NewGuid(), "c", "q", 1, 1, new byte[] { 1 }, CancellationToken.None)
                .GetAwaiter().GetResult();
        }
        catch (ArgumentNullException) { threw = true; }
        Require(threw, "DefineGrid must throw ArgumentNullException for null connection");

        threw = false;
        try
        {
            CurveGridSlabStore.EnsurePartitions(null!, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 1), CancellationToken.None)
                .GetAwaiter().GetResult();
        }
        catch (ArgumentNullException) { threw = true; }
        Require(threw, "EnsurePartitions must throw ArgumentNullException for null connection");
    }

    private static void CheckTypedObservationRowJsonWireParity()
    {
        var catalog = Guid.Parse("40000000-0000-0000-0000-000000000001");
        var id = Guid.Parse("70000000-0000-0000-0000-000000000010");
        var defRev = Guid.Parse("60000000-0000-0000-0000-000000000001");
        var series = Guid.Parse("90000000-0000-0000-0000-000000000001");
        var refCat = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var refRev = Guid.Parse("20000000-0000-0000-0000-000000000001");
        var prior = Guid.Parse("70000000-0000-0000-0000-000000000001");

        var obsAt1 = new DateTimeOffset(2040, 12, 18, 16, 0, 0, TimeSpan.Zero);
        var recAt1 = DateTimeOffset.Parse("2040-12-18T16:01:00.123456+00:00", CultureInfo.InvariantCulture);
        var actual1 = PreviewDatabase.FormatObservationRowJson(
            catalog, id, defRev, series, refCat, refRev,
            "fixture", "event_1", "1", "daily_settlement", "final",
            obsAt1, recAt1, "3.0500", null);
        var legacyPgJson1 = $$"""
            {"catalog_id":"{{catalog}}","id":"{{id}}","definition_revision_id":"{{defRev}}","series_id":"{{series}}","reference_catalog_id":"{{refCat}}","reference_revision_id":"{{refRev}}","source_code":"fixture","source_event_id":"event_1","source_revision_id":"1","role":"daily_settlement","publication_state":"final","observed_at":"2040-12-18T16:00:00+00:00","received_at":"2040-12-18T16:01:00.123456+00:00","value":3.0500,"corrects_id":null}
            """;
        var expected1 = ReferenceJson.PreserveNumericLexemes(legacyPgJson1);
        Require(actual1.GetRawText() == expected1.GetRawText(),
            $"Typed observation JSON mismatch (case 1):\nactual:   {actual1.GetRawText()}\nexpected: {expected1.GetRawText()}");

        var obsAt2 = new DateTimeOffset(2040, 12, 18, 11, 0, 0, 500, TimeSpan.FromHours(-5));
        var recAt2 = new DateTimeOffset(2040, 12, 19, 16, 1, 0, TimeSpan.Zero);
        var actual2 = PreviewDatabase.FormatObservationRowJson(
            catalog, id, defRev, series, refCat, refRev,
            "fixture", "event_2", "2", "trader_mark", "preliminary",
            obsAt2, recAt2, "-12.75", prior);
        var legacyPgJson2 = $$"""
            {"catalog_id":"{{catalog}}","id":"{{id}}","definition_revision_id":"{{defRev}}","series_id":"{{series}}","reference_catalog_id":"{{refCat}}","reference_revision_id":"{{refRev}}","source_code":"fixture","source_event_id":"event_2","source_revision_id":"2","role":"trader_mark","publication_state":"preliminary","observed_at":"2040-12-18T16:00:00.5+00:00","received_at":"2040-12-19T16:01:00+00:00","value":-12.75,"corrects_id":"{{prior}}"}
            """;
        var expected2 = ReferenceJson.PreserveNumericLexemes(legacyPgJson2);
        Require(actual2.GetRawText() == expected2.GetRawText(),
            $"Typed observation JSON mismatch (case 2):\nactual:   {actual2.GetRawText()}\nexpected: {expected2.GetRawText()}");
    }

    public static async Task RunLive(string fixtureJsonPath)
    {
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(fixtureJsonPath));
        var root = doc.RootElement;
        var connStr = root.GetProperty("connectionString").GetString()!;
        var catalog = root.GetProperty("catalogId").GetGuid();
        var defRev = root.GetProperty("definitionRevisionId").GetGuid();
        var quoteCode = root.GetProperty("quoteCode").GetString()!;
        var sourceCode = root.GetProperty("sourceCode").GetString()!;
        var pubToken1 = root.GetProperty("publishToken1").GetString()!;
        var pubToken2 = root.GetProperty("publishToken2").GetString()!;
        var operatorToken = root.GetProperty("operatorToken").GetString()!;
        var readToken1 = root.GetProperty("readToken1").GetString()!;
        var readToken2 = root.GetProperty("readToken2").GetString()!;
        var readToken3 = root.GetProperty("readToken3").GetString()!;
        var obsId = root.GetProperty("observationId").GetGuid();

        var store = new CurveGridSlabStore(catalog);
        var gridId = Guid.NewGuid();
        var topology = Encoding.UTF8.GetBytes("ftr_topology_v1:live_store_4x3");
        var gridHash = CurveGridSlabCodec.ComputeGridLayoutHash(topology);

        await using var conn = new NpgsqlConnection(connStr);
        await conn.OpenAsync();

        // 1. Define grid + publish initial slab (v1) via typed binary CurveGridSlabStore.
        var v1Values = new ExactDecimal?[]
        {
            ExactDecimal.Parse("35.25"), ExactDecimal.Parse("36.5"), ExactDecimal.Parse("37.125"),
            ExactDecimal.Parse("-2.5"), null, ExactDecimal.Parse("0"),
            ExactDecimal.Parse("41.000001"), ExactDecimal.Parse("42"), ExactDecimal.Parse("43.5"),
            null, ExactDecimal.Parse("10.125"), ExactDecimal.Parse("11.25")
        };
        var v1Encoded = CurveGridSlabCodec.EncodeWithDigest(4, 3, gridHash, v1Values);
        var v1Bytes = ImmutableCollectionsMarshal.AsArray(v1Encoded.Payload)!;
        var slab1Id = Guid.NewGuid();
        var bdate = new DateOnly(2026, 7, 15);
        var obsAt = new DateTimeOffset(2026, 7, 15, 20, 0, 0, TimeSpan.Zero);

        CurveGridSlabPublishReceipt pub1;
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await UseContext(conn, pubToken1);
            var def1 = await store.DefineGrid(conn, defRev, gridId, "live_store_grid", quoteCode, 4, 3, topology, CancellationToken.None);
            Require(def1.Created && def1.GridId == gridId && def1.LayoutSha256.AsSpan().SequenceEqual(gridHash), "DefineGrid created receipt mismatch");
            var defReplay = await store.DefineGrid(conn, defRev, gridId, "live_store_grid", quoteCode, 4, 3, topology, CancellationToken.None);
            Require(!defReplay.Created && defReplay.GridId == gridId, "DefineGrid D238 replay mismatch");

            // Verify transposed 3x4 expectation fails fast before DB locks (H5).
            bool transposedThrew = false;
            try
            {
                await store.PublishSlab(conn, bdate, Guid.NewGuid(), gridId, sourceCode, "live_evt_x", "rev1",
                    "daily_settlement", "final", obsAt, obsAt.AddMinutes(1), null, v1Bytes, CancellationToken.None,
                    expectedDimensions: (3, 4), expectedGridHash: gridHash);
            }
            catch (MarketDataException ex) when (ex.Code == "curve_grid_slab_bounds") { transposedThrew = true; }
            Require(transposedThrew, "PublishSlab must reject transposed expectedDimensions");

            pub1 = await store.PublishSlab(conn, bdate, slab1Id, gridId, sourceCode, "live_evt_1", "rev1",
                "daily_settlement", "final", obsAt, obsAt.AddMinutes(1), null, v1Bytes, CancellationToken.None,
                expectedDimensions: (4, 3), expectedGridHash: gridHash);
            Require(!pub1.Replayed && pub1.SlabId == slab1Id && pub1.PayloadSha256.AsSpan().SequenceEqual(v1Encoded.PayloadSha256.AsSpan()),
                "PublishSlab v1 receipt mismatch");

            // D238 exact replay inside store.
            var pub1Replay = await store.PublishSlab(conn, bdate, Guid.NewGuid(), gridId, sourceCode, "live_evt_1", "rev1",
                "daily_settlement", "final", obsAt, obsAt.AddMinutes(2), null, v1Bytes, CancellationToken.None,
                expectedDimensions: (4, 3), expectedGridHash: gridHash);
            Require(pub1Replay.Replayed && pub1Replay.SlabId == slab1Id && pub1Replay.PublicationOrder == pub1.PublicationOrder,
                "PublishSlab D238 replay receipt mismatch");
            await tx.CommitAsync();
        }

        // Capture cutoff strictly between slab 1 and slab 2 commits.
        await Task.Delay(30);
        var cutoffAfterV1 = await ReadDbClock(conn);

        // H4: ReadSlabHeadersInRange must immediately certify & return freshly committed slab1
        // BEFORE ReadSlabAtCutoff has ever been called!
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await UseContext(conn, readToken1);
            var headersImmediate = await store.ReadSlabHeadersInRange(
                conn, gridId, new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31),
                "daily_settlement", cutoffAfterV1, CancellationToken.None);
            Require(headersImmediate.Length == 1 && headersImmediate[0].SlabId == slab1Id,
                "H4: ReadSlabHeadersInRange must certify and return freshly committed uncertified slab");
            await tx.CommitAsync();
        }

        await Task.Delay(30);

        // 2. Publish correction slab (v2) via CurveGridSlabStore.
        var v2Values = (ExactDecimal?[])v1Values.Clone();
        v2Values[0] = ExactDecimal.Parse("39.75");
        var v2Encoded = CurveGridSlabCodec.EncodeWithDigest(4, 3, gridHash, v2Values);
        var v2Bytes = ImmutableCollectionsMarshal.AsArray(v2Encoded.Payload)!;
        var slab2Id = Guid.NewGuid();
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await UseContext(conn, pubToken2);
            var pub2 = await store.PublishSlab(conn, bdate, slab2Id, gridId, sourceCode, "live_evt_1", "rev2",
                "daily_settlement", "final", obsAt, obsAt.AddMinutes(5), slab1Id, v2Bytes, CancellationToken.None,
                expectedDimensions: (4, 3), expectedGridHash: gridHash);
            Require(!pub2.Replayed && pub2.SlabId == slab2Id && pub2.PublicationOrder > pub1.PublicationOrder, "PublishSlab v2 mismatch");
            await tx.CommitAsync();
        }

        await Task.Delay(30);
        var cutoffAfterV2 = await ReadDbClock(conn);

        // 3. Read as viewer via typed binary NpgsqlDataReader at D375 cutoffs & verify ReadGrid + ReadSlabHeadersInRange + typed ReadObservationRows!
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await UseContext(conn, readToken2);
            var grid = await store.ReadGrid(conn, gridId, CancellationToken.None);
            Require(grid is not null && grid.Code == "live_store_grid" && grid.NodeCount == 4 && grid.TenorCount == 3, "ReadGrid mismatch");

            var recV1 = await store.ReadSlabAtCutoff(conn, gridId, bdate, "daily_settlement", cutoffAfterV1, gridHash,
                CancellationToken.None, expectedDimensions: (4, 3))
                ?? throw new Exception("D375 earlier cutoff returned null");
            Require(recV1.Header.SlabId == slab1Id, "D375 earlier cutoff must return slab v1");
            Require(recV1.Slab.GetExactDecimal(0, 0) == ExactDecimal.Parse("35.25"), "slab v1 (0,0) value mismatch");
            Require(recV1.Slab.GetExactDecimal(1, 2) == ExactDecimal.Parse("0"), "slab v1 quoted zero mismatch");
            bool missingThrew = false;
            try { recV1.Slab.GetExactDecimal(1, 1); }
            catch (MarketDataException ex) when (ex.Code == "missing_grid_mark") { missingThrew = true; }
            Require(missingThrew, "slab v1 absent point must throw missing_grid_mark");

            // H5: ReadSlabAtCutoff with transposed expectedDimensions (3, 4) refuses!
            bool readTransposedThrew = false;
            try
            {
                await store.ReadSlabAtCutoff(conn, gridId, bdate, "daily_settlement", cutoffAfterV1, gridHash,
                    CancellationToken.None, expectedDimensions: (3, 4));
            }
            catch (MarketDataException ex) when (ex.Code == "curve_grid_slab_bounds") { readTransposedThrew = true; }
            Require(readTransposedThrew, "ReadSlabAtCutoff must reject transposed expectedDimensions");

            var recV2 = await store.ReadSlabAtCutoff(conn, gridId, bdate, "daily_settlement", cutoffAfterV2, gridHash,
                CancellationToken.None, expectedDimensions: (4, 3))
                ?? throw new Exception("D375 later cutoff returned null");
            Require(recV2.Header.SlabId == slab2Id, "D375 later cutoff must return slab v2");
            Require(recV2.Slab.GetExactDecimal(0, 0) == ExactDecimal.Parse("39.75"), "slab v2 (0,0) value mismatch");

            var headersV2 = await store.ReadSlabHeadersInRange(conn, gridId, new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31),
                "daily_settlement", cutoffAfterV2, CancellationToken.None);
            Require(headersV2.Length == 1 && headersV2[0].SlabId == slab2Id, "ReadSlabHeadersInRange v2 mismatch");

            // Verify typed binary ReadObservationRows matches PG row_to_json + PreserveNumericLexemes byte-for-byte!
            var typedObs = await PreviewDatabase.ReadObservationRows(conn,
                $"SELECT {PreviewDatabase.ObservationColumns} FROM security.read_observation_pins($1,$2,$3::uuid[]) o ORDER BY o.observed_at,o.received_at,o.id",
                [catalog, defRev, new[] { obsId }], CancellationToken.None);
            var legacyObs = await PreviewDatabase.Rows(conn,
                "SELECT row_to_json(o)::text FROM security.read_observation_pins($1,$2,$3::uuid[]) o ORDER BY o.observed_at,o.received_at,o.id",
                [catalog, defRev, new[] { obsId }], CancellationToken.None);
            Require(typedObs.Length == 1 && legacyObs.Length == 1 && typedObs[0].GetRawText() == legacyObs[0].GetRawText(),
                $"Live typed observation read mismatch:\ntyped:  {(typedObs.Length > 0 ? typedObs[0].GetRawText() : "<empty>")}\nlegacy: {(legacyObs.Length > 0 ? legacyObs[0].GetRawText() : "<empty>")}");
            await tx.CommitAsync();
        }

        // 4. Verify EnsurePartitions through store using installation operator (H2).
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await UseContext(conn, operatorToken);
            var created = await CurveGridSlabStore.EnsurePartitions(conn, new DateOnly(2028, 3, 1), new DateOnly(2028, 4, 1), CancellationToken.None);
            Require(created == 2, $"Expected 2 newly created partitions, got {created}");
            var createdAgain = await CurveGridSlabStore.EnsurePartitions(conn, new DateOnly(2028, 3, 1), new DateOnly(2028, 4, 1), CancellationToken.None);
            Require(createdAgain == 0, $"Expected 0 partitions on idempotent re-ensure, got {createdAgain}");
            await tx.CommitAsync();
        }

        // 5. Verify future cutoff is refused on ReadSlabHeadersInRange via SQL SECURITY DEFINER guard (H4).
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await UseContext(conn, readToken3);
            bool futureRefused = false;
            try
            {
                await store.ReadSlabHeadersInRange(conn, gridId, new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31),
                    "daily_settlement", DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);
            }
            catch (PostgresException ex) when (ex.SqlState == "22023" && ex.MessageText == "curve_grid_read_input")
            {
                futureRefused = true;
            }
            Require(futureRefused, "Future cutoff on ReadSlabHeadersInRange must be refused with 22023 curve_grid_read_input");
            await tx.RollbackAsync();
        }

        Console.WriteLine("PASS p48b live CurveGridSlabStore & typed binary observation hydration checks");
    }

    private static async Task<DateTimeOffset> ReadDbClock(NpgsqlConnection conn)
    {
        await using var cmd = new NpgsqlCommand("SELECT clock_timestamp()", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) throw new Exception("Unable to read DB clock.");
        return reader.GetFieldValue<DateTimeOffset>(0);
    }

    private static async Task UseContext(NpgsqlConnection conn, string token)
    {
        await using var cmd = new NpgsqlCommand("SELECT security.use_context($1)", conn);
        cmd.Parameters.AddWithValue(Guid.Parse(token));
        await cmd.ExecuteNonQueryAsync();
    }
}
