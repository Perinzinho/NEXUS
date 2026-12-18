namespace Nexus.Infrastructure.Configuration;

/// <summary>
/// Carrega arquivos .env/.env.local (formato KEY=VALUE) para variáveis de ambiente do processo,
/// sem sobrescrever variáveis já definidas. Usado apenas no backend; credenciais nunca vão para o frontend.
/// </summary>
public static class EnvFileLoader
{
    public static int LoadIfExists(params string[] candidatePaths)
    {
        var loaded = 0;
        foreach (var path in candidatePaths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
            loaded += LoadFile(path);
        }
        return loaded;
    }

    public static int LoadFile(string path)
    {
        var count = 0;
        foreach (var rawLine in File.ReadAllLines(path))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith("export ", StringComparison.Ordinal)) line = line[7..].Trim();
            var idx = line.IndexOf('=');
            if (idx <= 0) continue;
            var key = line[..idx].Trim();
            var value = line[(idx + 1)..].Trim();
            if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
                value = value[1..^1];
            if (string.IsNullOrWhiteSpace(key) || Environment.GetEnvironmentVariable(key) is not null) continue;
            Environment.SetEnvironmentVariable(key, value);
            count++;
        }
        return count;
    }
}
