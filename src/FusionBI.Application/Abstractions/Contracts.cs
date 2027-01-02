using System.Text.Json.Nodes;
using FusionBI.Domain.Modeling;
using FusionBI.Domain.Reports;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Sources;

namespace FusionBI.Application.Abstractions;

// =====================================================================
// 資料來源（MCP connectors）
// =====================================================================

public sealed record McpToolInfo(string Name, string? Description, JsonNode? InputSchema);

public sealed record CatalogField(string Name, string? Type, string? Description, string? Role = null);

/// <summary>目錄中的一個資料集：AI 與使用者都從這裡知道「有什麼資料、怎麼取」。</summary>
public sealed record CatalogDataset(
    string Source,
    string Key,
    string Name,
    string? Description,
    string FetchTool,
    JsonObject DefaultArgs,
    JsonNode? InputSchema,
    IReadOnlyList<CatalogField> Fields,
    IReadOnlyList<JsonObject> SampleRows,
    string? FetchHint = null,
    string? Error = null,
    /// <summary>選填：同一個來源內的分組，例如 Tableau 的「已發佈資料來源」與「工作簿檢視」。</summary>
    string? Group = null,
    /// <summary>選填：加進報表時建議的資料表名稱（自訂資料集用使用者取的英文名稱）。</summary>
    string? SuggestedName = null);

public sealed record SourceCatalog(
    string SourceId,
    string SourceName,
    DataSourceKind Kind,
    IReadOnlyList<CatalogDataset> Datasets,
    string? Error = null,
    /// <summary>目錄還在背景讀取中（第一次讀取或設定剛變更），前端稍後再取一次即可。</summary>
    bool Loading = false,
    /// <summary>目錄內容的讀取時間；來自快取時可能比現在早。</summary>
    DateTimeOffset? FetchedAt = null);

/// <summary>存在磁碟上的目錄快取（重啟後也能立即顯示，背景再更新）。</summary>
public sealed record CachedSourceCatalog(string Key, DateTimeOffset FetchedAt, SourceCatalog Catalog);

public interface ICatalogCacheStore
{
    Task<CachedSourceCatalog?> GetAsync(string sourceId, CancellationToken ct);
    Task SaveAsync(string sourceId, CachedSourceCatalog entry, CancellationToken ct);
}

public sealed record Catalog(
    IReadOnlyList<SourceCatalog> Sources,
    IReadOnlyList<Relationship> Relationships,
    string? Notes);

public sealed record ConnectionTestResult(bool Ok, int ToolCount, IReadOnlyList<string> Tools, string? Error, long ElapsedMs);

/// <summary>每種資料來源一個實作（Strategy）。新增資料來源類型 = 新增一個 connector。</summary>
public interface IDataSourceConnector
{
    DataSourceKind Kind { get; }

    Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(DataSourceConnection connection, CancellationToken ct);

    Task<SourceCatalog> DescribeAsync(DataSourceConnection connection, SemanticModel model, CancellationToken ct);

    /// <param name="dataPath">資料位置（JSON Pointer，例如 /data/data）；null = 自動找出資料列。</param>
    Task<IReadOnlyList<JsonObject>> FetchAsync(DataSourceConnection connection, string tool, JsonObject args, CancellationToken ct, string? dataPath = null);

    /// <summary>呼叫 tool 並回傳原始內容的結構（給「資料位置」選擇器像資料夾一樣瀏覽）。</summary>
    Task<DataShape> ExploreAsync(DataSourceConnection connection, string tool, JsonObject args, CancellationToken ct);
}

/// <summary>
/// 回傳內容結構中的一個節點。Kind：object（像資料夾，可以再展開）、array（一組資料，通常就是資料表）、value（單一值）。
/// FromString = 這一層原本是 JSON 文字，系統已經幫忙解開。
/// </summary>
public sealed record DataShapeNode(string Path, string Name, string Kind, int? Count, string? Preview, bool FromString, IReadOnlyList<DataShapeNode> Children);

