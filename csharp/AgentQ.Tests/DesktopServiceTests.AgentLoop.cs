using AgentQ.Core.Models;
using AgentQ.Core.Providers;
using AgentQ.Desktop.Services;
using AgentQ.Desktop.ViewModels;
using AgentQ.Tools;
using System.Text.Json;
using Xunit;

namespace AgentQ.Tests;

public sealed partial class DesktopServiceTests
{
    private static async IAsyncEnumerable<StreamChunk> LoopChunks(params StreamChunk[] chunks)
    {
        foreach (var chunk in chunks)
        {
            yield return chunk;
            await Task.Yield();
        }
    }

    private static StreamChunk LoopText(string text) => new() { TextDelta = text };

    private static StreamChunk LoopToolCall(string id, string name, object input) => new()
    {
        ToolUseDelta = new ToolUseChunk
        {
            ToolId = id,
            ToolName = name,
            PartialInput = JsonSerializer.Serialize(input),
            IsComplete = true
        }
    };

    private sealed class LoopScriptedProvider(params Func<ChatContext, IAsyncEnumerable<StreamChunk>>[] turns) : ILlmProvider
    {
        public List<ChatContext> Requests { get; } = [];

        public string Name => "loop-scripted";

        public string DefaultModel => "loop-model";

        public Task<ChatResponse> GenerateResponseAsync(ChatContext context, IEnumerable<ToolDefinition> tools, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<StreamChunk> GenerateStreamAsync(ChatContext context, IEnumerable<ToolDefinition> tools, CancellationToken ct = default)
        {
            // Snapshot the history so later mutation by the loop does not change what we recorded.
            Requests.Add(new ChatContext
            {
                Model = context.Model,
                SystemPrompt = context.SystemPrompt,
                Messages = context.Messages.ToList()
            });
            var index = Math.Min(Requests.Count - 1, turns.Length - 1);
            return turns[index](context);
        }
    }

    private static AgentLoopRequest CreateLoopRequest(
        ILlmProvider provider,
        string root,
        string userText = "do it",
        IPermissionEnforcer? enforcer = null,
        int maxSteps = AgentLoop.DefaultMaxSteps,
        DesktopToolCallbacks? callbacks = null,
        params ITool[] tools)
    {
        var registry = new ToolRegistry();
        foreach (var tool in tools)
        {
            registry.Register(tool);
        }

        return new AgentLoopRequest(
            provider,
            new ProviderConfiguration(),
            registry,
            userText,
            root,
            AgentWorkMode.Coding,
            enforcer ?? new AllowAllPermissionEnforcer(),
            callbacks,
            MaxSteps: maxSteps);
    }

    private static AgentLoop CreateAgentLoop() => new(CreateToolExecutionPipeline());

    [Fact]
    public async Task AgentLoop_TextOnlyAnswerCompletesWithoutTools()
    {
        var provider = new LoopScriptedProvider(_ => LoopChunks(LoopText("안녕"), LoopText("하세요")));
        var deltas = new List<string>();
        var request = CreateLoopRequest(provider, CreateTempDirectory()) with { OnDelta = deltas.Add };

        var result = await CreateAgentLoop().RunAsync(request, CancellationToken.None);

        Assert.Equal(AgentLoopStopReason.Completed, result.StopReason);
        Assert.Equal("안녕하세요", result.FinalText);
        Assert.Equal(["안녕", "하세요"], deltas);
        Assert.Empty(result.FileChanges);
        Assert.Single(provider.Requests);
    }

    [Fact]
    public async Task AgentLoop_ToolCallResultIsFedBackThenFinalAnswer()
    {
        var root = CreateTempDirectory();
        var provider = new LoopScriptedProvider(
            _ => LoopChunks(LoopText("Creating file."), LoopToolCall("t1", "write_file", new { path = "a.txt", content = "hi" })),
            _ => LoopChunks(LoopText("Done.")));

        var result = await CreateAgentLoop().RunAsync(
            CreateLoopRequest(provider, root, tools: new WriteFileTool()),
            CancellationToken.None);

        Assert.Equal(AgentLoopStopReason.Completed, result.StopReason);
        Assert.Equal("Done.", result.FinalText);
        Assert.Equal("hi", await File.ReadAllTextAsync(Path.Combine(root, "a.txt")));
        Assert.Single(result.FileChanges);
        Assert.Equal(2, provider.Requests.Count);

        // Second request carries: user, assistant(tool_use), user(tool_result).
        var second = provider.Requests[1].Messages;
        Assert.Equal(3, second.Count);
        Assert.Contains(second[1].Content, c => c.ToolId == "t1");
        var toolResult = Assert.Single(second[2].Content);
        Assert.Equal("t1", toolResult.ToolUseId);
        Assert.NotEqual(true, toolResult.IsToolError);
    }

