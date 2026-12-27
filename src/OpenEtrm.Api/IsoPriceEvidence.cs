using Npgsql;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

internal static class IsoPriceEvidence
{
    /// <summary>
    /// Reads price evidence that the database refuses when a pricing node has several visible sources for the same role
    /// and interval. A refused statement aborts its transaction, so the savepoint keeps the rest of the read usable: a
    /// caller can leave one position unvalued and still value the others.
    /// </summary>
    internal static async Task<string> Read(
        NpgsqlConnection connection,
        string function,
        object[] arguments,
        string ambiguousSource,
        Func<string, string> refusal,
        CancellationToken ct)
    {
        var placeholders = string.Join(',', Enumerable.Range(1, arguments.Length).Select(n => $"${n}"));
        var evidence = new NpgsqlBatchCommand($"SELECT {function}({placeholders})::text");
        foreach (var argument in arguments)
            evidence.Parameters.Add(new NpgsqlParameter { Value = argument });
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(new NpgsqlBatchCommand("SAVEPOINT iso_price_evidence"));
        batch.BatchCommands.Add(evidence);
        batch.BatchCommands.Add(new NpgsqlBatchCommand("RELEASE SAVEPOINT iso_price_evidence"));
        try
        {
            return (string)(await batch.ExecuteScalarAsync(ct))!;
        }
        catch (PostgresException error) when (error.MessageText == ambiguousSource)
        {
            await using var restore = new NpgsqlCommand(
                "ROLLBACK TO SAVEPOINT iso_price_evidence;RELEASE SAVEPOINT iso_price_evidence", connection);
            // The connection must be usable again even when the request was cancelled meanwhile.
            await restore.ExecuteNonQueryAsync(CancellationToken.None);
            throw new MarketDataException(ambiguousSource, refusal(ambiguousSource));
        }
    }
}