/// <param name="AutoPath">「自動」會使用的位置（找不到時為 null，表示整份內容當成一列）。</param>
/// <param name="Raw">原始回傳（截斷），解析不出結構時讓使用者看實際收到什麼。</param>
public sealed record DataShape(DataShapeNode Root, string? AutoPath, string? Raw = null);

/// <summary>資料庫裡的一個資料表或檢視表（給管理員勾選要開放哪些）。</summary>
public sealed record DatabaseObject(string Schema, string Name, string Type);

/// <summary>管理員預覽資料表或自訂查詢的結果。</summary>
public sealed record DatabasePreview(IReadOnlyList<ColumnInfo> Columns, IReadOnlyList<JsonObject> Rows, bool Truncated, long ElapsedMs);

/// <summary>資料庫直接連線的管理功能：列出資料表、預覽查詢（只給系統管理員）。</summary>
public interface IDatabaseBrowser
{
    Task<IReadOnlyList<DatabaseObject>> ListObjectsAsync(DataSourceConnection connection, CancellationToken ct);

    /// <param name="table">預覽開放的資料表（schema.名稱）；和 query 二選一。</param>
    /// <param name="query">預覽還沒存檔的自訂查詢。</param>
    Task<DatabasePreview> PreviewAsync(DataSourceConnection connection, string? table, DatabaseQuery? query, JsonObject args, int maxRows, CancellationToken ct);
}

/// <summary>REST API（OpenAPI）的管理功能：讀規格列出端點、預覽端點（只給系統管理員）。</summary>
public interface IOpenApiBrowser
{
    Task<FusionBI.Application.Sources.OpenApiSpecInfo> InspectAsync(DataSourceConnection connection, CancellationToken ct);

    Task<DatabasePreview> PreviewAsync(DataSourceConnection connection, OpenApiOperation operation, JsonObject args, int maxRows, CancellationToken ct);
}

public interface IConnectorRegistry
{
    IDataSourceConnector Get(DataSourceKind kind);
}

// =====================================================================
// 資料融合引擎
// =====================================================================

public sealed record LoadedDataset(string Name, IReadOnlyList<JsonObject> Rows);

public sealed record FusionQuery(string Id, string Sql, IReadOnlyDictionary<string, object?> Parameters);

/// <summary>多對一關聯：篩選「一」端時，會連帶篩選「多」端（Power BI 的單向篩選傳遞）。</summary>
public sealed record FusionRelationship(string ManyDataset, string ManyColumn, string OneDataset, string OneColumn);

public sealed record FusionRequest(
    IReadOnlyList<LoadedDataset> Datasets,
    IReadOnlyList<FilterSpec> Filters,
    IReadOnlyList<FusionQuery> Queries,
    int MaxRows,
    IReadOnlyList<FusionRelationship>? Relationships = null,
    IReadOnlyList<FusionView>? Views = null);

/// <summary>衍生資料表：在篩選與關聯傳遞之後建立為 VIEW。</summary>
public sealed record FusionView(string Name, string Sql);

public sealed record ColumnInfo(string Name, string Type);

public sealed record QueryResult(string Id, IReadOnlyList<ColumnInfo> Columns, IReadOnlyList<JsonObject> Rows, bool Truncated, string? Error);

public sealed record FusionResult(IReadOnlyList<QueryResult> Results, IReadOnlyList<string> Warnings);

/// <summary>
/// 把多個來源的資料載入同一個隔離的查詢引擎，套用篩選後執行 SQL。
/// 約定：原始資料表命名為 <see cref="FusionNaming.RawTable"/>，篩選後的資料表使用 dataset 名稱。
/// </summary>
public interface IFusionEngine
{
    Task<FusionResult> ExecuteAsync(FusionRequest request, CancellationToken ct);
}

public static class FusionNaming
{
    public static string RawTable(string dataset) => "__raw_" + dataset;
    public static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}

// =====================================================================
// 持久化
// =====================================================================

