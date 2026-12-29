using FusionBI.Application.Abstractions;
using FusionBI.Application.Common;

namespace FusionBI.Application.Ai;

/// <summary>
/// 包住真正的 AI client：使用者選了簡體中文或英文時，在系統提示最後加上「用這種語言回答」。
/// 所有 AI 功能（Copilot、建立報表、整理需求、HTML 區塊）都經過這裡，不用各自處理。
/// </summary>
public sealed class LanguageAwareLlmClient(ILlmClient inner) : ILlmClient
{
    public ILlmClient Inner => inner;
    public string DisplayName => inner.DisplayName;

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        var instruction = UiLanguage.AiInstruction(UiLanguage.Current);
        return inner.CompleteAsync(instruction is null ? request : request with { System = request.System + instruction }, ct);
    }
}
