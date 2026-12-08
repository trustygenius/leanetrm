using System.Buffers;
using System.Collections.Immutable;
using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Npgsql;
using OpenEtrm.Api.Presentation;

namespace OpenEtrm.Api;

public sealed partial class PreviewDatabase
{
    internal const int MaximumObservationWindows=16384;
    internal static bool ValidObservationWindows(ImmutableArray<ObservationWindow> windows)=>
        windows.Length<=MaximumObservationWindows&&windows.All(window=>window.From<=window.To);
    internal sealed record ObservationPinSets(PreviewData Data,ImmutableHashSet<Guid> Denied);
    internal async Task<ObservationPinSets> ReadObservationPinSets(NpgsqlConnection connection,PreviewData metadata,
        ImmutableArray<InputFrame> frames,CancellationToken ct)
    {
        // Empty selections retain the exact reader's no-SQL behavior.
        var selected=frames.Where(frame=>!frame.ObservationIds.IsEmpty).ToArray();
        if(selected.Length==0)return new(metadata.WithObservations([]),[]);
        var requests=JsonSerializer.Serialize(selected.Select(frame=>new{id=frame.Id,pins=frame.ObservationIds}));
        await using var command=ScheduleStore.Command(connection,"SELECT pg_catalog.convert_to(security.read_observation_pin_sets($1,$2,$3::jsonb)::text,'UTF8')",
            metadata.DefinitionRevision.CatalogId,metadata.DefinitionRevision.RevisionId,requests);
        await using var reader=await command.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess,ct);
        if(!await reader.ReadAsync(ct))throw new JsonException("The observation pin batch is missing.");
        await using var body=reader.GetStream(0);
        var payload=await ObservationPinPayload.Read(body,ct);
        Interlocked.Add(ref observationRowsRead,payload.Rows.Length);
        // Prefetch is not proof consumption. The calendar records only the
        // reached frame's returned pins when it uses this shared storage.
        return new(metadata.WithObservations(payload.Rows),payload.Denied);
    }
    internal async Task<PreviewData> ReadObservationWindows(NpgsqlConnection connection,PreviewData metadata,
        ImmutableArray<ObservationWindow> windows,CancellationToken ct,ImmutableArray<Guid> exactPins=default)
    {
        if(!ValidObservationWindows(windows))throw new ArgumentException("Observation windows require ordered bounds and at most 16,384 declared samples.");
        // Exact pins alone go through the point reader, which authorizes only them: reading the table would make its row security
        // build the whole catalog's visibility first, seconds at hosted scale.
        if(windows.IsEmpty)
        {
            var exact=await ReadObservationPins(connection,metadata.DefinitionRevision.CatalogId,metadata.DefinitionRevision.RevisionId,exactPins.IsDefault?[]:exactPins,ct);
            Interlocked.Add(ref observationRowsRead,exact.Length);
            AsyncReadVisibility.Observations(metadata.DefinitionRevision.CatalogId,metadata.DefinitionRevision.RevisionId,exact);
            return metadata.WithObservations(exact);
        }
        var requested=JsonSerializer.Serialize(windows.Distinct().Select(window=>new{series=window.SeriesId,source=window.SourceCode,role=window.Role,from=window.From,to=window.To}));
        var rows=await ReadObservationRows(connection,
            $"SELECT {ObservationColumns} FROM security.read_observation_windows($1,$2,$3::jsonb,$4::uuid[]) o ORDER BY o.observed_at,o.received_at,o.id",
            [metadata.DefinitionRevision.CatalogId,metadata.DefinitionRevision.RevisionId,requested,
                (exactPins.IsDefault?ImmutableArray<Guid>.Empty:exactPins).ToArray()],ct);
        Interlocked.Add(ref observationRowsRead,rows.Length);
        AsyncReadVisibility.Observations(metadata.DefinitionRevision.CatalogId,metadata.DefinitionRevision.RevisionId,rows);
        return metadata.WithObservations(rows);
    }

    internal const string ObservationColumns=
        "o.catalog_id,o.id,o.definition_revision_id,o.series_id,o.reference_catalog_id,o.reference_revision_id,"+
        "o.source_code::text,o.source_event_id,o.source_revision_id,o.role,o.publication_state,"+
        "o.observed_at::timestamptz,o.received_at::timestamptz,o.value::text,o.corrects_id";

    internal static async Task<ImmutableArray<JsonElement>> ReadObservationRows(
        NpgsqlConnection connection,string sql,object[] parameters,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand(sql,connection);
        foreach(var value in parameters)command.Parameters.Add(new NpgsqlParameter{Value=value});
        await using var reader=await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess,ct);
        var rows=ImmutableArray.CreateBuilder<JsonElement>();
        var buffer=new ArrayBufferWriter<byte>(512);
        using var writer=new Utf8JsonWriter(buffer);
        while(await reader.ReadAsync(ct))
        {
            buffer.ResetWrittenCount();
            writer.Reset(buffer);
            rows.Add(WriteObservationRowJson(buffer,writer,
                reader.GetGuid(0),reader.GetGuid(1),reader.GetGuid(2),reader.GetGuid(3),
                reader.GetGuid(4),reader.GetGuid(5),reader.GetString(6),reader.GetString(7),
                reader.GetString(8),reader.GetString(9),reader.GetString(10),
                reader.GetFieldValue<DateTimeOffset>(11),reader.GetFieldValue<DateTimeOffset>(12),
                reader.GetString(13),reader.IsDBNull(14)?null:reader.GetGuid(14)));
        }
        return rows.ToImmutable();
    }

    internal static JsonElement FormatObservationRowJson(
        Guid catalogId,Guid id,Guid definitionRevisionId,Guid seriesId,
        Guid referenceCatalogId,Guid referenceRevisionId,string sourceCode,string sourceEventId,
        string sourceRevisionId,string role,string publicationState,
        DateTimeOffset observedAt,DateTimeOffset receivedAt,string valueText,Guid? correctsId)
    {
        var buffer=new ArrayBufferWriter<byte>(512);
        using var writer=new Utf8JsonWriter(buffer);
        return WriteObservationRowJson(buffer,writer,
            catalogId,id,definitionRevisionId,seriesId,referenceCatalogId,referenceRevisionId,
            sourceCode,sourceEventId,sourceRevisionId,role,publicationState,
            observedAt,receivedAt,valueText,correctsId);
    }

    private static JsonElement WriteObservationRowJson(
        ArrayBufferWriter<byte> buffer,Utf8JsonWriter writer,
        Guid catalogId,Guid id,Guid definitionRevisionId,Guid seriesId,
        Guid referenceCatalogId,Guid referenceRevisionId,string sourceCode,string sourceEventId,
        string sourceRevisionId,string role,string publicationState,
        DateTimeOffset observedAt,DateTimeOffset receivedAt,string valueText,Guid? correctsId)
    {
        writer.WriteStartObject();
        writer.WriteString("catalog_id",catalogId);
        writer.WriteString("id",id);
        writer.WriteString("definition_revision_id",definitionRevisionId);
        writer.WriteString("series_id",seriesId);
        writer.WriteString("reference_catalog_id",referenceCatalogId);
        writer.WriteString("reference_revision_id",referenceRevisionId);
        writer.WriteString("source_code",sourceCode);
        writer.WriteString("source_event_id",sourceEventId);
        writer.WriteString("source_revision_id",sourceRevisionId);
        writer.WriteString("role",role);
        writer.WriteString("publication_state",publicationState);
        writer.WriteString("observed_at",FormatPgUtcInstant(observedAt));
        writer.WriteString("received_at",FormatPgUtcInstant(receivedAt));
        writer.WriteString("value",valueText);
        if(correctsId is {} prior)writer.WriteString("corrects_id",prior);
        else writer.WriteNull("corrects_id");
        writer.WriteEndObject();
        writer.Flush();
        using var document=JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static string FormatPgUtcInstant(DateTimeOffset instant)=>
        instant.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFF'+00:00'",CultureInfo.InvariantCulture);

    // One SQL statement preserves working-data visibility across the frames.
    // The API holds one frame's returned observations at a time.
    internal async IAsyncEnumerable<PreviewData> ReadFrameObservations(NpgsqlConnection connection,PreviewData metadata,
        ImmutableArray<InputFrame> frames,ObservationReadScope scope,[EnumeratorCancellation] CancellationToken ct,ImmutableArray<Guid>? seriesIds=null)
    {
        if(scope is not(ObservationReadScope.ExactPins or ObservationReadScope.FactHistory))throw new ArgumentOutOfRangeException(nameof(scope));
        if(scope==ObservationReadScope.FactHistory&&seriesIds is null)
            throw new ArgumentException("Fact history requires declared series.",nameof(seriesIds));
        if(frames.IsEmpty)yield break;
        var requests=JsonSerializer.Serialize(frames.Select((frame,ordinal)=>new{ordinal,pins=frame.ObservationIds}));
        var sql=scope==ObservationReadScope.FactHistory?"""
            WITH requested AS MATERIALIZED(SELECT * FROM jsonb_to_recordset($3::jsonb)r(ordinal integer,pins jsonb)),
            requested_pins AS MATERIALIZED(SELECT r.ordinal,jsonb_array_elements_text(r.pins)::uuid AS id FROM requested r),
            all_pins AS MATERIALIZED(SELECT ARRAY(SELECT DISTINCT id FROM requested_pins) AS ids),
            authorized_pins AS MATERIALIZED(
                SELECT o.id,o.series_id,o.source_code,o.source_event_id,o.observed_at,o.role
                FROM all_pins a CROSS JOIN LATERAL security.read_observation_pins($1,$2,a.ids) o
            ),
            visible_pins AS MATERIALIZED(
                SELECT p.ordinal,o.id,o.series_id,o.source_code,o.source_event_id,o.observed_at,o.role FROM requested_pins p
                JOIN authorized_pins o ON o.id=p.id
            ),
            completeness AS MATERIALIZED(SELECT ordinal,count(*) AS visible FROM visible_pins GROUP BY ordinal),
            demand_pins AS MATERIALIZED(
                SELECT ARRAY(SELECT DISTINCT id FROM visible_pins WHERE series_id=ANY($4::uuid[])) AS ids
            ),
            versions AS MATERIALIZED(
                SELECT o.* FROM demand_pins d CROSS JOIN LATERAL security.read_observation_facts($1,$2,d.ids) o
            ),
            samples AS(
                SELECT p.ordinal,jsonb_agg(to_jsonb(o) ORDER BY o.observed_at,o.received_at,o.id) AS rows
                FROM visible_pins p JOIN versions o ON(o.series_id,o.source_code,o.source_event_id,o.observed_at,o.role)=
                    (p.series_id,p.source_code,p.source_event_id,p.observed_at,p.role)
                WHERE p.series_id=ANY($4::uuid[]) GROUP BY p.ordinal
            )
            SELECT r.ordinal,coalesce(s.rows,'[]'::jsonb)::text,coalesce(c.visible,0)=jsonb_array_length(r.pins)
            FROM requested r LEFT JOIN completeness c ON c.ordinal=r.ordinal LEFT JOIN samples s ON s.ordinal=r.ordinal ORDER BY r.ordinal
            """:seriesIds is not null?"""
            -- Complete and return each frame before reading later frames. All
            -- pins remain authorized even when only some series are consumed.
            SELECT r.ordinal,(
                WITH anchors AS MATERIALIZED(
                    SELECT ARRAY(SELECT jsonb_array_elements_text(r.pins)::uuid) AS ids
                )
                SELECT jsonb_build_object('rows',coalesce(
                    jsonb_agg(to_jsonb(o) ORDER BY o.observed_at,o.received_at,o.id)
                        FILTER(WHERE o.series_id=ANY($4::uuid[])),'[]'::jsonb),
                    'complete',count(*)=jsonb_array_length(r.pins))
                FROM anchors a CROSS JOIN LATERAL(
                    SELECT * FROM security.read_observation_pins($1,$2,a.ids) OFFSET 0
                )o
            )::text
            FROM(
                SELECT * FROM jsonb_to_recordset($3::jsonb)r(ordinal integer,pins jsonb)
                ORDER BY r.ordinal OFFSET 0
            )r ORDER BY r.ordinal
            """:"""
            -- Sort the small request rows before evaluating their correlated payloads.
            -- The barrier keeps a payload sort from buffering every frame before the first read.
            SELECT r.ordinal,coalesce((
                WITH anchors AS MATERIALIZED(
                    SELECT r.ordinal,ARRAY(SELECT jsonb_array_elements_text(r.pins)::uuid) AS ids
                )
                SELECT jsonb_agg(to_jsonb(o) ORDER BY o.observed_at,o.received_at,o.id)
                FROM anchors a CROSS JOIN LATERAL(
                    SELECT * FROM security.read_observation_pins($1,$2,a.ids) OFFSET 0
                )o
            ),'[]'::jsonb)::text
            FROM(
                SELECT * FROM jsonb_to_recordset($3::jsonb)r(ordinal integer,pins jsonb)
                ORDER BY r.ordinal OFFSET 0
            )r ORDER BY r.ordinal
            """;
        object[] parameters=seriesIds is not null?
            [metadata.DefinitionRevision.CatalogId,metadata.DefinitionRevision.RevisionId,requests,seriesIds!.Value.ToArray()]:
            [metadata.DefinitionRevision.CatalogId,metadata.DefinitionRevision.RevisionId,requests];
        var payloadColumns=scope==ObservationReadScope.FactHistory?3:2;
        DateTimeOffset until;
        await using(var authority=ScheduleStore.Command(connection,"SELECT security.authority_until('ReadMarketData')"))
        await using(var clock=await authority.ExecuteReaderAsync(ct))
        {
            if(!await clock.ReadAsync(ct)||clock.IsDBNull(0))throw new PreviewDeniedException();
            until=clock.GetFieldValue<DateTimeOffset>(0);
        }
        // Point calls recheck current access, but a later-starting grant
        // must not extend this batch. The barrier evaluates each payload
        // before its DB-clock check, without buffering all frame payloads.
        var deadline=seriesIds is null?"$4":"$5";
        sql=$"SELECT batch.*,clock_timestamp()<{deadline}::timestamptz FROM({sql} OFFSET 0)batch ORDER BY batch.ordinal";
        parameters=[..parameters,until];
        await using var command=ScheduleStore.Command(connection,sql,parameters);
        await using var reader=await command.ExecuteReaderAsync(ct);
        while(await reader.ReadAsync(ct))
        {
            ct.ThrowIfCancellationRequested();
            if(!reader.GetBoolean(payloadColumns))throw new PreviewDeniedException();
            using var json=JsonDocument.Parse(reader.GetString(1));
            var payload=json.RootElement;
            var complete=payloadColumns<3||reader.GetBoolean(2);
            if(scope==ObservationReadScope.ExactPins&&seriesIds is not null)
            {
                complete=payload.GetProperty("complete").GetBoolean();
                payload=payload.GetProperty("rows");
            }
            var rows=payload.EnumerateArray().Select(row=>ReferenceJson.PreserveNumericLexemes(row.GetRawText())).ToImmutableArray();
            Interlocked.Add(ref observationRowsRead,rows.Length);
            AsyncReadVisibility.Observations(metadata.DefinitionRevision.CatalogId,metadata.DefinitionRevision.RevisionId,rows);
            yield return metadata.WithObservations(rows,complete);
        }
    }
}

internal sealed record ObservationWindow(Guid SeriesId,string SourceCode,string Role,DateTimeOffset From,DateTimeOffset To);
