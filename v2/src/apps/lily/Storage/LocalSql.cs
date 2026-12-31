using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Domain;

namespace Shopper.Desktop.Storage;

/// <summary>A table or condition written in this program's own source, for one statement that serves several tables.</summary>
internal sealed record LocalName(string Sql);

/// <summary>An interpolated SQLite statement whose holes become parameters. Ids, times and JSON are written as v1 wrote them.</summary>
[InterpolatedStringHandler]
public sealed class LocalSql(int literalLength, int formattedCount)
{
    private readonly StringBuilder _text = new(literalLength + formattedCount * 4);
    private readonly List<object> _values = new(formattedCount);

    public void AppendLiteral(string literal) => _text.Append(literal);

    public void AppendFormatted<T>(T value)
    {
        if (value is LocalName name)
        {
            _text.Append(name.Sql);
            return;
        }
        _values.Add(
            value switch
            {
                null => DBNull.Value,
                Guid id => id.ToString("D"),
                DateTimeOffset at => IsoTime.Format(at),
                bool flag => flag ? 1L : 0L,
                JsonNode json => json.ToJsonString(),
                _ => value,
            }
        );
        _text.Append("$p").Append(_values.Count);
    }

    internal SqliteCommand On(SqliteConnection db)
    {
        var command = db.CreateCommand();
        command.CommandText = _text.ToString();
        for (var i = 0; i < _values.Count; i++)
            command.Parameters.AddWithValue($"$p{i + 1}", _values[i]);
        return command;
    }
}

public static class LocalSqlExtensions
{
    public static List<T> Query<T>(this SqliteConnection db, LocalSql sql, Func<SqliteDataReader, T> read)
    {
        using var command = sql.On(db);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(read(reader));
        return rows;
    }

    /// <summary>The first row, or default when there is none.</summary>
    public static T? First<T>(this SqliteConnection db, LocalSql sql, Func<SqliteDataReader, T> read)
    {
        using var command = sql.On(db);
        using var reader = command.ExecuteReader();
        return reader.Read() ? read(reader) : default;
    }

    /// <returns>How many rows changed.</returns>
    public static int Execute(this SqliteConnection db, LocalSql sql)
    {
        using var command = sql.On(db);
        return command.ExecuteNonQuery();
    }

    public static string? Text(this SqliteDataReader row, int column) => row.IsDBNull(column) ? null : row.GetString(column);

    public static long? Long(this SqliteDataReader row, int column) => row.IsDBNull(column) ? null : row.GetInt64(column);

    public static Guid Id(this SqliteDataReader row, int column) => Guid.Parse(row.GetString(column));

    public static Guid? MaybeId(this SqliteDataReader row, int column) => row.IsDBNull(column) ? null : row.Id(column);

    public static DateTimeOffset Time(this SqliteDataReader row, int column) =>
        DateTimeOffset.Parse(row.GetString(column), System.Globalization.CultureInfo.InvariantCulture);
}
