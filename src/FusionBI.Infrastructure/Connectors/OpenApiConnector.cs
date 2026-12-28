using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Common;
using FusionBI.Application.Sources;
using FusionBI.Domain.Modeling;
using FusionBI.Domain.Sources;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Connectors;

/// <summary>
/// REST API（OpenAPI / Swagger）資料來源：每個管理員開放的 GET 端點是一個資料集。
/// 安全：只送 GET；網址一律是「API 伺服器網址 + 規格裡的路徑」，參數只放進規格裡宣告過的路徑 / 查詢參數（會編碼），
/// 不會跟著轉址到別的主機；金鑰只在後端使用，不會出現在 log、錯誤訊息或回傳給前端。
/// </summary>
public sealed class OpenApiConnector(IHttpClientFactory httpFactory, ILogger<OpenApiConnector> logger) : IDataSourceConnector, IOpenApiBrowser
{
    public const string HttpClientName = "openapi";
    /// <summary>單次回應的大小上限。</summary>
    public const long MaxResponseBytes = 50L * 1024 * 1024;
    private const int SampleRows = 20;
    private static readonly TimeSpan SpecCacheTime = TimeSpan.FromMinutes(10);
    private static readonly ConcurrentDictionary<string, (OpenApiSpecInfo Spec, DateTimeOffset At)> SpecCache = new();
    private static readonly SemaphoreSlim SampleGate = new(4, 4);

    public DataSourceKind Kind => DataSourceKind.OpenApi;

    // ───────────────────────── IDataSourceConnector ─────────────────────────

    public async Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(DataSourceConnection connection, CancellationToken ct)
    {
        var s = Settings(connection);
        var spec = await LoadSpecAsync(connection, s, ct, fresh: true); // 「測試連線」也走這裡：確認規格讀得到
        BaseUri(s, spec); // 沒有伺服器網址時，測試就要告訴管理員
        return s.Operations.Select(op =>
        {
            var ep = Endpoint(spec, op);
            return new McpToolInfo(op.Key, Describe(op, ep), OpenApiSpec.InputSchema(ep?.Parameters ?? []));
        }).ToList();
    }

    public async Task<SourceCatalog> DescribeAsync(DataSourceConnection connection, SemanticModel model, CancellationToken ct)
    {
        var s = Settings(connection);
        var spec = await LoadSpecAsync(connection, s, ct);
        var tasks = s.Operations.Select(async op =>
        {
            var ep = Endpoint(spec, op);
            var annotation = model.Find(connection.Id, op.Key);
            var display = string.IsNullOrWhiteSpace(op.Label) ? ep?.Summary ?? op.Key : op.Label!;
            var description = annotation?.Description ?? Describe(op, ep);
            var schema = OpenApiSpec.InputSchema(ep?.Parameters ?? []);
            var group = ep?.Tag ?? "端點";
            var hint = Hint(op, ep, s);
            string? Desc(string name) =>
                annotation?.FieldDescriptions.TryGetValue(name, out var d) == true ? d : ep?.Fields.FirstOrDefault(f => f.Name == name)?.Description;
            if (ep is null)
                return new CatalogDataset(connection.Id, op.Key, display, description, op.Key, new JsonObject(), schema, [], [], hint,
                    Error: $"規格裡找不到 GET {op.Path}（API 可能改版了，請管理員重新讀取規格）。", Group: group);

            // 有必填參數又沒有預設值：不先試跑，欄位先用規格裡寫的
            var defaults = Defaults(ep);
            if (ep.Parameters.Any(p => p.Required && !defaults.ContainsKey(p.Name)))
                return new CatalogDataset(connection.Id, op.Key, display, description, op.Key, new JsonObject(), schema,
                    ep.Fields.Select(f => f with { Description = Desc(f.Name) }).ToList(), [], hint, Group: group);
            await SampleGate.WaitAsync(ct);
            try
            {
                var rows = await RunAsync(connection, s, spec, op, defaults, SampleRows, null, ct, maxPages: 1);
                var fields = rows.Count > 0
                    ? RowParser.InferFields(rows).Select(f => f with { Description = Desc(f.Name) }).ToList()
                    : ep.Fields.Select(f => f with { Description = Desc(f.Name) }).ToList();
                return new CatalogDataset(connection.Id, op.Key, display, description, op.Key, new JsonObject(), schema, fields, rows.Take(3).ToList(), hint, Group: group);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or FormatException or ArgumentException or TaskCanceledException or KeyNotFoundException)
            {
                return new CatalogDataset(connection.Id, op.Key, display, description, op.Key, new JsonObject(), schema,
                    ep.Fields.Select(f => f with { Description = Desc(f.Name) }).ToList(), [], hint, Error: ex.Message, Group: group);
            }
            finally
            {
                SampleGate.Release();
            }
        });
        return new SourceCatalog(connection.Id, connection.Name, Kind, await Task.WhenAll(tasks));
    }

