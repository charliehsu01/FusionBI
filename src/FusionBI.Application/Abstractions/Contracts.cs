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
    string? Error = null);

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

    Task<IReadOnlyList<JsonObject>> FetchAsync(DataSourceConnection connection, string tool, JsonObject args, CancellationToken ct);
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

public sealed record ReportSummary(string Id, string Title, string? Description, int PageCount, int VisualCount, DateTimeOffset UpdatedAt);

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

public sealed record LlmMessage(
    LlmRole Role,
    string? Text,
    IReadOnlyList<LlmToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    bool IsError = false)
{
    public static LlmMessage User(string text) => new(LlmRole.User, text);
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

public sealed record LlmResponse(string? Text, IReadOnlyList<LlmToolCall> ToolCalls, string? StopReason, LlmUsage? Usage);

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

public sealed class LlmNotConfiguredException() : InvalidOperationException("尚未設定 AI 模型。請到「設定 → AI 模型」選擇 Azure OpenAI 或 Anthropic Claude 並填入金鑰。");

public sealed class LlmProviderException(string message, Exception? inner = null) : Exception(message, inner);