public sealed record ReportSummary(string Id, string Title, string? Description, int PageCount, int VisualCount, DateTimeOffset UpdatedAt,
    /// <summary>擁有者與分享（清單 API 只回傳給能管理的人）</summary>
    ReportSharing? Access = null,
    ReportAccessLevel MyAccess = ReportAccessLevel.None,
    string? OwnerName = null,
    /// <summary>有分享給別人或所有人</summary>
    bool Shared = false,
    /// <summary>是自己建立的報表（首頁「我的報表」）；沒有擁有者的舊報表對系統管理員也算自己的</summary>
    bool Mine = false,
    /// <summary>別人的報表怎麼分享給我：user = 指定分享給我、everyone = 分享給所有人；null = 不是分享來的（自己的，或系統管理員看到的）</summary>
    string? SharedVia = null,
    /// <summary>自己的報表分享給幾個人（只回傳給能管理的人）</summary>
    int ShareCount = 0,
    /// <summary>自己的報表有分享給所有人</summary>
    bool SharedEveryone = false,
    /// <summary>最後一次發佈快照的時間與到期時間（沒有發佈過 = null）</summary>
    DateTimeOffset? SnapshotPublishedAt = null,
    DateTimeOffset? SnapshotExpiresAt = null);

public interface IReportRepository
{
    Task<IReadOnlyList<ReportSummary>> ListAsync(CancellationToken ct);
    Task<ReportSpec?> GetAsync(string id, CancellationToken ct);
    Task SaveAsync(ReportSpec spec, CancellationToken ct);
    Task<bool> DeleteAsync(string id, CancellationToken ct);
}

/// <summary>系統設定儲存；實作負責機密欄位的加解密。</summary>
public interface ISettingsStore
{
    Task<AppSettings> GetAsync(CancellationToken ct);
    Task SaveAsync(AppSettings settings, CancellationToken ct);
}

public interface IModelStore
{
    Task<SemanticModel> GetAsync(CancellationToken ct);
    Task SaveAsync(SemanticModel model, CancellationToken ct);
}

// =====================================================================
// LLM（Azure OpenAI / Anthropic Claude）
// =====================================================================

public enum LlmRole { User, Assistant, Tool }

public sealed record LlmToolCall(string Id, string Name, JsonObject Arguments);

/// <summary>附在使用者訊息上的圖片（例如參考的報表樣式截圖）。</summary>
public sealed record LlmImage(string MediaType, string Base64)
{
    public const int MaxCount = 4;
    public const int MaxBytes = 5 * 1024 * 1024;
    private static readonly string[] Allowed = ["image/png", "image/jpeg", "image/webp", "image/gif"];

    public string DataUrl => $"data:{MediaType};base64,{Base64}";

    /// <summary>解析前端送來的 data URL（data:image/png;base64,...），格式或大小不符時丟 ArgumentException。</summary>
    public static IReadOnlyList<LlmImage> Parse(IReadOnlyList<string>? dataUrls)
    {
        if (dataUrls is null || dataUrls.Count == 0) return [];
        if (dataUrls.Count > MaxCount) throw new ArgumentException($"一次最多附 {MaxCount} 張圖片。");
        var list = new List<LlmImage>();
        foreach (var url in dataUrls)
        {
            const string prefix = "data:";
            var comma = url?.IndexOf(',') ?? -1;
            var header = comma > 0 ? url![..comma] : "";
            if (!header.StartsWith(prefix, StringComparison.Ordinal) || !header.EndsWith(";base64", StringComparison.Ordinal))
                throw new ArgumentException("圖片格式不正確（需要 data URL）。");
            var type = header[prefix.Length..^";base64".Length].ToLowerInvariant();
            if (!Allowed.Contains(type)) throw new ArgumentException("只支援 PNG、JPEG、WebP、GIF 圖片。");
            var data = url![(comma + 1)..];
            if ((long)data.Length * 3 / 4 > MaxBytes) throw new ArgumentException("單張圖片不能超過 5 MB。");
            if (data.Length == 0 || !Convert.TryFromBase64String(data, new byte[data.Length * 3 / 4 + 3], out _))
                throw new ArgumentException("圖片內容不是有效的 base64。");
            list.Add(new LlmImage(type, data));
        }
        return list;
    }
}

