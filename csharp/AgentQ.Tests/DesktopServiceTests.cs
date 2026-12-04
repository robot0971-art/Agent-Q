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
    private static string FindRepoFile(params string[] pathSegments)
    {
        var directory = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (directory is not null)
        {
            var parts = new string[pathSegments.Length + 1];
            parts[0] = directory.FullName;
            System.Array.Copy(pathSegments, 0, parts, 1, pathSegments.Length);
            var candidate = System.IO.Path.Combine(parts);
            if (System.IO.File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new System.IO.FileNotFoundException("Could not find repository file.", string.Join("/", pathSegments));
    }

    private static async Task AssertLocalServerStoppedRespondingAsync(string url)
    {
        // The wrapper PID disappearing is not enough: the node server is a grandchild and
        // previously survived Process.Kill(entireProcessTree: true).
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var response = await client.GetAsync(url);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return;
            }

            await Task.Delay(200);
        }

        Assert.Fail($"Local server still responds after stop: {url}");
    }

    private sealed class CapturingLlmProvider(string responseText) : ILlmProvider
    {
        public string Name => "capturing";

        public string DefaultModel => "vision-test";

        public ChatContext? LastContext { get; private set; }

        public Task<ChatResponse> GenerateResponseAsync(
            ChatContext context,
            IEnumerable<ToolDefinition> tools,
            CancellationToken ct = default)
        {
            LastContext = context;
            return Task.FromResult(new ChatResponse
            {
                Model = DefaultModel,
                Content = [ChatContent.CreateText(responseText)]
            });
        }

        public async IAsyncEnumerable<StreamChunk> GenerateStreamAsync(
            ChatContext context,
            IEnumerable<ToolDefinition> tools,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class CapturingLlmProviderFactory(ILlmProvider provider) : IDesktopLlmProviderFactory
    {
        public ILlmProvider CreateProvider(ProviderConfiguration config) => provider;
    }

    private static DesktopPlanCommandService CreateDesktopPlanCommandService(WorkerExecutionPipeline pipeline)
    {
        var approvalPipeline = new WorkerExecutionPipeline(
            new WorkerPlanPreviewBuilder(),
            new AutoFixLoopGuard(),
            new WorkerScaffoldExecutor());
        var checkpointWorkflow = new DesktopPlanCheckpointWorkflowService(
            new DesktopPlanWorkflowService(),
            new DesktopCheckpointWorkflowService(new AgentCheckpointService(), new DesktopGitService()),
            new DesktopPlanApprovalPreviewService(
                new AgentPlanWorkerPlanAdapter(),
                approvalPipeline));

        return new DesktopPlanCommandService(
            checkpointWorkflow,
            new DesktopWorkspaceContextWorkflowService(
                new WorkspaceAnalysisService(),
                new ProjectAgentConfigService(),
                new AgentSessionSummaryService(),
                checkpointWorkflow,
                new DesktopLearningSuggestionService(),
                new DesktopPlanApprovalPreviewService(
                    new AgentPlanWorkerPlanAdapter(),
                    approvalPipeline)),
            pipeline);
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "agentq-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteProjectSkill(
        string skillDirectory,
        string id,
        string title,
        int priority,
        string trigger,
        string content)
    {
        File.WriteAllText(
            Path.Combine(skillDirectory, id + ".md"),
            $"""
            ---
            id: {id}
            title: {title}
            priority: {priority}
            taskKinds: feature
            triggers: {trigger}
            excludes: 수정,fix
            ---
            {content}
            """);
    }

    private static bool ProjectScaffoldIntegrationEnabled() =>
        string.Equals(
            Environment.GetEnvironmentVariable("AGENTQ_RUN_SCAFFOLD_INTEGRATION"),
            "1",
            StringComparison.Ordinal);

    private static ProjectScaffoldIntentModel PortfolioIntent() => new()
    {
        ProjectType = "portfolio",
        Language = "javascript",
        Framework = "vite-react",
        Style = "unspecified"
    };

    private static ProjectScaffoldPlanModel PortfolioPlan() => new()
    {
        Name = "portfolio vite-react scaffold",
        Files = ["package.json", "index.html", "vite.config.js", "src/main.jsx", "src/App.jsx", "src/styles.css"],
        VerificationCommands = ["npm install", "npm run build"]
    };

    private static ProjectScaffoldIntentModel PythonDataAnalysisIntent() => new()
    {
        ProjectType = "data-analysis-tool",
        Language = "python",
        Framework = "python-cli",
        Style = "unspecified"
    };

    private static ProjectScaffoldPlanModel PythonDataAnalysisPlan() => new()
    {
        Name = "Python data analysis CLI scaffold",
        Files = ["README.md", "requirements.txt", "src/main.py", "src/analyzer.py", "data/.gitkeep", "tests/test_analyzer.py"],
        VerificationCommands = ["python -m pytest"]
    };

    private static ProjectScaffoldIntentModel FastApiIntent() => new()
    {
        ProjectType = "api-server",
        Language = "python",
        Framework = "fastapi",
        Style = "unspecified"
    };

    private static ProjectScaffoldPlanModel FastApiPlan() => new()
    {
        Name = "FastAPI service scaffold",
        Files = ["README.md", "requirements.txt", "app/main.py", "app/routes.py", "tests/test_app.py"],
        VerificationCommands = ["python -m pytest"]
    };

    private static ProjectScaffoldIntentModel TestScaffoldIntent() => new()
    {
        ProjectType = "test-scaffold",
        Language = "batch",
        Framework = "cmd",
        Style = "unspecified"
    };

    private static ProjectScaffoldPlanModel TestCommandPlan() => new()
    {
        Name = "test scaffold",
        Files = ["test.cmd"],
        VerificationCommands = ["cmd /c .\\test.cmd"]
    };

    private static ProjectScaffoldPlanRecord RegisterScaffoldPlan(
        ProjectScaffoldPlanRegistry registry,
        ProjectScaffoldIntentModel intent,
        ProjectScaffoldPlanModel plan,
        string? workspaceRoot = null) =>
        registry.Register(intent, plan, workspaceRoot ?? CreateTempDirectory());

    private static Dictionary<string, object?> ScaffoldToolInput(
        ProjectScaffoldPlanRecord record,
        bool includeSnapshot = true)
    {
        var input = new Dictionary<string, object?>
        {
            ["planId"] = record.PlanId,
            ["planHash"] = record.PlanHash
        };

        if (includeSnapshot)
        {
            input["intent"] = record.Intent;
            input["plan"] = record.Plan;
        }

        return input;
    }

    private static DesktopAgentService CreateDesktopAgentService(IHttpClientFactory httpClientFactory, ITool? webSearchTool = null)
    {
        var workspaceAnalysisService = new WorkspaceAnalysisService();
        return new DesktopAgentService(
            httpClientFactory,
            new LinkContentFetcher(httpClientFactory),
            new ProjectMemoryService(workspaceAnalysisService),
            new WorkspaceIndexer(),
            new EmbeddingIndexStore(),
            new DesktopEmbeddingClientFactory(),
            new FileMutationSnapshotService(),
            new ToolReplayService(),
            new WorkspaceSymbolIndexService(),
            workspaceAnalysisService,
            webSearchTool: webSearchTool);
    }

    private static async Task<List<ChatContent>> InvokeExecuteToolsAsync(
        DesktopAgentService service,
        IReadOnlyList<ChatContent> toolUses,
        ToolRegistry toolRegistry,
        IPermissionEnforcer permissionEnforcer,
        DesktopToolCallbacks callbacks,
        string workspaceRoot,
        TurnIntentClassification? turnIntent = null,
        TaskContract? taskContract = null)
    {
        var method = typeof(DesktopAgentService).GetMethod(
            "ExecuteToolsAsync",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        var task = (Task<List<ChatContent>>)method.Invoke(service, [
            toolUses,
            toolRegistry,
            permissionEnforcer,
            callbacks,
            workspaceRoot,
            AgentWorkMode.Coding,
            new List<FileChangeRecord>(),
            new List<string>(),
            new List<ToolReplayEntry>(),
            new Dictionary<string, int>(StringComparer.Ordinal),
            CancellationToken.None,
            turnIntent,
            null,
            taskContract
        ])!;
        return await task;
    }

    private static async Task<TurnIntentClassification> InvokeClassifyTurnIntentWithModelAsync(
        DesktopAgentService service,
        ProviderConfiguration config,
        string userText,
        TurnIntentClassification ruleClassification,
        DesktopToolCallbacks? callbacks = null)
    {
        var method = typeof(DesktopAgentService).GetMethod(
            "ClassifyTurnIntentWithModelAsync",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        var task = (Task<TurnIntentClassification>)method.Invoke(service, [
            config,
            userText,
            ruleClassification,
            callbacks ?? new DesktopToolCallbacks(),
            CancellationToken.None
        ])!;
        return await task;
    }

    private static async Task<ChatMessage> InvokeCreateUserMessageAsync(
        string userText,
        IReadOnlyList<DesktopAttachment> attachments)
    {
        var method = typeof(DesktopAgentService).GetMethod(
            "CreateUserMessageAsync",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);

        var task = (Task<ChatMessage>)method.Invoke(null, [
            userText,
            attachments,
            CancellationToken.None
        ])!;
        return await task;
    }

    private static async Task InvokeExecutePreparedProjectScaffoldVerificationAsync(
        DesktopAgentService service,
        ProjectScaffoldPlanningResult projectScaffoldPlan,
        ToolRegistry toolRegistry,
        IPermissionEnforcer permissionEnforcer,
        string workspaceRoot,
        List<string> executedCommands)
    {
        var method = typeof(DesktopAgentService).GetMethod(
            "ExecutePreparedProjectScaffoldVerificationAsync",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        var task = (Task)method.Invoke(service, [
            projectScaffoldPlan,
            toolRegistry,
            permissionEnforcer,
            new DesktopToolCallbacks(),
            workspaceRoot,
            AgentWorkMode.Coding,
            new List<FileChangeRecord>(),
            executedCommands,
            new List<ToolReplayEntry>(),
            new Dictionary<string, int>(StringComparer.Ordinal),
            CancellationToken.None
        ])!;
        await task;
    }

    private static async Task<string> InvokeBuildContextOnlyAsync(
        DesktopAgentService service,
        ProviderConfiguration config,
        string userText,
        string workspaceRoot,
        ProjectMemory projectMemory,
        ProjectAgentConfig? projectConfig,
        DesktopTaskProfile taskProfile,
        ProjectScaffoldPlanningResult projectScaffoldPlan,
        IReadOnlyList<AgentQSystemSkill> selectedSystemSkills)
    {
        var method = typeof(DesktopAgentService).GetMethod(
            "BuildContextOnlyAsync",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        var task = (Task<string>)method.Invoke(service, [
            config,
            userText,
            workspaceRoot,
            projectMemory,
            projectConfig,
            taskProfile,
            projectScaffoldPlan,
            selectedSystemSkills,
            CancellationToken.None
        ])!;
        return await task;
    }

    private static int ExtractProcessId(string text)
    {
        var line = text.Split(Environment.NewLine)
            .FirstOrDefault(value => value.StartsWith("Process ID:", StringComparison.Ordinal));
        Assert.False(string.IsNullOrWhiteSpace(line), "Expected local server result to include a Process ID line.");
        Assert.True(int.TryParse(line.Replace("Process ID:", string.Empty, StringComparison.Ordinal).Trim(), out var processId));
        return processId;
    }

    private sealed class AllowAllPermissionEnforcer : IPermissionEnforcer
    {
        public Task<bool> RequestPermissionAsync(string toolName, string description, string inputJson) =>
            Task.FromResult(true);
    }

    private sealed class RecordingPermissionEnforcer(Func<string, bool> decision) : IPermissionEnforcer
    {
        public List<string> RequestedTools { get; } = [];

        public Task<bool> RequestPermissionAsync(string toolName, string description, string inputJson)
        {
            RequestedTools.Add(toolName);
            return Task.FromResult(decision(toolName));
        }
    }

    private sealed class RecordingProjectScaffoldVerifyTool : ITool
    {
        public List<string> Commands { get; } = [];

        public string Name => "verify_project_scaffold";

        public string Description => "Records project scaffold verification commands for tests.";

        public object InputSchema => new { type = "object" };

        public bool RequiresPermission => false;

        public Task<ToolResult> ExecuteAsync(Dictionary<string, object?> input, CancellationToken ct = default)
        {
            var command = ReadCommand(input);
            Commands.Add(command);
            return Task.FromResult(ToolResult.Success(JsonSerializer.Serialize(new
            {
                succeeded = true,
                command,
                createdFiles = Array.Empty<string>(),
                skippedFiles = Array.Empty<string>(),
                issues = Array.Empty<string>(),
                verificationCommands = Array.Empty<string>()
            })));
        }

        private static string ReadCommand(IReadOnlyDictionary<string, object?> input)
        {
            if (!input.TryGetValue("command", out var value) || value == null)
            {
                return string.Empty;
            }

            if (value is string text)
            {
                return text;
            }

            return value is JsonElement { ValueKind: JsonValueKind.String } element
                ? element.GetString() ?? string.Empty
                : value.ToString() ?? string.Empty;
        }
    }

    private sealed class FakeWebSearchTool : ITool
    {
        public string Name => "web_search";

        public string Description => "Fake web search tool for tests.";

        public object InputSchema => new { type = "object" };

        public bool RequiresPermission => true;

        public Task<ToolResult> ExecuteAsync(Dictionary<string, object?> input, CancellationToken ct = default)
        {
            var query = input.TryGetValue("query", out var rawQuery)
                ? rawQuery?.ToString() ?? string.Empty
                : string.Empty;
            var payload = JsonSerializer.Serialize(new
            {
                query,
                source = "fake",
                resultCount = 1,
                results = new[]
                {
                    new
                    {
                        title = "Fake review result",
                        url = "https://example.com/review",
                        snippet = "A fake evidence snippet."
                    }
                }
            });
            return Task.FromResult(ToolResult.Success(payload));
        }
    }

    private sealed class StaticHttpMessageHandler(string content, HttpStatusCode statusCode = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(content, System.Text.Encoding.UTF8, "text/html")
            });
        }
    }

    private static async Task<CommandResult> RunCommandAsync(
        string workingDirectory,
        string fileName,
        string arguments,
        int timeoutSeconds)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                await ProcessTreeTerminator.KillAsync(process.Id);
            }

            throw new TimeoutException($"{fileName} {arguments} timed out after {timeoutSeconds} seconds.");
        }

        return new CommandResult(
            process.ExitCode,
            await stdoutTask,
            await stderrTask);
    }

    private static async Task<string> WaitForFileTextAsync(string path, string expectedText)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            if (File.Exists(path))
            {
                var contents = await File.ReadAllTextAsync(path);
                if (contents.Contains(expectedText, StringComparison.Ordinal))
                {
                    return contents;
                }
            }

            await Task.Delay(50);
        }

        return File.Exists(path) ? await File.ReadAllTextAsync(path) : string.Empty;
    }

    private sealed record CommandResult(int ExitCode, string StandardOutput, string StandardError)
    {
        public string CombinedOutput => string.Join(Environment.NewLine, StandardOutput, StandardError).Trim();
    }

    private static void SaveTestPng(
        string path,
        int width,
        int height,
        Func<int, int, (byte R, byte G, byte B)> colorAt)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (r, g, b) = colorAt(x, y);
                var offset = (y * stride) + (x * 4);
                pixels[offset] = b;
                pixels[offset + 1] = g;
                pixels[offset + 2] = r;
                pixels[offset + 3] = 255;
            }
        }

        var bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            pixels,
            stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private sealed class StubHttpClientFactory(
        string content,
        HttpStatusCode statusCode = HttpStatusCode.OK,
        string contentType = "text/plain") : IHttpClientFactory, IDisposable
    {
        private readonly StubHttpMessageHandler _handler = new(content, statusCode, contentType);

        public HttpRequestMessage? LastRequest => _handler.LastRequest;

        public string LastRequestBody => _handler.LastRequestBody;

        public HttpClient CreateClient(string name)
        {
            return new HttpClient(_handler, disposeHandler: false);
        }

        public void Dispose()
        {
            _handler.Dispose();
        }
    }

    private static string ChatResponse(string content)
    {
        return JsonSerializer.Serialize(new
        {
            id = "chatcmpl_test",
            model = "intent-test",
            choices = new[]
            {
                new
                {
                    index = 0,
                    message = new
                    {
                        role = "assistant",
                        content
                    },
                    finish_reason = "stop"
                }
            }
        });
    }

    private static string ToolCallResponse(string toolCallId, string toolName, object arguments)
    {
        return JsonSerializer.Serialize(new
        {
            id = "chatcmpl_tool_test",
            model = "intent-test",
            choices = new[]
            {
                new
                {
                    index = 0,
                    message = new
                    {
                        role = "assistant",
                        content = (string?)null,
                        tool_calls = new[]
                        {
                            new
                            {
                                id = toolCallId,
                                type = "function",
                                function = new
                                {
                                    name = toolName,
                                    arguments = JsonSerializer.Serialize(arguments)
                                }
                            }
                        }
                    },
                    finish_reason = "tool_calls"
                }
            }
        });
    }

    private static string StreamTextResponse(string content)
    {
        var chunk = JsonSerializer.Serialize(new
        {
            id = "chatcmpl_stream_text",
            choices = new[]
            {
                new
                {
                    index = 0,
                    delta = new
                    {
                        role = "assistant",
                        content
                    },
                    finish_reason = "stop"
                }
            }
        });
        return $"data: {chunk}\n\ndata: [DONE]\n\n";
    }

    private static string StreamToolCallResponse(string toolCallId, string toolName, object arguments)
    {
        var chunk = JsonSerializer.Serialize(new
        {
            id = "chatcmpl_stream_tool",
            choices = new[]
            {
                new
                {
                    index = 0,
                    delta = new
                    {
                        role = "assistant",
                        tool_calls = new[]
                        {
                            new
                            {
                                index = 0,
                                id = toolCallId,
                                type = "function",
                                function = new
                                {
                                    name = toolName,
                                    arguments = JsonSerializer.Serialize(arguments)
                                }
                            }
                        }
                    },
                    finish_reason = "tool_calls"
                }
            }
        });
        return $"data: {chunk}\n\ndata: [DONE]\n\n";
    }

    private sealed class SequentialStubHttpClientFactory(params string[] contents) : IHttpClientFactory, IDisposable
    {
        private readonly SequentialStubHttpMessageHandler _handler = new(contents);

        public IReadOnlyList<string> RequestBodies => _handler.RequestBodies;

        public HttpClient CreateClient(string name)
        {
            return new HttpClient(_handler, disposeHandler: false);
        }

        public void Dispose()
        {
            _handler.Dispose();
        }
    }

    private sealed class SequentialStubHttpMessageHandler(params string[] contents) : HttpMessageHandler
    {
        private readonly Queue<string> _contents = new(contents);
        private readonly List<string> _requestBodies = [];

        public IReadOnlyList<string> RequestBodies => _requestBodies;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _requestBodies.Add(request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult() ?? string.Empty);
            var content = _contents.Count > 0 ? _contents.Dequeue() : ChatResponse(string.Empty);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class StubHttpMessageHandler(
        string content,
        HttpStatusCode statusCode,
        string contentType) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        public string LastRequestBody { get; private set; } = string.Empty;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastRequestBody = request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult() ?? string.Empty;
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(content, System.Text.Encoding.UTF8, contentType)
            });
        }
    }

    private sealed class RealHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class FakeEmbeddingClient : IEmbeddingClient
    {
        public Task<IReadOnlyList<float[]>> CreateEmbeddingsAsync(
            IReadOnlyList<string> inputs,
            string model,
            CancellationToken ct = default)
        {
            IReadOnlyList<float[]> vectors = inputs
                .Select((_, index) => new[] { (float)index, (float)(index + 1) })
                .ToList();
            return Task.FromResult(vectors);
        }
    }

    private static string ExtractMcpText(JsonElement result)
    {
        return result.GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;
    }

    private sealed class FakeMcpClient(JsonElement callResult) : IMcpClient
    {
        public string LastToolName { get; private set; } = string.Empty;

        public JsonElement LastArguments { get; private set; }

        public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(McpServerConfig server, CancellationToken ct = default)
        {
            IReadOnlyList<McpToolInfo> tools =
            [
                new McpToolInfo
                {
                    Name = "scene/read-object",
                    Description = "Read a scene object.",
                    InputSchema = JsonSerializer.SerializeToElement(new { type = "object" })
                }
            ];
            return Task.FromResult(tools);
        }

        public Task<JsonElement> CallToolAsync(McpServerConfig server, string toolName, JsonElement arguments, CancellationToken ct = default)
        {
            LastToolName = toolName;
            LastArguments = arguments.Clone();
            return Task.FromResult(callResult.Clone());
        }
    }
}
