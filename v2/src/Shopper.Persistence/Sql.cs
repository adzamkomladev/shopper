using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Shopper.Persistence;

/// <summary>An interpolated SQL string whose holes become parameters: <c>$"... WHERE id = {id}"</c> is never concatenated.</summary>
[InterpolatedStringHandler]
public sealed class Sql(int literalLength, int formattedCount)
{
    private readonly StringBuilder _text = new(literalLength + formattedCount * 3);
    private readonly List<NpgsqlParameter> _values = new(formattedCount);

    public void AppendLiteral(string literal) => _text.Append(literal);

    public void AppendFormatted<T>(T value) => Add(new NpgsqlParameter { Value = (object?)value ?? DBNull.Value });

    /// <summary>JSON goes in as jsonb.</summary>
    public void AppendFormatted(JsonNode? value) =>
        Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = (object?)value?.ToJsonString() ?? DBNull.Value });

    private void Add(NpgsqlParameter parameter)
    {
        _values.Add(parameter);
        _text.Append('$').Append(_values.Count);
    }

    internal NpgsqlCommand On(NpgsqlConnection connection)
    {
        var command = new NpgsqlCommand(_text.ToString(), connection);
        _values.ForEach(v => command.Parameters.Add(v));
        return command;
    }
}

public static class SqlExtensions
{
    public static async Task<List<T>> QueryAsync<T>(
        this NpgsqlConnection connection,
        Sql sql,
        Func<NpgsqlDataReader, T> read,
        CancellationToken ct = default
    )
    {
        await using var command = sql.On(connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<T>();
        while (await reader.ReadAsync(ct))
            rows.Add(read(reader));
        return rows;
    }

    /// <summary>The first row, or default when there is none.</summary>
    public static async Task<T?> FirstAsync<T>(
        this NpgsqlConnection connection,
        Sql sql,
        Func<NpgsqlDataReader, T> read,
        CancellationToken ct = default
    )
    {
        await using var command = sql.On(connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? read(reader) : default;
    }

    /// <returns>How many rows changed.</returns>
    public static async Task<int> ExecuteAsync(this NpgsqlConnection connection, Sql sql, CancellationToken ct = default)
    {
        await using var command = sql.On(connection);
        return await command.ExecuteNonQueryAsync(ct);
    }

    public static T? Maybe<T>(this NpgsqlDataReader row, int column)
        where T : struct => row.IsDBNull(column) ? null : row.GetFieldValue<T>(column);

    public static string? Text(this NpgsqlDataReader row, int column) => row.IsDBNull(column) ? null : row.GetString(column);

    public static DateTimeOffset Time(this NpgsqlDataReader row, int column) => row.GetFieldValue<DateTimeOffset>(column);
}