    [Fact]
    public async Task AgentLoop_ToolErrorGoesBackToModelAndLoopContinues()
    {
        var provider = new LoopScriptedProvider(
            _ => LoopChunks(LoopToolCall("t1", "no_such_tool", new { })),
            _ => LoopChunks(LoopText("That tool does not exist, so I stopped.")));

        var result = await CreateAgentLoop().RunAsync(
            CreateLoopRequest(provider, CreateTempDirectory(), tools: new WriteFileTool()),
            CancellationToken.None);

        Assert.Equal(AgentLoopStopReason.Completed, result.StopReason);
        var toolResult = Assert.Single(provider.Requests[1].Messages[2].Content);
        Assert.True(toolResult.IsToolError);
    }

    [Fact]
    public async Task AgentLoop_DeniedPermissionIsReportedToModelNotThrown()
    {
        var root = CreateTempDirectory();
        var provider = new LoopScriptedProvider(
            _ => LoopChunks(LoopToolCall("t1", "write_file", new { path = "a.txt", content = "hi" })),
            _ => LoopChunks(LoopText("Permission was denied.")));

        var result = await CreateAgentLoop().RunAsync(
            CreateLoopRequest(provider, root, enforcer: new RecordingPermissionEnforcer(_ => false), tools: new WriteFileTool()),
            CancellationToken.None);

        Assert.Equal(AgentLoopStopReason.Completed, result.StopReason);
        Assert.False(File.Exists(Path.Combine(root, "a.txt")));
        Assert.True(Assert.Single(provider.Requests[1].Messages[2].Content).IsToolError);
        Assert.Empty(result.FileChanges);
    }

    [Fact]
    public async Task AgentLoop_EmptyResponseStopsWithoutRetry()
    {
        var provider = new LoopScriptedProvider(_ => LoopChunks());

        var result = await CreateAgentLoop().RunAsync(
            CreateLoopRequest(provider, CreateTempDirectory()),
            CancellationToken.None);

        Assert.Equal(AgentLoopStopReason.EmptyResponse, result.StopReason);
        Assert.Equal(AgentLoop.EmptyResponseMessage, result.FinalText);
        Assert.Single(provider.Requests);
    }

    [Fact]
    public async Task AgentLoop_StopsAtMaxStepsWhenModelKeepsCallingTools()
    {
        var provider = new LoopScriptedProvider(_ => LoopChunks(LoopToolCall("t", "list_directory", new { path = "." })));

        var result = await CreateAgentLoop().RunAsync(
            CreateLoopRequest(provider, CreateTempDirectory(), maxSteps: 3, tools: new ListDirectoryTool()),
            CancellationToken.None);

        Assert.Equal(AgentLoopStopReason.MaxSteps, result.StopReason);
        Assert.Equal(3, provider.Requests.Count);
    }

    [Fact]
    public async Task AgentLoop_MaxStepsCanBeExtendedByCallback()
    {
        var calls = 0;
        var provider = new LoopScriptedProvider(_ =>
        {
            calls++;
            return calls <= 2
                ? LoopChunks(LoopToolCall($"t{calls}", "list_directory", new { path = "." }))
                : LoopChunks(LoopText("finished"));
        });
        var extendRequests = new List<int>();
        var callbacks = new DesktopToolCallbacks
        {
            OnRequestExtendSteps = steps =>
            {
                extendRequests.Add(steps);
                return true;
            }
        };

        var result = await CreateAgentLoop().RunAsync(
            CreateLoopRequest(provider, CreateTempDirectory(), maxSteps: 2, callbacks: callbacks, tools: new ListDirectoryTool()),
            CancellationToken.None);

        Assert.Equal(AgentLoopStopReason.Completed, result.StopReason);
        Assert.Equal([2], extendRequests);
    }