    public async Task<IReadOnlyList<JsonObject>> FetchAsync(DataSourceConnection connection, string tool, JsonObject args, CancellationToken ct, string? dataPath = null)
    {
        var s = Settings(connection);
        var op = s.Operations.FirstOrDefault(o => o.Key == tool)
                 ?? throw new KeyNotFoundException($"資料來源「{connection.Name}」沒有開放「{tool}」（請管理員在設定頁的 REST API 連線中開放這個端點）。");
        var spec = await LoadSpecAsync(connection, s, ct);
        return await RunAsync(connection, s, spec, op, args, s.MaxRows, dataPath, ct);
    }

    public async Task<DataShape> ExploreAsync(DataSourceConnection connection, string tool, JsonObject args, CancellationToken ct)
    {
        var s = Settings(connection);
        var op = s.Operations.FirstOrDefault(o => o.Key == tool) ?? throw new KeyNotFoundException($"資料來源「{connection.Name}」沒有開放「{tool}」。");
        var spec = await LoadSpecAsync(connection, s, ct);
        var ep = Endpoint(spec, op) ?? throw new KeyNotFoundException($"規格裡找不到 GET {op.Path}。");
        var (payload, raw) = await GetAsync(connection, s, BuildUri(s, spec, ep, op, args, null), ct);
        return new DataShape(RowParser.Shape(payload), RowParser.AutoPath(payload), raw.Length > 8000 ? raw[..8000] : raw);
    }

    // ───────────────────────── 管理員 ─────────────────────────

    public async Task<OpenApiSpecInfo> InspectAsync(DataSourceConnection connection, CancellationToken ct) =>
        await LoadSpecAsync(connection, Settings(connection), ct, fresh: true);

    public async Task<DatabasePreview> PreviewAsync(DataSourceConnection connection, OpenApiOperation operation, JsonObject args, int maxRows, CancellationToken ct)
    {
        var s = Settings(connection);
        var spec = await LoadSpecAsync(connection, s, ct);
        var sw = Stopwatch.StartNew();
        var limit = Math.Clamp(maxRows, 1, 500);
        var rows = await RunAsync(connection, s, spec, operation, args, limit + 1, null, ct, maxPages: 1);
        var shown = rows.Take(limit).ToList();
        var columns = RowParser.InferFields(shown).Select(f => new ColumnInfo(f.Name, f.Type ?? "string")).ToList();
        return new DatabasePreview(columns, shown, rows.Count > limit, sw.ElapsedMilliseconds);
    }

    // ───────────────────────── 規格 ─────────────────────────

    private async Task<OpenApiSpecInfo> LoadSpecAsync(DataSourceConnection connection, OpenApiSourceSettings s, CancellationToken ct, bool fresh = false)
    {
        var cacheKey = connection.Id + "|" + (s.SpecText is { Length: > 0 } t ? "text:" + t.GetHashCode() : "url:" + s.SpecUrl) + "|" + s.BaseUrl;
        if (!fresh && SpecCache.TryGetValue(cacheKey, out var hit) && DateTimeOffset.UtcNow - hit.At < SpecCacheTime) return hit.Spec;

        OpenApiSpecInfo spec;
        if (!string.IsNullOrWhiteSpace(s.SpecText))
        {
            spec = OpenApiSpec.Parse(s.SpecText, Uri.TryCreate(s.SpecUrl, UriKind.Absolute, out var u) ? u : null);
        }
        else
        {
            if (!Uri.TryCreate(s.SpecUrl?.Trim(), UriKind.Absolute, out var specUri) || specUri.Scheme is not ("http" or "https"))
                throw new ArgumentException("規格檔網址要是 http:// 或 https:// 開頭。");
            using var req = new HttpRequestMessage(HttpMethod.Get, specUri);
            req.Headers.Accept.ParseAdd("application/json");
            // 規格檔常常也要驗證；只在和 API 同一台主機時帶金鑰，避免把金鑰送到別的地方
            var api = Uri.TryCreate(s.BaseUrl, UriKind.Absolute, out var b) ? b : specUri;
            if (SameOrigin(api, specUri)) ApplyAuth(req, s.Auth);
            var (text, status) = await SendAsync(connection, req, ct);
            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new InvalidOperationException($"讀取規格檔被拒絕（{(int)status}）：請確認驗證方式與金鑰是否正確。");
            if ((int)status is < 200 or > 299)
                throw new InvalidOperationException($"讀取規格檔失敗（HTTP {(int)status}）：{Snippet(text)}");
            spec = OpenApiSpec.Parse(text, specUri);
        }
        SpecCache[cacheKey] = (spec, DateTimeOffset.UtcNow);
        return spec;
    }

