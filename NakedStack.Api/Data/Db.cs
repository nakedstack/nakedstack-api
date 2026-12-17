using Microsoft.Extensions.Configuration;
using NakedStack.Api.Configuration;
using Npgsql;

namespace NakedStack.Api.Data;

/// <summary>Accesso al pool PostgreSQL condiviso.</summary>
public static class Db
{
    private static NpgsqlDataSource? _dataSource;
    private static string? _configuredConnectionString;
    private static readonly object Sync = new();

    /// <summary>Imposta la stringa di connessione dalla configurazione dell'applicazione.</summary>
    public static void Configure(IConfiguration configuration)
    {
        _configuredConnectionString = ConfigValue.FirstNonEmpty(configuration, "DATABASE_URL", "ConnectionStrings:Postgres");
    }

    public static NpgsqlDataSource DataSource
    {
        get
        {
            if (_dataSource is null)
            {
                lock (Sync)
                {
                    _dataSource ??= NpgsqlDataSource.Create(ResolveConnectionString());
                }
            }
            return _dataSource;
        }
    }

    private static string ResolveConnectionString()
    {
        var raw = _configuredConnectionString
            ?? Environment.GetEnvironmentVariable("DATABASE_URL")
            ?? Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "postgresql://nakedstack:nakedstack@localhost:5434/nakedstack";
        return ToConnectionString(raw);
    }

    /// <summary>Converte una URL postgresql:// in connection string Npgsql; lascia intatte le stringhe key=value.</summary>
    public static string ToConnectionString(string raw)
    {
        if (!raw.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            && !raw.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return raw;
        }

        var uri = new Uri(raw);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = uri.AbsolutePath.Trim('/'),
        };

        var userInfo = uri.UserInfo.Split(':', 2);
        if (userInfo.Length > 0 && userInfo[0].Length > 0)
        {
            builder.Username = Uri.UnescapeDataString(userInfo[0]);
        }
        if (userInfo.Length > 1)
        {
            builder.Password = Uri.UnescapeDataString(userInfo[1]);
        }

        return builder.ConnectionString;
    }
}