    [Fact]
    public async Task AgentLoop_CancellationRollsBackThisRunsMessages()
    {
        using var cts = new CancellationTokenSource();
        var provider = new LoopScriptedProvider(ctx => CancelWhileStreaming(cts));
        var loop = CreateAgentLoop();

        var result = await loop.RunAsync(CreateLoopRequest(provider, CreateTempDirectory()), cts.Token);

        Assert.Equal(AgentLoopStopReason.Cancelled, result.StopReason);
        Assert.Empty(loop.Messages);
    }

    private static async IAsyncEnumerable<StreamChunk> CancelWhileStreaming(CancellationTokenSource cts)
    {
        yield return LoopText("partial");
        await cts.CancelAsync();
        cts.Token.ThrowIfCancellationRequested();
        yield return LoopText("never");
    }

    [Fact]
    public async Task AgentLoop_KeepsConversationAcrossRunsUntilCleared()
    {
        var provider = new LoopScriptedProvider(_ => LoopChunks(LoopText("ok")));
        var loop = CreateAgentLoop();
        var root = CreateTempDirectory();

        await loop.RunAsync(CreateLoopRequest(provider, root, "first"), CancellationToken.None);
        await loop.RunAsync(CreateLoopRequest(provider, root, "second"), CancellationToken.None);

        Assert.Equal(3, provider.Requests[1].Messages.Count);

        loop.ClearConversation();
        Assert.Empty(loop.Messages);
    }

    [Fact]
    public async Task AgentLoop_SystemPromptIncludesWorkspaceAgentsFile()
    {
        var root = CreateTempDirectory();
        await File.WriteAllTextAsync(Path.Combine(root, "AGENTS.md"), "Always run dotnet test.");
        var provider = new LoopScriptedProvider(_ => LoopChunks(LoopText("ok")));

        await CreateAgentLoop().RunAsync(CreateLoopRequest(provider, root), CancellationToken.None);

        var prompt = provider.Requests[0].SystemPrompt;
        Assert.Contains("Always run dotnet test.", prompt);
        Assert.Contains(root, prompt);
    }

    [Fact]
    public void AgentSystemPrompt_FallsBackToClaudeMdAndTruncatesLongFiles()
    {
        var root = CreateTempDirectory();
        File.WriteAllText(Path.Combine(root, "CLAUDE.md"), new string('x', AgentSystemPrompt.MaxProjectInstructionChars + 500));

        var text = AgentSystemPrompt.LoadProjectInstructions(root);

        Assert.NotNull(text);
        Assert.Contains("CLAUDE.md truncated", text);
        Assert.Null(AgentSystemPrompt.LoadProjectInstructions(CreateTempDirectory()));
    }

    [Fact]
    public void AgentSystemPrompt_ReadonlyModeIsStated()
    {
        var prompt = AgentSystemPrompt.Build("C:\\work", AgentWorkMode.Readonly);

        Assert.Contains("read-only", prompt);
    }

    [Theory]
    [InlineData(true, "Loop")]
    [InlineData(false, "Legacy")]
    public void MainViewModel_AgentEngineSettingRoundTripsThroughConfiguration(bool useLoop, string expectedEngine)
    {
        var viewModel = new MainViewModel { UseAgentLoopEngine = useLoop };

        var config = viewModel.ToConfiguration();
        var restored = new MainViewModel();
        restored.ApplyConfiguration(config);

        Assert.Equal(expectedEngine, config.DesktopAgentEngine);
        Assert.Equal(useLoop, restored.UseAgentLoopEngine);
        Assert.Equal(useLoop, DesktopAgentService.UsesAgentLoopEngine(config));
    }

    [Fact]
    public void AgentEngine_DefaultsToLegacyAndSurvivesSecretProtection()
    {
        Assert.False(DesktopAgentService.UsesAgentLoopEngine(new ProviderConfiguration()));

        var stored = ProviderConfigurationSecrets.ProtectForStorage(new ProviderConfiguration { DesktopAgentEngine = "Loop" });

        Assert.Equal("Loop", stored.DesktopAgentEngine);
    }

    [Fact]
    public async Task AgentLoop_UsesPrebuiltUserMessageWhenGiven()
    {
        var provider = new LoopScriptedProvider(_ => LoopChunks(LoopText("ok")));
        var message = ChatMessage.UserText("with attachment notes");
        var request = CreateLoopRequest(provider, CreateTempDirectory(), "plain text") with { UserMessage = message };

        await CreateAgentLoop().RunAsync(request, CancellationToken.None);

        Assert.Same(message, provider.Requests[0].Messages[0]);
    }
}