public sealed record LlmMessage(
    LlmRole Role,
    string? Text,
    IReadOnlyList<LlmToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    bool IsError = false,
    IReadOnlyList<LlmImage>? Images = null,
    JsonArray? Raw = null)
{
    /// <summary>
    /// 把模型的回覆原樣放回對話（多步驟工具呼叫用）。會保留供應商原生的內容（例如 Claude 的 thinking 區塊）：
    /// 開啟思考的模型在工具結果之後，前一輪的思考區塊必須原封不動送回。
    /// </summary>
    public static LlmMessage FromResponse(LlmResponse response, IReadOnlyList<LlmToolCall>? calls = null) =>
        new(LlmRole.Assistant, response.Text, calls ?? response.ToolCalls, Raw: response.Raw);

    public static LlmMessage User(string text, IReadOnlyList<LlmImage>? images = null) =>
        new(LlmRole.User, text, Images: images is { Count: > 0 } ? images : null);
    public static LlmMessage Assistant(string? text, IReadOnlyList<LlmToolCall>? calls = null) => new(LlmRole.Assistant, text, calls);
    public static LlmMessage ToolResult(string callId, string content, bool isError = false) => new(LlmRole.Tool, content, null, callId, isError);
}

public sealed record LlmToolDefinition(string Name, string Description, JsonObject InputSchema);

public sealed record LlmRequest(
    string System,
    IReadOnlyList<LlmMessage> Messages,
    IReadOnlyList<LlmToolDefinition> Tools,
    string? ForceTool = null);

public sealed record LlmUsage(int InputTokens, int OutputTokens);

/// <param name="Raw">供應商原生的回覆內容（Anthropic 的 content 區塊，含 thinking）；送回對話時原樣使用。</param>
public sealed record LlmResponse(string? Text, IReadOnlyList<LlmToolCall> ToolCalls, string? StopReason, LlmUsage? Usage, JsonArray? Raw = null);

/// <summary>統一的 LLM 介面（含 tool calling），讓上層服務不需要知道是哪一家模型。</summary>
public interface ILlmClient
{
    string DisplayName { get; }
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct);
}

public interface ILlmClientFactory
{
    /// <summary>依目前設定建立 client；尚未設定時回傳 null。</summary>
    Task<ILlmClient?> CreateAsync(CancellationToken ct);
    ILlmClient Create(LlmSettings settings);
}

public sealed class LlmNotConfiguredException() : InvalidOperationException("尚未設定 AI 模型。請到「設定 → AI 模型」選擇 OpenAI、Azure OpenAI、Azure AI Foundry 或 Anthropic Claude 並填入金鑰。");

/// <summary>報表還沒有資料集：Copilot 只能用報表加入的資料集，不能產生報表（也不會改用範例資料）。</summary>
public sealed class NoReportDatasetsException() : ArgumentException("這份報表還沒有資料集。請先按「加入資料集」選擇要用的資料，Copilot 只會用報表加入的資料集。");

public sealed class LlmProviderException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>有附圖片時呼叫失敗：多半是模型不支援看圖，補上提示。</summary>
    public static LlmProviderException WithImageHint(LlmProviderException ex) =>
        new("附上的圖片可能不被目前的 AI 模型支援（需要能看圖的模型，例如 GPT-4o / GPT-4.1 / GPT-5 或 Claude）。原始錯誤：" + ex.Message, ex);
}

/// <summary>模型沒有照要求呼叫工具時，給使用者看得懂的原因。</summary>
public static class LlmHint
{
    public static string NoToolCall(LlmResponse response) => response.StopReason switch
    {
        "max_tokens" or "length" =>
            "（模型的輸出長度用完了，通常是思考或報表內容太長。請到「設定 → AI 模型 → 進階」把「最大輸出 tokens」調高到 32000 左右再試。）",
        _ when !string.IsNullOrWhiteSpace(response.Text) => "模型回覆：" + (response.Text.Length > 300 ? response.Text[..300] + "…" : response.Text),
        _ => $"（結束原因：{response.StopReason ?? "未知"}）",
    };
}
