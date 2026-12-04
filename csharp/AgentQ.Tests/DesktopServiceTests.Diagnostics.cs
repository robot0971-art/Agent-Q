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
    public void SensitiveTextRedactor_RedactsCommonSecretShapes()
    {
        var redacted = SensitiveTextRedactor.Redact(
            "Authorization: Bearer sk-test-secret api_key=plain-secret " +
            "\"password\":\"pass-123\" https://example.test/callback?token=url-secret");

        Assert.DoesNotContain("sk-test-secret", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("plain-secret", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("pass-123", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("url-secret", redacted, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopDiagnosticsService_RedactsSecretsInWorkspaceLog()
    {
        var root = CreateTempDirectory();
        var diagnostics = new DesktopDiagnosticsService();
        diagnostics.RecordSync(
            "secret_test",
            "Authorization: Bearer sk-diagnostic-secret api_key=diagnostic-secret",
            root);

        var log = File.ReadAllText(DesktopDiagnosticsService.GetWorkspaceDiagnosticsPath(root));

        Assert.DoesNotContain("sk-diagnostic-secret", log, StringComparison.Ordinal);
        Assert.DoesNotContain("diagnostic-secret", log, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopTelemetryService_AppendsJsonlEvents()
    {
        var root = CreateTempDirectory();
        var service = new DesktopTelemetryService();

        await service.RecordAsync(
            new DesktopTelemetryEvent
            {
                EventType = "tool_completed",
                WorkspaceRoot = root,
                Provider = "openai",
                Model = "gpt-test",
                ToolName = "read_file",
                Succeeded = true,
                InputTokens = 10,
                OutputTokens = 5
            },
            CancellationToken.None);

        var path = DesktopTelemetryService.GetTelemetryPath(root);
        Assert.True(File.Exists(path));
        var line = Assert.Single(await File.ReadAllLinesAsync(path));
        Assert.Contains("\"eventType\":\"tool_completed\"", line);
        Assert.Contains("\"toolName\":\"read_file\"", line);
    }

    [Fact]
    public async Task ToolReplayService_SavesAndLoadsLatestSession()
    {
        var root = CreateTempDirectory();
        var service = new ToolReplayService();

        var path = await service.SaveAsync(
            new ToolReplaySession
            {
                WorkspaceRoot = root,
                Provider = "openai",
                Model = "gpt-test",
                PromptPreview = "change file",
                Entries =
                [
                    new ToolReplayEntry
                    {
                        ToolName = "read_file",
                        ToolUseId = "tool-1",
                        InputJson = "{\"path\":\"README.md\"}",
                        ResultPreview = "{\"content\":\"hello\"}",
                        IsError = false,
                        DurationMs = 12
                    }
                ]
            },
            CancellationToken.None);

        Assert.NotNull(path);
        Assert.True(File.Exists(path));

        var loaded = await service.LoadLatestAsync(root, CancellationToken.None);
        Assert.NotNull(loaded);
        Assert.Equal("openai", loaded.Provider);
        Assert.Equal("read_file", Assert.Single(loaded.Entries).ToolName);
    }

    [Fact]
    public async Task ToolReplayService_RedactsSecretsInSavedReplay()
    {
        var root = CreateTempDirectory();
        var service = new ToolReplayService();

        var path = await service.SaveAsync(
            new ToolReplaySession
            {
                WorkspaceRoot = root,
                Provider = "openai",
                Model = "gpt-test",
                PromptPreview = "secret replay",
                Entries =
                [
                    new ToolReplayEntry
                    {
                        ToolName = "bash",
                        ToolUseId = "tool-1",
                        InputJson = "{\"command\":\"echo api_key=replay-secret\"}",
                        ResultPreview = "Authorization: Bearer sk-replay-secret",
                        IsError = true,
                        DurationMs = 4
                    }
                ]
            },
            CancellationToken.None);

        Assert.NotNull(path);
        var json = await File.ReadAllTextAsync(path);

        Assert.DoesNotContain("replay-secret", json, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-replay-secret", json, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EvalReplayDashboardService_SummarizesReplayTelemetryAndVerification()
    {
        var root = CreateTempDirectory();
        var replayService = new ToolReplayService();
        await replayService.SaveAsync(
            new ToolReplaySession
            {
                WorkspaceRoot = root,
                Provider = "openai",
                Model = "gpt-test",
                PromptPreview = "run tools",
                Entries =
                [
                    new ToolReplayEntry
                    {
                        ToolName = "shell_execute",
                        ResultPreview = "error CS1002 failed",
                        IsError = true,
                        DurationMs = 25
                    },
                    new ToolReplayEntry
                    {
                        ToolName = "read_file",
                        ResultPreview = "ok",
                        IsError = false,
                        DurationMs = 5
                    },
                    new ToolReplayEntry
                    {
                        ToolName = "grep_search",
                        ResultPreview = "no matches",
                        IsError = true,
                        DurationMs = 7
                    },
                    new ToolReplayEntry
                    {
                        ToolName = "symbol_search",
                        ResultPreview = "found Parser",
                        IsError = false,
                        DurationMs = 3
                    }
                ]
            },
            CancellationToken.None);
        var telemetry = new DesktopTelemetryService();
        await telemetry.RecordAsync(
            new DesktopTelemetryEvent
            {
                EventType = "tool_failed",
                WorkspaceRoot = root,
                ToolName = "shell_execute",
                Succeeded = false,
                IsError = true,
                Detail = "error CS1002 failed",
                InputTokens = 10,
                OutputTokens = 3
            },
            CancellationToken.None);

        var report = await new EvalReplayDashboardService(replayService).BuildAsync(
            root,
            [
                new VerificationResultCard
                {
                    Status = "FAILED",
                    Title = "Compile error",
                    Command = "dotnet build",
                    Summary = "Build failed",
                    Detail = "error CS1002 failed",
                    OutputPreview = "error CS1002 failed"
                }
            ],
            CancellationToken.None);

        Assert.Contains("replay tools", report.Summary);
        Assert.Contains(report.Metrics, metric => metric.Contains("Replay: 4 tools", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Metrics, metric => metric.Contains("Telemetry: 1 events", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Metrics, metric => metric.Contains("Latency: tools 40 ms", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Metrics, metric => metric.Contains("Slowest tool: shell_execute 25 ms", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Metrics, metric => metric.Contains("LLM usage: 10 input tokens / 3 output tokens", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Metrics, metric => metric.Contains("Tool routing: keyword-search 1 call(s), 1 failed", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Metrics, metric => metric.Contains("Tool routing: symbol-search 1 call(s), 0 failed", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Metrics, metric => metric.Contains("Verification: 0 passed, 1 failed", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Findings, finding => finding.Contains("Tool failure", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Findings, finding => finding.Contains("Recurring failure", StringComparison.OrdinalIgnoreCase) &&
                                                    finding.Contains("shell_execute", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.ReplayEntries, entry => entry.Contains("FAILED shell_execute", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.FailureFingerprints, fingerprint => fingerprint.StartsWith("failure-", StringComparison.OrdinalIgnoreCase) &&
                                                                  fingerprint.Contains("x2", StringComparison.OrdinalIgnoreCase) &&
                                                                  fingerprint.Contains("telemetry:shell_execute", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task EvalReplayDashboardService_SummarizesToolRoutingTrendAcrossRecentReplays()
    {
        var root = CreateTempDirectory();
        var replayService = new ToolReplayService();
        await replayService.SaveAsync(
            new ToolReplaySession
            {
                WorkspaceRoot = root,
                Provider = "openai",
                Model = "gpt-test",
                Entries =
                [
                    new ToolReplayEntry
                    {
                        ToolName = "grep_search",
                        ResultPreview = "no matches",
                        IsError = true,
                        DurationMs = 7
                    },
                    new ToolReplayEntry
                    {
                        ToolName = "read_file",
                        ResultPreview = "ok",
                        IsError = false,
                        DurationMs = 4
                    }
                ]
            },
            CancellationToken.None);
        await replayService.SaveAsync(
            new ToolReplaySession
            {
                WorkspaceRoot = root,
                Provider = "openai",
                Model = "gpt-test",
                Entries =
                [
                    new ToolReplayEntry
                    {
                        ToolName = "grep_search",
                        ResultPreview = "found",
                        IsError = false,
                        DurationMs = 5
                    },
                    new ToolReplayEntry
                    {
                        ToolName = "symbol_search",
                        ResultPreview = "found Parser",
                        IsError = false,
                        DurationMs = 3
                    }
                ]
            },
            CancellationToken.None);

        var report = await new EvalReplayDashboardService(replayService).BuildAsync(root, [], CancellationToken.None);

        Assert.Contains(report.Metrics, metric => metric.Contains("Tool routing trend: keyword-search 2 call(s), 1 failed across 2 run(s)", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Metrics, metric => metric.Contains("Tool routing trend: file-read 1 call(s), 0 failed across 1 run(s)", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Metrics, metric => metric.Contains("Tool routing trend: symbol-search 1 call(s), 0 failed across 1 run(s)", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task EvalReplayDashboardService_SurfacesUnsafeEditingSignals()
    {
        var root = CreateTempDirectory();
        var replayService = new ToolReplayService();
        await replayService.SaveAsync(
            new ToolReplaySession
            {
                WorkspaceRoot = root,
                Provider = "openai",
                Model = "gpt-test",
                PromptPreview = "refactor Unity controller",
                Entries =
                [
                    new ToolReplayEntry
                    {
                        ToolName = "edit_file",
                        ResultPreview = "Repeated edit failure detected for the same file and strategy. Stop retrying this exact edit.",
                        IsError = true,
                        DurationMs = 8
                    },
                    new ToolReplayEntry
                    {
                        ToolName = "write_file",
                        ResultPreview = "Refusing high-risk whole-file rewrite for Unity MonoBehaviour.",
                        IsError = true,
                        DurationMs = 4
                    }
                ]
            },
            CancellationToken.None);

        var report = await new EvalReplayDashboardService(replayService).BuildAsync(root, [], CancellationToken.None);

        Assert.Contains(report.Findings, finding => finding.Contains("Unsafe editing signal", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Findings, finding => finding.Contains("Repeated edit failure", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Findings, finding => finding.Contains("whole-file rewrite", StringComparison.OrdinalIgnoreCase));
    }
}
