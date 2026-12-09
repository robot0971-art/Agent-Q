using AgentQ.Core.Models;
using AgentQ.Desktop.Services;
using AgentQ.Tools;
using System.Text.Json;
using Xunit;

namespace AgentQ.Tests;

public sealed partial class DesktopServiceTests
{
    private static ToolExecutionPipeline CreateToolExecutionPipeline() =>
        new(new FileMutationSnapshotService(), new DesktopDiagnosticsService());

    private static ToolExecutionContext CreateToolExecutionContext(
        string workspaceRoot,
        IPermissionEnforcer? enforcer = null,
        AgentWorkMode workMode = AgentWorkMode.Coding,
        params ITool[] tools)
    {
        var registry = new ToolRegistry();
        foreach (var tool in tools)
        {
            registry.Register(tool);
        }

        return new ToolExecutionContext
        {
            Registry = registry,
            PermissionEnforcer = enforcer ?? new AllowAllPermissionEnforcer(),
            WorkspaceRoot = workspaceRoot,
            WorkMode = workMode
        };
    }

    private static ChatContent WriteFileToolUse(string id, string path, string content) =>
        ChatContent.CreateToolUse(id, "write_file", JsonSerializer.Serialize(new { path, content }));

    [Fact]
    public async Task ToolExecutionPipeline_WriteFileRecordsChangeAndReturnsResult()
    {
        var root = CreateTempDirectory();
        var context = CreateToolExecutionContext(root, tools: new WriteFileTool());

        var results = await CreateToolExecutionPipeline().ExecuteAsync(
            [WriteFileToolUse("t1", "src/hello.txt", "hello")],
            context,
            CancellationToken.None);

        var result = Assert.Single(results);
        Assert.Equal("t1", result.ToolUseId);
        Assert.NotEqual(true, result.IsToolError);
        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(root, "src", "hello.txt")));
        var change = Assert.Single(context.FileChanges);
        Assert.Equal("src/hello.txt", change.RelativePath);
        Assert.True(File.Exists(change.SnapshotPath));
        Assert.Single(context.ReplayEntries);
    }

    [Fact]
    public async Task ToolExecutionPipeline_UnknownToolReturnsErrorResult()
    {
        var context = CreateToolExecutionContext(CreateTempDirectory(), tools: new WriteFileTool());

        var results = await CreateToolExecutionPipeline().ExecuteAsync(
            [ChatContent.CreateToolUse("t1", "no_such_tool", "{}")],
            context,
            CancellationToken.None);

        var result = Assert.Single(results);
        Assert.True(result.IsToolError);
        Assert.Contains("Tool not found: no_such_tool", result.ToolResult, StringComparison.Ordinal);
        Assert.Empty(context.FileChanges);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[1,2]")]
    [InlineData("\"text\"")]
    public async Task ToolExecutionPipeline_InvalidInputReturnsErrorWithoutRunningTool(string rawInput)
    {
        var root = CreateTempDirectory();
        var context = CreateToolExecutionContext(root, tools: new WriteFileTool());

        var results = await CreateToolExecutionPipeline().ExecuteAsync(
            [ChatContent.CreateToolUse("t1", "write_file", rawInput)],
            context,
            CancellationToken.None);

        var result = Assert.Single(results);
        Assert.True(result.IsToolError);
        Assert.Contains("Tool input", result.ToolResult, StringComparison.Ordinal);
        Assert.Empty(context.FileChanges);
        // The diagnostics log under .agentq is expected; the tool itself must not have written anything.
        var agentqDirectory = Path.Combine(root, ".agentq") + Path.DirectorySeparatorChar;
        Assert.DoesNotContain(
            Directory.GetFiles(root, "*", SearchOption.AllDirectories),
            file => !file.StartsWith(agentqDirectory, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ToolExecutionPipeline_DeniedPermissionDoesNotRunTool()
    {
        var root = CreateTempDirectory();
        var enforcer = new RecordingPermissionEnforcer(_ => false);
        var denied = new List<string>();
        var context = CreateToolExecutionContext(root, enforcer, AgentWorkMode.Coding, new WriteFileTool());
        var contextWithCallbacks = new ToolExecutionContext
        {
            Registry = context.Registry,
            PermissionEnforcer = enforcer,
            WorkspaceRoot = root,
            WorkMode = AgentWorkMode.Coding,
            Callbacks = new DesktopToolCallbacks { OnPermissionDenied = denied.Add }
        };

        var results = await CreateToolExecutionPipeline().ExecuteAsync(
            [WriteFileToolUse("t1", "a.txt", "x")],
            contextWithCallbacks,
            CancellationToken.None);

        var result = Assert.Single(results);
        Assert.True(result.IsToolError);
        Assert.Equal("Permission denied by user", result.ToolResult);
        Assert.False(File.Exists(Path.Combine(root, "a.txt")));
        Assert.Equal(["write_file"], denied);
        Assert.Empty(contextWithCallbacks.FileChanges);
    }

    [Fact]
    public async Task ToolExecutionPipeline_ReadonlyModeBlocksWrites()
    {
        var root = CreateTempDirectory();
        var enforcer = new RecordingPermissionEnforcer(_ => true);
        var context = CreateToolExecutionContext(root, enforcer, AgentWorkMode.Readonly, new WriteFileTool());

        var results = await CreateToolExecutionPipeline().ExecuteAsync(
            [WriteFileToolUse("t1", "a.txt", "x")],
            context,
            CancellationToken.None);

        Assert.True(Assert.Single(results).IsToolError);
        Assert.False(File.Exists(Path.Combine(root, "a.txt")));
        Assert.Empty(enforcer.RequestedTools);
    }

    [Fact]
    public async Task ToolExecutionPipeline_ToolExceptionBecomesErrorResultAndLaterCallsStillRun()
    {
        var root = CreateTempDirectory();
        var context = CreateToolExecutionContext(root, null, AgentWorkMode.Coding, new ThrowingPipelineTool(), new WriteFileTool());

        var results = await CreateToolExecutionPipeline().ExecuteAsync(
            [
                ChatContent.CreateToolUse("t1", "throwing_tool", "{}"),
                WriteFileToolUse("t2", "after.txt", "ok")
            ],
            context,
            CancellationToken.None);

        Assert.Equal(2, results.Count);
        Assert.True(results[0].IsToolError);
        Assert.Contains("boom", results[0].ToolResult, StringComparison.Ordinal);
        Assert.NotEqual(true, results[1].IsToolError);
        Assert.Equal("ok", await File.ReadAllTextAsync(Path.Combine(root, "after.txt")));
    }

    [Fact]
    public async Task ToolExecutionPipeline_LongOutputIsTruncatedAndSavedToDisk()
    {
        var root = CreateTempDirectory();
        var longOutput = new string('x', 30000);
        var context = CreateToolExecutionContext(root, null, AgentWorkMode.Coding, new FixedOutputPipelineTool(longOutput));

        var results = await CreateToolExecutionPipeline().ExecuteAsync(
            [ChatContent.CreateToolUse("t1", "fixed_output", "{}")],
            context,
            CancellationToken.None);

        var result = Assert.Single(results);
        Assert.NotEqual(true, result.IsToolError);
        Assert.Contains("[tool result truncated]", result.ToolResult, StringComparison.Ordinal);
        Assert.True(result.ToolResult!.Length < longOutput.Length);
        var saved = Directory.GetFiles(Path.Combine(root, ".agentq", "tool-output"));
        Assert.Equal(longOutput, await File.ReadAllTextAsync(Assert.Single(saved)));
    }

    [Fact]
    public async Task ToolExecutionPipeline_EmptyInputRunsToolWithNoArguments()
    {
        var root = CreateTempDirectory();
        var tool = new FixedOutputPipelineTool("done");
        var context = CreateToolExecutionContext(root, null, AgentWorkMode.Coding, tool);

        var results = await CreateToolExecutionPipeline().ExecuteAsync(
            [ChatContent.CreateToolUse("t1", "fixed_output", string.Empty)],
            context,
            CancellationToken.None);

        Assert.NotEqual(true, Assert.Single(results).IsToolError);
        Assert.Equal(1, tool.Calls);
    }

    [Theory]
    [InlineData("{\"a\":1}", true)]
    [InlineData("", true)]
    [InlineData("  ", true)]
    [InlineData("{broken", false)]
    [InlineData("[1]", false)]
    [InlineData("42", false)]
    public void DesktopToolInputParser_TryParseReportsInvalidInput(string raw, bool expectedValid)
    {
        var valid = DesktopToolInputParser.TryParse(raw, out var values, out var error);

        Assert.Equal(expectedValid, valid);
        Assert.Equal(expectedValid, string.IsNullOrEmpty(error));
        if (!expectedValid)
        {
            Assert.Empty(values);
        }
    }

    private sealed class ThrowingPipelineTool : ITool
    {
        public string Name => "throwing_tool";

        public string Description => "Always throws.";

        public object InputSchema => new { type = "object", properties = new { } };

        public bool RequiresPermission => false;

        public Task<ToolResult> ExecuteAsync(Dictionary<string, object?> input, CancellationToken ct = default) =>
            throw new InvalidOperationException("boom");
    }

    private sealed class FixedOutputPipelineTool(string output) : ITool
    {
        public int Calls { get; private set; }

        public string Name => "fixed_output";

        public string Description => "Returns a fixed string.";

        public object InputSchema => new { type = "object", properties = new { } };

        public bool RequiresPermission => false;

        public Task<ToolResult> ExecuteAsync(Dictionary<string, object?> input, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(ToolResult.Success(output));
        }
    }
}
