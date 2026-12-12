namespace FusionBI.Api.Infrastructure;

/// <summary>
/// 啟動時讀取 .env（KEY=VALUE），把敏感設定（API 金鑰、Tableau PAT…）放在環境變數。
/// .env 已列在 .gitignore，不會被提交到 GitHub。已存在的環境變數優先。
/// </summary>
public static class DotEnv
{
    public static void Load(params string[] paths)
    {
        foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Path.GetFullPath).Distinct())
        {
            if (!File.Exists(path)) continue;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (line.StartsWith("export ", StringComparison.Ordinal)) line = line[7..];
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim();
                if (value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\''))
                    value = value[1..^1];
                if (Environment.GetEnvironmentVariable(key) is null)
                    Environment.SetEnvironmentVariable(key, value);
            }
        }
    }
}
