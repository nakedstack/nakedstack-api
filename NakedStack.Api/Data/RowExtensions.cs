using Npgsql;

namespace NakedStack.Api.Data;

/// <summary>Helper di lettura tipizzata delle colonne.</summary>
internal static class RowExtensions
{
    public static string Str(this NpgsqlDataReader reader, string column)
        => reader.GetString(reader.GetOrdinal(column));

    public static string? NullableStr(this NpgsqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    public static Guid Uuid(this NpgsqlDataReader reader, string column)
        => reader.GetGuid(reader.GetOrdinal(column));

    public static Guid? NullableUuid(this NpgsqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetGuid(ordinal);
    }

    public static bool Bool(this NpgsqlDataReader reader, string column)
        => reader.GetBoolean(reader.GetOrdinal(column));

    public static int Int(this NpgsqlDataReader reader, string column)
        => reader.GetInt32(reader.GetOrdinal(column));

    public static long Long(this NpgsqlDataReader reader, string column)
        => reader.GetInt64(reader.GetOrdinal(column));

    public static long TimestampMs(this NpgsqlDataReader reader, string column)
        => ToMs(reader.GetDateTime(reader.GetOrdinal(column)));

    public static long? NullableTimestampMs(this NpgsqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : ToMs(reader.GetDateTime(ordinal));
    }

    private static long ToMs(DateTime value)
        => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
}