    private static OpenApiEndpoint? Endpoint(OpenApiSpecInfo spec, OpenApiOperation op) =>
        spec.Endpoints.FirstOrDefault(e => string.Equals(e.Path, op.Path, StringComparison.Ordinal));

    private static string? Describe(OpenApiOperation op, OpenApiEndpoint? ep) =>
        !string.IsNullOrWhiteSpace(op.Description) ? op.Description : ep?.Description ?? ep?.Summary ?? $"GET {op.Path}";

    private static string Hint(OpenApiOperation op, OpenApiEndpoint? ep, OpenApiSourceSettings s)
    {
        var parts = new List<string> { $"GET {op.Path}" };
        if (ep?.Parameters.Count > 0)
            parts.Add("參數：" + string.Join("、", ep.Parameters.Select(p =>
                $"{p.Name}（{p.Type}{(p.Required ? "，必填" : "")}{(p.Default is null ? "" : $"，預設 {p.Default}")}{(p.Enum is { Count: > 0 } e ? $"，可選 {string.Join("/", e.Take(8))}" : "")}）")));
        if (op.Paging.Type != OpenApiPagingType.None) parts.Add($"自動分頁（每頁 {op.Paging.PageSize} 筆，最多 {op.Paging.MaxPages} 頁）");
        parts.Add($"最多取回 {s.MaxRows:N0} 列");
        return string.Join("。", parts) + "。";
    }

    private static JsonObject Defaults(OpenApiEndpoint ep)
    {
        var o = new JsonObject();
        foreach (var p in ep.Parameters.Where(p => p.Default is not null)) o[p.Name] = p.Default!.DeepClone();
        return o;
    }

    // ───────────────────────── 呼叫 API ─────────────────────────

    private async Task<List<JsonObject>> RunAsync(DataSourceConnection connection, OpenApiSourceSettings s, OpenApiSpecInfo spec, OpenApiOperation op,
        JsonObject args, int maxRows, string? dataPath, CancellationToken ct, int? maxPages = null)
    {
        var ep = Endpoint(spec, op) ?? throw new KeyNotFoundException($"規格裡找不到 GET {op.Path}（API 可能改版了，請管理員重新讀取規格）。");
        var paging = op.Paging ?? new OpenApiPaging();
        var path = !string.IsNullOrWhiteSpace(dataPath) ? dataPath : op.DataPath;
        var rows = new List<JsonObject>();
        var pages = Math.Min(maxPages ?? paging.MaxPages, paging.Type == OpenApiPagingType.None ? 1 : Math.Max(1, paging.MaxPages));
        string? cursor = null;
        var seenCursors = new HashSet<string>();
        for (var page = 0; page < pages && rows.Count < maxRows; page++)
        {
            var pagingArgs = PagingArgs(paging, page, cursor);
            var (payload, _) = await GetAsync(connection, s, BuildUri(s, spec, ep, op, args, pagingArgs), ct);
            var batch = string.IsNullOrWhiteSpace(path) ? RowParser.ToRows(payload) : RowParser.FromPath(payload, path!);
            // 空回應（null / 空陣列）不要變成一列空資料
            if (payload is null || (payload is JsonArray { Count: 0 })) batch = [];
            rows.AddRange(batch.Take(maxRows - rows.Count));
            if (paging.Type == OpenApiPagingType.None || batch.Count == 0) break;
            if (paging.Type == OpenApiPagingType.Cursor)
            {
                cursor = RowParser.Select(payload, paging.NextPath ?? "") is JsonValue v ? v.ToString() : null;
                if (string.IsNullOrEmpty(cursor) || !seenCursors.Add(cursor)) break;
            }
            else if (batch.Count < paging.PageSize) break; // 最後一頁
        }
        if (rows.Count >= maxRows && maxRows == s.MaxRows)
            logger.LogWarning("REST API {Source} 的 {Op} 超過 {Max} 列，只取回前 {Max} 列", connection.Name, op.Key, maxRows, maxRows);
        return rows;
    }

