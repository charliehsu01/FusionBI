using FusionBI.Application.Abstractions;
using FusionBI.Infrastructure.Llm;
using Xunit;

namespace FusionBI.UnitTests;

public class FoundryTests
{
    [Theory]
    [InlineData("https://contoso.services.ai.azure.com", "https://contoso.services.ai.azure.com")]
    [InlineData("https://contoso.services.ai.azure.com/models", "https://contoso.services.ai.azure.com")]
    [InlineData("https://contoso.services.ai.azure.com/openai/v1/", "https://contoso.services.ai.azure.com")]
    [InlineData("https://contoso.services.ai.azure.com/anthropic", "https://contoso.services.ai.azure.com")]
    [InlineData("https://contoso.services.ai.azure.com/api/projects/sales", "https://contoso.services.ai.azure.com")]
    [InlineData(" https://contoso.openai.azure.com/ ", "https://contoso.openai.azure.com")]
    public void NormalizesEndpointToResourceRoot(string input, string expected) =>
        Assert.Equal(expected, LlmClientFactory.FoundryRoot(input));

    [Fact]
    public void RejectsInvalidEndpoint() =>
        Assert.ThrowsAny<LlmProviderException>(() => LlmClientFactory.FoundryRoot("contoso"));
}

public class OpenAiProviderTests
{
    [Theory]
    [InlineData("https://api.openai.com/v1", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://api.openai.com/v1/", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://api.openai.com", "https://api.openai.com/v1/chat/completions")]
    [InlineData("", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://gateway.contoso.com/openai/v1", "https://gateway.contoso.com/openai/v1/chat/completions")]
    [InlineData("https://gateway.contoso.com/v1/chat/completions", "https://gateway.contoso.com/v1/chat/completions")]
    public void NormalizesBaseUrl(string input, string expected) =>
        Assert.Equal(expected, LlmClientFactory.OpenAiUrl(input));

    [Fact]
    public void RejectsInvalidBaseUrl() =>
        Assert.ThrowsAny<LlmProviderException>(() => LlmClientFactory.OpenAiUrl("api.openai.com"));

    [Fact]
    public void ResolveKeepsSettingsAndDefaults()
    {
        var r = LlmClientFactory.Resolve(new FusionBI.Domain.Settings.LlmSettings
        {
            Provider = FusionBI.Domain.Settings.LlmProvider.OpenAi,
            OpenAi = new FusionBI.Domain.Settings.OpenAiSettings { ApiKey = "sk-test", Model = "gpt-6-luna", BaseUrl = "", Organization = "org-1" },
        });
        Assert.Equal("gpt-6-luna", r.OpenAi.Model);
        Assert.Equal("org-1", r.OpenAi.Organization);
        Assert.True(r.OpenAi.IsConfigured);
    }
}
