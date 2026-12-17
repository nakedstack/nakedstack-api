namespace NakedStack.Api.Configuration;

/// <summary>
/// Carica le variabili da un file .env (formato KEY=VALORE) cercandolo nella cartella corrente
/// e nelle cartelle superiori. Le variabili gia presenti nell'ambiente hanno la precedenza.
/// </summary>
public static class EnvFile
{
    public static void Load(string startDirectory)
    {
        var directory = new DirectoryInfo(startDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, ".env");
            if (File.Exists(candidate))
            {
                LoadFile(candidate);
                break;
            }
            directory = directory.Parent;
        }

        // Fallback: il .env della cartella docker/ alla radice del workspace (chiave LLM e modelli).
        var root = new DirectoryInfo(startDirectory);
        while (root is not null)
        {
            var dockerEnv = Path.Combine(root.FullName, "docker", ".env");
            if (File.Exists(dockerEnv))
            {
                LoadFile(dockerEnv);
                break;
            }
            root = root.Parent;
        }
    }

    private static void LoadFile(string path)
    {
        foreach (var rawLine in File.ReadAllLines(path))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            var separator = line.IndexOf('=');
            if (separator <= 0) continue;

            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (value.Length >= 2 && ((value.StartsWith('"') && value.EndsWith('"')) || (value.StartsWith('\'') && value.EndsWith('\''))))
            {
                value = value[1..^1];
            }

            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key)))
            {
                Environment.SetEnvironmentVariable(key, value);
            }
        }
    }
}
