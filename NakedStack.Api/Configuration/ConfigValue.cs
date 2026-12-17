using Microsoft.Extensions.Configuration;

namespace NakedStack.Api.Configuration;

/// <summary>Lettura di valori di configurazione con fallback sulle variabili d'ambiente.</summary>
public static class ConfigValue
{
    /// <summary>Restituisce il primo valore non vuoto tra configurazione e variabili d'ambiente.</summary>
    public static string? FirstNonEmpty(IConfiguration configuration, params string[] keys)
    {
        foreach (var key in keys)
        {
            var value = configuration[key];
            if (!string.IsNullOrWhiteSpace(value)) return value;

            value = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }
        return null;
    }
}
