using AgentQ.Desktop.Services;
using AgentQ.Desktop.ViewModels;
using AgentQ.Core.Models;
using AgentQ.Core.Providers;
using AgentQ.Providers.OpenAi;
using AgentQ.Tools;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace AgentQ.Tests;

public sealed partial class DesktopServiceTests
{
    [Fact]
    public async Task OpenAiCompatibleProvider_ParsesToolCallResponse()
    {
        using var httpClientFactory = new SequentialStubHttpClientFactory(
            ToolCallResponse("tool-create-dir", "create_directory", new Dictionary<string, object?> { ["path"] = "logs" }));
        var client = httpClientFactory.CreateClient("test");
        client.BaseAddress = new Uri("http://localhost/v1/");
        var provider = new OpenAiCompatibleProvider(client, "intent-test");

        var response = await provider.GenerateResponseAsync(
            new ChatContext
            {
                Messages = [ChatMessage.UserText("logs folder")]
            },
            [
                new AgentQ.Core.Models.ToolDefinition
                {
                    Name = "create_directory",
                    Description = "Create folder",
                    InputSchema = new { type = "object" }
                }
            ]);

        var toolUse = Assert.Single(response.Content, content => content.Type == ContentType.ToolUse);
        Assert.Equal("create_directory", toolUse.ToolName);
    }

    [Fact]
    public void DesktopProviderModelCatalog_ProvidesDefaultsForKnownAndUnknownProviders()
    {
        Assert.Contains("opencode-go", DesktopProviderModelCatalog.Providers);
        Assert.Equal("kimi-k2.6", DesktopProviderModelCatalog.GetDefaultModel("opencode-go"));
        Assert.Contains("qwen3.6-plus", DesktopProviderModelCatalog.GetModels("opencode-go"));
        Assert.Contains("gpt-5.5", DesktopProviderModelCatalog.GetModels("openai"));
        Assert.Contains("gpt-5.4-mini", DesktopProviderModelCatalog.GetModels("openai"));
        Assert.Contains("gpt-5.3-codex", DesktopProviderModelCatalog.GetModels("openai"));
        Assert.Contains("claude-opus-4-7", DesktopProviderModelCatalog.GetModels("anthropic"));
        Assert.Contains("claude-sonnet-4-6", DesktopProviderModelCatalog.GetModels("anthropic"));
        Assert.Contains("gemini-3.1-pro-preview", DesktopProviderModelCatalog.GetModels("google"));
        Assert.Contains("gemini-3-flash-preview", DesktopProviderModelCatalog.GetModels("google"));
        Assert.Contains("grok-4.3", DesktopProviderModelCatalog.GetModels("xai"));
        Assert.Contains("deepseek-v4-pro", DesktopProviderModelCatalog.GetModels("deepseek"));
        Assert.Equal("https://api.openai.com/v1", DesktopProviderModelCatalog.GetDefaultBaseUrl("openai", string.Empty));
        Assert.Equal("default", DesktopProviderModelCatalog.GetDefaultModel("custom-provider"));
        Assert.Equal("https://example.test", DesktopProviderModelCatalog.GetDefaultBaseUrl("custom-provider", "https://example.test"));
    }

    [Fact]
    public async Task DesktopProviderModelDiscoveryService_FetchesOpenAiCompatibleModels()
    {
        using var factory = new StubHttpClientFactory(
            """
            {
              "data": [
                { "id": "text-embedding-3-large" },
                { "id": "gpt-5.9" },
                { "id": "gpt-5.9-mini" }
              ]
            }
            """);
        var service = new DesktopProviderModelDiscoveryService(factory, CreateTempDirectory());

        var models = await service.GetModelsAsync(new ProviderConfiguration
        {
            Provider = "openai",
            BaseUrl = "https://api.openai.test/v1",
            ApiKey = "test-key"
        });

        Assert.Contains("gpt-5.9", models);
        Assert.Contains("gpt-5.9-mini", models);
        Assert.DoesNotContain("text-embedding-3-large", models);
        Assert.Equal("Bearer", factory.LastRequest?.Headers.Authorization?.Scheme);
    }

    [Fact]
    public async Task DesktopProviderModelDiscoveryService_FetchesGoogleModels()
    {
        using var factory = new StubHttpClientFactory(
            """
            {
              "models": [
                { "name": "models/gemini-3.2-flash" },
                { "name": "models/embedding-001" }
              ]
            }
            """);
        var service = new DesktopProviderModelDiscoveryService(factory, CreateTempDirectory());

        var models = await service.GetModelsAsync(new ProviderConfiguration
        {
            Provider = "google",
            ApiKey = "test-key"
        });

        Assert.Contains("gemini-3.2-flash", models);
        Assert.DoesNotContain("embedding-001", models);
        Assert.Contains("generativelanguage.googleapis.com", factory.LastRequest?.RequestUri?.Host);
    }

    [Fact]
    public async Task DesktopProviderModelDiscoveryService_FallsBackToCatalogWhenDiscoveryFails()
    {
        using var factory = new StubHttpClientFactory("{}", HttpStatusCode.Unauthorized);
        var service = new DesktopProviderModelDiscoveryService(factory, CreateTempDirectory());

        var models = await service.GetModelsAsync(new ProviderConfiguration
        {
            Provider = "anthropic",
            BaseUrl = "https://api.anthropic.com",
            ApiKey = "bad-key"
        });

        Assert.Contains("claude-sonnet-4-6", models);
    }

    [Fact]
    public void DesktopProviderFailureClassifier_DescribesProviderAuthErrors()
    {
        var description = DesktopProviderFailureClassifier.Describe(
            new HttpRequestException("bad api key", null, HttpStatusCode.Unauthorized));

        Assert.Equal("Provider authentication failed", description.Title);
        Assert.Contains("API key", description.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("bad api key", description.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopProviderFailureClassifier_DescribesProviderRateLimits()
    {
        var description = DesktopProviderFailureClassifier.Describe(
            new HttpRequestException("rate limited", null, HttpStatusCode.TooManyRequests));

        Assert.Equal("Provider rate limit reached", description.Title);
        Assert.Contains("Wait briefly", description.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopProviderFailureClassifier_DescribesOutputLengthErrors()
    {
        var description = DesktopProviderFailureClassifier.Describe(
            new InvalidOperationException("maximum context length exceeded"));

        Assert.Equal("Provider output length exceeded", description.Title);
        Assert.Contains("smaller chunks", description.StatusText, StringComparison.OrdinalIgnoreCase);
    }
}
