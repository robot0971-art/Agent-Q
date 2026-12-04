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
    public void DesktopLocalServerService_ResolvesPreferredPackageScript()
    {
        var root = CreateTempDirectory();
        File.WriteAllText(Path.Combine(root, "package.json"), """{"scripts":{"start":"node server.js","dev":"vite"}}""");
        var service = new DesktopLocalServerService(new RealHttpClientFactory());

        var plan = service.ResolveStartPlan(root);

        Assert.True(plan.CanStart);
        Assert.Equal("dev", plan.ScriptName);
        Assert.StartsWith("http://127.0.0.1:", plan.Url, StringComparison.Ordinal);
        Assert.Contains("npm run dev", plan.DisplayCommand, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopLocalServerService_StartsNodeDevServerAndVerifiesUrl()
    {
        var root = CreateTempDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(root, "package.json"),
            """{"scripts":{"dev":"node server.js"}}""");
        await File.WriteAllTextAsync(
            Path.Combine(root, "server.js"),
            """
            const http = require('http');
            const port = Number(process.env.PORT || 5173);
            http.createServer((req, res) => {
              res.writeHead(200, {'content-type': 'text/plain'});
              res.end('agentq-local-server-ok');
            }).listen(port, '127.0.0.1');
            """);
        var service = new DesktopLocalServerService(new RealHttpClientFactory());
        LocalServerStartResult? result = null;

        try
        {
            result = await service.StartAsync(
                root,
                new AllowAllPermissionEnforcer(),
                new DesktopToolCallbacks(),
                CancellationToken.None);

            Assert.True(result.Succeeded, result.Message);
            Assert.StartsWith("http://127.0.0.1:", result.Url, StringComparison.Ordinal);
            Assert.Contains("npm run dev", result.Command, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(root, ".agentq", "local-server", "session.json")));
            using var client = new HttpClient();
            var body = await client.GetStringAsync(result.Url);
            Assert.Equal("agentq-local-server-ok", body);
        }
        finally
        {
            if (result?.ProcessId > 0)
            {
                await ProcessTreeTerminator.KillAsync(result.ProcessId);
            }
        }
    }

    [Fact]
    public async Task DesktopLocalServerService_ReusesAndStopsWorkspaceSession()
    {
        var root = CreateTempDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(root, "package.json"),
            """{"scripts":{"dev":"node server.js"}}""");
        await File.WriteAllTextAsync(
            Path.Combine(root, "server.js"),
            """
            const http = require('http');
            const port = Number(process.env.PORT || 5173);
            http.createServer((req, res) => {
              res.writeHead(200, {'content-type': 'text/plain'});
              res.end('agentq-reuse-ok');
            }).listen(port, '127.0.0.1');
            """);
        var service = new DesktopLocalServerService(new RealHttpClientFactory());
        var first = await service.StartAsync(root, new AllowAllPermissionEnforcer(), new DesktopToolCallbacks(), CancellationToken.None);

        try
        {
            Assert.True(first.Succeeded, first.Message);
            Assert.True(File.Exists(Path.Combine(root, ".agentq", "local-server", "session.json")));
            var second = await service.StartAsync(root, new AllowAllPermissionEnforcer(), new DesktopToolCallbacks(), CancellationToken.None);
            Assert.True(second.Succeeded, second.Message);
            Assert.True(second.ReusedExisting);
            Assert.Equal(first.ProcessId, second.ProcessId);
            Assert.Equal(first.Url, second.Url);

            var stopped = await service.StopAsync(root, new AllowAllPermissionEnforcer(), new DesktopToolCallbacks(), CancellationToken.None);
            Assert.True(stopped.Succeeded, stopped.Message);
            Assert.Equal(first.ProcessId, stopped.ProcessId);
            Assert.False(File.Exists(Path.Combine(root, ".agentq", "local-server", "session.json")));
            await Task.Delay(250);
            Assert.Throws<ArgumentException>(() => Process.GetProcessById(first.ProcessId));
            await AssertLocalServerStoppedRespondingAsync(first.Url);
        }
        finally
        {
            if (first.ProcessId > 0)
            {
                await ProcessTreeTerminator.KillAsync(first.ProcessId);
            }
        }
    }

    [Fact]
    public async Task DesktopAgentService_RunLocalServerContractStartsServerBeforeModelCall()
    {
        var root = CreateTempDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(root, "package.json"),
            """{"scripts":{"dev":"node server.js"}}""");
        await File.WriteAllTextAsync(
            Path.Combine(root, "server.js"),
            """
            const http = require('http');
            const port = Number(process.env.PORT || 5173);
            http.createServer((req, res) => {
              res.writeHead(200, {'content-type': 'text/plain'});
              res.end('agentq-service-local-server-ok');
            }).listen(port, '127.0.0.1');
            """);
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(new RealHttpClientFactory());
        var permissionEnforcer = new RecordingPermissionEnforcer(tool => tool == "run_local_server");
        string result;

        result = await service.SendAsync(
            new ProviderConfiguration
            {
                DesktopAutoAttachWorkspaceContext = true,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding"
            },
            "\uB85C\uCEEC\uC11C\uBC84 \uB744\uC6CC\uC918",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer);

        try
        {
            Assert.Contains("\uB85C\uCEEC \uAC1C\uBC1C \uC11C\uBC84\uB97C \uB744\uC6E0\uC2B5\uB2C8\uB2E4", result, StringComparison.Ordinal);
            Assert.Contains("http://127.0.0.1:", result, StringComparison.Ordinal);
            Assert.Contains("run_local_server", permissionEnforcer.RequestedTools);
        }
        finally
        {
            var processLine = result.Split(Environment.NewLine)
                .FirstOrDefault(line => line.StartsWith("Process ID:", StringComparison.Ordinal));
            if (processLine != null &&
                int.TryParse(processLine.Replace("Process ID:", string.Empty, StringComparison.Ordinal).Trim(), out var processId))
            {
                await ProcessTreeTerminator.KillAsync(processId);
            }
        }
    }

    [Fact]
    public async Task DesktopAgentService_StopLocalServerContractStopsExistingSession()
    {
        var root = CreateTempDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(root, "package.json"),
            """{"scripts":{"dev":"node server.js"}}""");
        await File.WriteAllTextAsync(
            Path.Combine(root, "server.js"),
            """
            const http = require('http');
            const port = Number(process.env.PORT || 5173);
            http.createServer((req, res) => {
              res.writeHead(200, {'content-type': 'text/plain'});
              res.end('agentq-stop-ok');
            }).listen(port, '127.0.0.1');
            """);
        var service = CreateDesktopAgentService(new RealHttpClientFactory());
        var permissionEnforcer = new RecordingPermissionEnforcer(tool => tool is "run_local_server" or "stop_local_server");
        var startResult = await service.SendAsync(
            new ProviderConfiguration
            {
                DesktopAutoAttachWorkspaceContext = true,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding"
            },
            "\uB85C\uCEEC\uC11C\uBC84 \uB744\uC6CC\uC918",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer);
        var processId = ExtractProcessId(startResult);

        var stopResult = await service.SendAsync(
            new ProviderConfiguration
            {
                DesktopAutoAttachWorkspaceContext = true,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding"
            },
            "\uB85C\uCEEC\uC11C\uBC84 \uB044\uC918",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer);

        Assert.Contains("\uB85C\uCEEC \uAC1C\uBC1C \uC11C\uBC84\uB97C \uC885\uB8CC\uD588\uC2B5\uB2C8\uB2E4", stopResult, StringComparison.Ordinal);
        Assert.Contains("run_local_server", permissionEnforcer.RequestedTools);
        Assert.Contains("stop_local_server", permissionEnforcer.RequestedTools);
        await Task.Delay(250);
        Assert.Throws<ArgumentException>(() => Process.GetProcessById(processId));
        var url = System.Text.RegularExpressions.Regex.Match(startResult, @"http://127\.0\.0\.1:\d+/").Value;
        Assert.False(string.IsNullOrEmpty(url), startResult);
        await AssertLocalServerStoppedRespondingAsync(url);
    }

    [Fact]
    public async Task DesktopAgentService_ContextIncludesRunLocalServerTaskContract()
    {
        var root = CreateTempDirectory();
        await File.WriteAllTextAsync(Path.Combine(root, "package.json"), """{"scripts":{"dev":"vite --host 127.0.0.1"}}""");
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var userText = "\uB85C\uCEEC\uC11C\uBC84 \uB744\uC6CC\uC904\uC218 \uC788\uB098";
        var profile = DesktopPromptAssemblyService.BuildTaskProfile(userText);
        var projectScaffoldPlan = new ProjectScaffoldPlanner().Plan(userText, root);
        await new ExecutionLessonMemoryService().RecordContractFailureAsync(
            root,
            UserIntentTranslator.Translate(userText),
            userText,
            "\uD504\uB85C\uC81D\uD2B8 \uAD6C\uC870\uB97C \uD655\uC778\uD588\uC2B5\uB2C8\uB2E4.",
            CancellationToken.None);

        var context = await InvokeBuildContextOnlyAsync(
            service,
            new ProviderConfiguration
            {
                DesktopAutoAttachWorkspaceContext = true,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding"
            },
            userText,
            root,
            new ProjectMemory { WorkspaceRoot = root },
            new ProjectAgentConfig(),
            profile,
            projectScaffoldPlan,
            []);

        Assert.Contains("Current task contract", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("run_local_server", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Start the local development server", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Invalid completions", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("only describing project structure", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Relevant execution lessons", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("do not stop after describing project structure", context, StringComparison.OrdinalIgnoreCase);
    }
}
