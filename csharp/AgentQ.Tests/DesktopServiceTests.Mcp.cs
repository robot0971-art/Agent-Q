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
    public async Task ProjectAgentConfigService_RoundTripsMcpServers()
    {
        var root = CreateTempDirectory();
        var service = new ProjectAgentConfigService();
        var config = new ProjectAgentConfig
        {
            WorkMode = AgentWorkMode.Coding.ToString(),
            McpServers =
            [
                new McpServerConfig
                {
                    Name = "blender",
                    Command = "uvx",
                    Args = ["blender-mcp"],
                    Tags = ["blender", "3d"]
                }
            ]
        };

        await service.SaveAsync(root, config, CancellationToken.None);
        var loaded = await service.LoadAsync(root, CancellationToken.None);

        Assert.NotNull(loaded);
        var server = Assert.Single(loaded.McpServers);
        Assert.Equal("blender", server.Name);
        Assert.Equal("uvx", server.Command);
        Assert.Equal("blender-mcp", Assert.Single(server.Args));
    }

    [Fact]
    public void McpServerRegistry_BuildsContextForEnabledServers()
    {
        var config = new ProjectAgentConfig
        {
            McpServers =
            [
                new McpServerConfig
                {
                    Name = "unity",
                    Command = "node",
                    Args = ["unity-mcp.js"],
                    Tags = ["trusted"]
                },
                new McpServerConfig
                {
                    Name = "disabled",
                    Command = "node",
                    Enabled = false
                }
            ]
        };

        var context = McpServerRegistry.BuildContext(config);

        Assert.Contains("Configured MCP servers", context);
        Assert.Contains("unity", context);
        Assert.DoesNotContain("disabled", context);
        Assert.Empty(McpServerRegistry.Validate(config));
    }

    [Fact]
    public void McpServerRegistry_DisablesUntrustedServers()
    {
        var config = new ProjectAgentConfig
        {
            McpServers =
            [
                new McpServerConfig
                {
                    Name = "untrusted",
                    Command = "node",
                    Args = ["server.js"]
                }
            ]
        };

        Assert.Empty(McpServerRegistry.EnabledServers(config));
        Assert.Contains(McpServerRegistry.Validate(config), warning => warning.Contains("trusted tag", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void McpServerRegistry_BlocksWorkspaceLocalExecutables()
    {
        var root = CreateTempDirectory();
        var command = Path.Combine(root, "tools", "server.exe");
        var config = new ProjectAgentConfig
        {
            McpServers =
            [
                new McpServerConfig
                {
                    Name = "local",
                    Command = command,
                    Tags = ["trusted"]
                }
            ]
        };

        Assert.Empty(McpServerRegistry.EnabledServers(config, root));
        Assert.Contains(McpServerRegistry.Validate(config, root), warning => warning.Contains("workspace-local executable", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void McpToolName_BuildsSafeAgentQToolName()
    {
        var name = McpToolName.Build("Unity Server", "scene/read-object");

        Assert.Equal("mcp_unity_server_scene_read_object", name);
    }

    [Fact]
    public async Task McpBridgeTool_CallsClientWithOriginalToolName()
    {
        var server = new McpServerConfig
        {
            Name = "unity",
            Command = "node"
        };
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"path":{"type":"string"}}}""");
        var tool = new McpToolInfo
        {
            Name = "scene/read-object",
            Description = "Read a scene object.",
            InputSchema = schema.RootElement.Clone()
        };
        var client = new FakeMcpClient(JsonSerializer.SerializeToElement(new
        {
            content = new[] { new { type = "text", text = "ok" } }
        }));
        var bridge = new McpBridgeTool("mcp_unity_scene_read_object", server, tool, client);

        var result = await bridge.ExecuteAsync(
            new Dictionary<string, object?> { ["path"] = "Assets/Scene.unity" },
            CancellationToken.None);

        Assert.False(result.IsError);
        Assert.Equal("scene/read-object", client.LastToolName);
        Assert.Equal("Assets/Scene.unity", client.LastArguments.GetProperty("path").GetString());
        Assert.Contains("ok", result.Content);
        Assert.True(bridge.RequiresPermission);
    }

    [Fact]
    public async Task StdioMcpClient_ReusesInitializedSessionForToolCalls()
    {
        var powershell = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        if (!File.Exists(powershell))
        {
            return;
        }

        var root = CreateTempDirectory();
        var scriptPath = Path.Combine(root, "mcp-server.ps1");
        await File.WriteAllTextAsync(scriptPath, """
$pidValue = $PID
$callCount = 0
while (($line = [Console]::In.ReadLine()) -ne $null) {
    if ([string]::IsNullOrWhiteSpace($line)) {
        continue
    }

    $request = $line | ConvertFrom-Json
    if ($null -eq $request.id) {
        continue
    }

    if ($request.method -eq "initialize") {
        $response = @{
            jsonrpc = "2.0"
            id = $request.id
            result = @{
                protocolVersion = "2024-11-05"
                capabilities = @{}
                serverInfo = @{
                    name = "test-mcp"
                    version = "1.0"
                }
            }
        }
    }
    elseif ($request.method -eq "tools/list") {
        $response = @{
            jsonrpc = "2.0"
            id = $request.id
            result = @{
                tools = @(
                    @{
                        name = "echo"
                        description = "Echo with session state."
                        inputSchema = @{
                            type = "object"
                            additionalProperties = $true
                        }
                    }
                )
            }
        }
    }
    elseif ($request.method -eq "tools/call") {
        $callCount += 1
        $response = @{
            jsonrpc = "2.0"
            id = $request.id
            result = @{
                content = @(
                    @{
                        type = "text"
                        text = "pid=$pidValue;count=$callCount;tool=$($request.params.name)"
                    }
                )
            }
        }
    }
    else {
        $response = @{
            jsonrpc = "2.0"
            id = $request.id
            error = @{
                code = -32601
                message = "unknown method"
            }
        }
    }

    [Console]::Out.WriteLine(($response | ConvertTo-Json -Depth 20 -Compress))
    [Console]::Out.Flush()
}
""");

        var server = new McpServerConfig
        {
            Name = "stateful",
            Command = powershell,
            Args = ["-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath],
            WorkingDirectory = root
        };

        using var client = new StdioMcpClient();

        var tools = await client.ListToolsAsync(server, CancellationToken.None);
        var first = await client.CallToolAsync(server, "echo", JsonSerializer.SerializeToElement(new { value = 1 }), CancellationToken.None);
        var second = await client.CallToolAsync(server, "echo", JsonSerializer.SerializeToElement(new { value = 2 }), CancellationToken.None);

        Assert.Equal("echo", Assert.Single(tools).Name);
        Assert.Contains("count=1", ExtractMcpText(first), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("count=2", ExtractMcpText(second), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopProjectConfigBuilder_PreservesExistingMcpServers()
    {
        var existing =
            new McpServerConfig
            {
                Name = "unreal",
                Command = "python",
                Args = ["unreal_mcp.py"]
            };

        var config = DesktopProjectConfigBuilder.Build(
            AgentWorkMode.Coding,
            ["cmd /c test.cmd"],
            ["hint"],
            [existing]);

        Assert.Equal("unreal", Assert.Single(config.McpServers).Name);
        Assert.Contains("MCP servers", DesktopProjectConfigBuilder.BuildDisplay(config));
    }
}