    private static Dictionary<string, string>? PagingArgs(OpenApiPaging p, int page, string? cursor)
    {
        if (p.Type == OpenApiPagingType.None) return null;
        var d = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(p.SizeParam)) d[p.SizeParam.Trim()] = p.PageSize.ToString();
        switch (p.Type)
        {
            case OpenApiPagingType.Page: d[p.Param!.Trim()] = (p.StartAt + page).ToString(); break;
            case OpenApiPagingType.Offset: d[p.Param!.Trim()] = (page * p.PageSize).ToString(); break;
            case OpenApiPagingType.Cursor when cursor is not null: d[p.Param!.Trim()] = cursor; break;
        }
        return d;
    }

    /// <summary>API 伺服器網址：管理員填的優先，否則用規格裡的。</summary>
    private static Uri BaseUri(OpenApiSourceSettings s, OpenApiSpecInfo spec)
    {
        var raw = !string.IsNullOrWhiteSpace(s.BaseUrl) ? s.BaseUrl.Trim() : spec.BaseUrl;
        if (string.IsNullOrWhiteSpace(raw))
            throw new ArgumentException("規格裡沒有寫 API 伺服器網址，請在設定裡填「API 伺服器網址」。");
        if (!Uri.TryCreate(raw.TrimEnd('/') + "/", UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            throw new ArgumentException($"API 伺服器網址「{raw}」格式不對。");
        return u;
    }

    /// <summary>
    /// 組出請求網址：伺服器網址 + 規格路徑（路徑參數編碼後代入）+ 規格裡宣告過的查詢參數。
    /// 報表傳來的其他參數一律忽略；組出來的網址一定還在同一台伺服器上。
    /// </summary>
    public static Uri BuildUri(OpenApiSourceSettings s, OpenApiSpecInfo spec, OpenApiEndpoint ep, OpenApiOperation op, JsonObject args, Dictionary<string, string>? paging)
    {
        var baseUri = BaseUri(s, spec);
        var path = op.Path;
        var query = new List<KeyValuePair<string, string>>();
        foreach (var p in ep.Parameters)
        {
            var values = Values(args[p.Name]);
            if (values.Count == 0 && p.Default is not null) values = Values(p.Default);
            if (p.In == "path")
            {
                if (values.Count == 0 || string.IsNullOrEmpty(values[0]))
                    throw new ArgumentException($"缺少必填的路徑參數「{p.Name}」。");
                path = path.Replace("{" + p.Name + "}", Uri.EscapeDataString(values[0]), StringComparison.Ordinal);
            }
            else if (paging?.ContainsKey(p.Name) != true)
            {
                if (values.Count == 0 && p.Required) throw new ArgumentException($"缺少必填參數「{p.Name}」。");
                foreach (var v in values) query.Add(new(p.Name, v));
            }
        }
        if (paging is not null) query.AddRange(paging);
        if (s.Auth.Type == OpenApiAuthType.ApiKey && s.Auth.In == OpenApiKeyLocation.Query && !string.IsNullOrWhiteSpace(s.Auth.Name))
            query.Add(new(s.Auth.Name.Trim(), EnvExpander.Expand(s.Auth.Secret) ?? ""));

        var relative = path.TrimStart('/');
        // 參數值是「.」或「..」會變成上一層路徑（斜線已經編碼，不會切出新的路徑層）
        if (relative.Split('/').Any(seg => seg is "." or ".." || Uri.UnescapeDataString(seg) is "." or ".."))
            throw new ArgumentException("路徑參數不能是「.」或「..」。");
        var full = new Uri(baseUri, relative);
        var qs = string.Join("&", query.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
        var result = new UriBuilder(full) { Query = qs }.Uri;
        if (!SameOrigin(result, baseUri) || !result.AbsolutePath.StartsWith(baseUri.AbsolutePath, StringComparison.Ordinal))
            throw new ArgumentException("組出來的網址不在 API 伺服器上，已拒絕。");
        return result;
    }

    private static List<string> Values(JsonNode? n) => n switch
    {
        null => [],
        JsonArray a => a.Where(x => x is not null).Select(x => Scalar(x!)).Where(x => x.Length > 0).ToList(),
        _ => Scalar(n) is { Length: > 0 } v ? [v] : [],
    };

    private static string Scalar(JsonNode n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToJsonString().Trim('"');

    private async Task<(JsonNode? Payload, string Raw)> GetAsync(DataSourceConnection connection, OpenApiSourceSettings s, Uri uri, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Accept.ParseAdd("text/csv;q=0.5");
        ApplyAuth(req, s.Auth);
        var sw = Stopwatch.StartNew();
        var (text, status) = await SendAsync(connection, req, ct);
        logger.LogInformation("REST API {Source} GET {Path} → {Status}（{Ms} ms）", connection.Name, uri.AbsolutePath, (int)status, sw.ElapsedMilliseconds);
        if ((int)status is >= 300 and < 400)
            throw new InvalidOperationException($"API 回傳轉址（HTTP {(int)status}），為了安全不會跟著轉到別的網址。請確認 API 伺服器網址是否正確（例如 http 要改 https）。");
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"API 拒絕存取（HTTP {(int)status}）：請確認驗證方式與金鑰是否正確、這個帳號有沒有權限。");
        if ((int)status is < 200 or > 299)
            throw new InvalidOperationException($"API 回傳錯誤（HTTP {(int)status}）：{Snippet(text)}");
        if (string.IsNullOrWhiteSpace(text)) return (null, "");
        try
        {
            return (JsonNode.Parse(text), text);
        }
        catch (JsonException)
        {
            if (RowParser.TryParseCsv(text) is { } csv) return (new JsonArray(csv.Select(r => (JsonNode)r).ToArray()), text);
            throw new FormatException($"API 回傳的不是 JSON：{Snippet(text)}");
        }
    }

    private async Task<(string Text, HttpStatusCode Status)> SendAsync(DataSourceConnection connection, HttpRequestMessage req, CancellationToken ct)
    {
        var http = httpFactory.CreateClient(HttpClientName);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(connection.TimeoutSeconds, 5, 600)));
        try
        {
            using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (res.Content.Headers.ContentLength > MaxResponseBytes)
                throw new InvalidOperationException($"API 回應太大（{res.Content.Headers.ContentLength / 1024 / 1024} MB），上限 {MaxResponseBytes / 1024 / 1024} MB。請用參數縮小範圍或開啟分頁。");
            await using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int n;
            while ((n = await stream.ReadAsync(chunk, cts.Token)) > 0)
            {
                buffer.Write(chunk, 0, n);
                if (buffer.Length > MaxResponseBytes)
                    throw new InvalidOperationException($"API 回應超過 {MaxResponseBytes / 1024 / 1024} MB。請用參數縮小範圍或開啟分頁。");
            }
            var charset = res.Content.Headers.ContentType?.CharSet;
            var encoding = Encoding.UTF8;
            try { if (!string.IsNullOrEmpty(charset)) encoding = Encoding.GetEncoding(charset.Trim('"')); } catch (ArgumentException) { }
            return (encoding.GetString(buffer.ToArray()), res.StatusCode);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException($"API 沒有在 {connection.TimeoutSeconds} 秒內回應（{req.RequestUri?.Host}）。");
        }
        catch (HttpRequestException ex)
        {
            throw new HttpRequestException($"連不上 API（{req.RequestUri?.Host}）：{ex.Message}", ex);
        }
    }

    private static void ApplyAuth(HttpRequestMessage req, OpenApiAuth? auth)
    {
        if (auth is null) return;
        var secret = EnvExpander.Expand(auth.Secret) ?? "";
        switch (auth.Type)
        {
            case OpenApiAuthType.ApiKey when auth.In == OpenApiKeyLocation.Header && !string.IsNullOrWhiteSpace(auth.Name):
                req.Headers.TryAddWithoutValidation(auth.Name.Trim(), secret);
                break;
            case OpenApiAuthType.Bearer:
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                break;
            case OpenApiAuthType.Basic:
                var user = EnvExpander.Expand(auth.Username) ?? "";
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + secret)));
                break;
        }
    }

    private static bool SameOrigin(Uri a, Uri b) =>
        string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase)
        && a.Port == b.Port;

    private static string Snippet(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "（沒有內容）";
        var t = text.Trim();
        if (t.StartsWith('<')) return "（回傳的是網頁）";
        return t.Length > 300 ? t[..300] + "…" : t;
    }

    private static OpenApiSourceSettings Settings(DataSourceConnection c) =>
        c.OpenApi ?? throw new InvalidOperationException($"資料來源「{c.Name}」還沒有設定 REST API。");
}
