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
    public void ToolPermissionPolicy_CodingAllowsWebSearchWithoutApproval()
    {
        var assessment = ToolPermissionClassifier.Assess(
            "web_search",
            new Dictionary<string, object?>
            {
                ["query"] = "\uD2B8\uB9AC\uB178\uB4DC \uD6C4\uAE30"
            });

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Coding);

        Assert.Equal(PermissionRiskLevel.Network, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.Allow, result.Decision);
        Assert.False(result.IsBlocked);
    }

    [Fact]
    public void ToolPermissionClassifier_ClassifiesProjectScaffoldCreationAsProjectWrite()
    {
        var assessment = ToolPermissionClassifier.Assess(
            "create_project_scaffold",
            new Dictionary<string, object?>
            {
                ["intent"] = new
                {
                    projectType = "portfolio",
                    language = "javascript",
                    framework = "vite-react",
                    style = "unspecified"
                },
                ["plan"] = new
                {
                    name = "portfolio vite-react scaffold",
                    files = new[] { "package.json", "index.html", "vite.config.js", "src/main.jsx", "src/App.jsx", "src/styles.css" },
                    verificationCommands = new[] { "npm install", "npm run build" }
                }
            });

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Coding);

        Assert.Equal(PermissionRiskLevel.ProjectWrite, assessment.RiskLevel);
        Assert.Contains("package.json", assessment.Target, StringComparison.Ordinal);
        Assert.Contains("npm run build", assessment.Reason, StringComparison.Ordinal);
        Assert.Equal(ToolPermissionDecision.RequireApproval, result.Decision);
        Assert.False(result.IsBlocked);
    }

    [Fact]
    public void ToolPermissionClassifier_ReadsPascalCaseProjectScaffoldPlanSnapshot()
    {
        var inputJson = JsonSerializer.Serialize(new
        {
            planId = "psc_test",
            planHash = "hash",
            intent = new
            {
                ProjectType = "generic",
                Language = "javascript",
                Framework = "vite-react",
                Style = "unspecified"
            },
            plan = new
            {
                Name = "generic vite-react scaffold",
                Files = new[] { "package.json", "index.html", "vite.config.js", "src/main.jsx" },
                VerificationCommands = new[] { "npm install", "npm run build" }
            },
            overwriteExistingFiles = false
        });

        var assessment = ToolPermissionClassifier.Assess("create_project_scaffold", inputJson);

        Assert.Equal(PermissionRiskLevel.ProjectWrite, assessment.RiskLevel);
        Assert.DoesNotContain("missing approved plan", assessment.Target, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("package.json", assessment.Target, StringComparison.Ordinal);
        Assert.Contains("npm run build", assessment.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolPermissionClassifier_IncludesProjectScaffoldExistingFileCollisions()
    {
        var root = CreateTempDirectory();
        File.WriteAllText(Path.Combine(root, "package.json"), "{}");

        var assessment = ToolPermissionClassifier.Assess(
            "create_project_scaffold",
            new Dictionary<string, object?>
            {
                ["intent"] = new
                {
                    projectType = "portfolio",
                    language = "javascript",
                    framework = "vite-react",
                    style = "unspecified"
                },
                ["plan"] = new
                {
                    name = "portfolio vite-react scaffold",
                    files = new[] { "package.json", "index.html", "vite.config.js" },
                    verificationCommands = new[] { "npm install", "npm run build" }
                }
            },
            root);

        Assert.Equal(PermissionRiskLevel.ProjectWrite, assessment.RiskLevel);
        Assert.Contains("existing target-file collisions: package.json", assessment.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolPermissionClassifier_ClassifiesProjectScaffoldVerificationAsVerificationCommand()
    {
        var assessment = ToolPermissionClassifier.Assess(
            "verify_project_scaffold",
            new Dictionary<string, object?>
            {
                ["plan"] = new
                {
                    name = "portfolio vite-react scaffold",
                    files = new[] { "package.json" },
                    verificationCommands = new[] { "npm install", "npm run build" }
                },
                ["command"] = "npm run build"
            });

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Coding);

        Assert.Equal(PermissionRiskLevel.VerificationCommand, assessment.RiskLevel);
        Assert.Equal("npm run build", assessment.Target);
        Assert.Contains("plan allows", assessment.Reason, StringComparison.Ordinal);
        Assert.Equal(ToolPermissionDecision.Allow, result.Decision);
        Assert.False(result.IsBlocked);
    }

    [Fact]
    public void ToolPermissionPolicy_ReadonlyBlocksProjectWrites()
    {
        var assessment = new ToolPermissionAssessment
        {
            RiskLevel = PermissionRiskLevel.ProjectWrite,
            Operation = "Write file",
            Target = "README.md",
            Reason = "This will modify a file inside the selected workspace."
        };

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Readonly);

        Assert.Equal(ToolPermissionDecision.Block, result.Decision);
        Assert.True(result.IsBlocked);
        Assert.Contains("Readonly mode", result.PolicyReason);
    }

    [Fact]
    public void ToolPermissionPolicy_CodingAllowsNewEmptyFolderWithoutApproval()
    {
        var root = CreateTempDirectory();
        var assessment = ToolPermissionClassifier.Assess(
            "create_directory",
            new Dictionary<string, object?>
            {
                ["path"] = "test2"
            },
            root);

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Coding);

        Assert.Equal(PermissionRiskLevel.LowRiskProjectWrite, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.Allow, result.Decision);
        Assert.False(result.IsBlocked);
    }

    [Fact]
    public void ToolPermissionPolicy_ReadonlyBlocksNewEmptyFolderWithoutApproval()
    {
        var root = CreateTempDirectory();
        var assessment = ToolPermissionClassifier.Assess(
            "create_directory",
            new Dictionary<string, object?>
            {
                ["path"] = "test2"
            },
            root);

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Readonly);

        Assert.Equal(PermissionRiskLevel.LowRiskProjectWrite, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.Block, result.Decision);
        Assert.True(result.IsBlocked);
    }

    [Fact]
    public void ToolPermissionPolicy_CodingRequiresApprovalForExistingFolderTarget()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "test2"));
        var assessment = ToolPermissionClassifier.Assess(
            "create_directory",
            new Dictionary<string, object?>
            {
                ["path"] = "test2"
            },
            root);

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Coding);

        Assert.Equal(PermissionRiskLevel.ProjectWrite, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.RequireApproval, result.Decision);
    }

    [Fact]
    public void ToolPermissionPolicy_CodingAllowsNewEmptyFileWithoutApproval()
    {
        var root = CreateTempDirectory();
        var assessment = ToolPermissionClassifier.Assess(
            "write_file",
            new Dictionary<string, object?>
            {
                ["path"] = "empty.txt",
                ["content"] = string.Empty,
                ["overwrite"] = false
            },
            root);

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Coding);

        Assert.Equal(PermissionRiskLevel.LowRiskProjectWrite, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.Allow, result.Decision);
        Assert.False(result.IsBlocked);
    }

    [Fact]
    public void ToolPermissionPolicy_CodingRequiresApprovalForNonEmptyFileWrite()
    {
        var root = CreateTempDirectory();
        var assessment = ToolPermissionClassifier.Assess(
            "write_file",
            new Dictionary<string, object?>
            {
                ["path"] = "notes.txt",
                ["content"] = "hello"
            },
            root);

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Coding);

        Assert.Equal(PermissionRiskLevel.ProjectWrite, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.RequireApproval, result.Decision);
    }

    [Fact]
    public void ToolPermissionPolicy_CodingRequiresApprovalForDeletePath()
    {
        var root = CreateTempDirectory();
        File.WriteAllText(Path.Combine(root, "test.txt"), "delete me");
        var assessment = ToolPermissionClassifier.Assess(
            "delete_path",
            new Dictionary<string, object?>
            {
                ["path"] = "test.txt"
            },
            root);

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Coding);

        Assert.Equal(PermissionRiskLevel.ProjectWrite, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.RequireApproval, result.Decision);
        Assert.False(result.IsBlocked);
    }

    [Fact]
    public void ToolPermissionPolicy_CodingBlocksRecursiveDeletePath()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "test"));
        var assessment = ToolPermissionClassifier.Assess(
            "delete_path",
            new Dictionary<string, object?>
            {
                ["path"] = "test",
                ["recursive"] = true
            },
            root);

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Coding);

        Assert.Equal(PermissionRiskLevel.Destructive, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.Block, result.Decision);
        Assert.True(result.IsBlocked);
    }

    [Fact]
    public void ToolPermissionPolicy_CodingBlocksWorkspaceRootDeletePath()
    {
        var root = CreateTempDirectory();
        var assessment = ToolPermissionClassifier.Assess(
            "delete_path",
            new Dictionary<string, object?>
            {
                ["path"] = "."
            },
            root);

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Coding);

        Assert.Equal(PermissionRiskLevel.Destructive, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.Block, result.Decision);
        Assert.True(result.IsBlocked);
    }

    [Fact]
    public async Task CreateDirectoryTool_CreatesWorkspaceFolder()
    {
        var root = CreateTempDirectory();
        var previousRoot = Environment.GetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT");
        Environment.SetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT", root);
        try
        {
            var tool = new CreateDirectoryTool();
            var result = await tool.ExecuteAsync(new Dictionary<string, object?>
            {
                ["path"] = "test2"
            });

            Assert.False(result.IsError);
            Assert.True(Directory.Exists(Path.Combine(root, "test2")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT", previousRoot);
        }
    }

    [Fact]
    public async Task DeletePathTool_DeletesWorkspaceFile()
    {
        var root = CreateTempDirectory();
        var path = Path.Combine(root, "test.txt");
        File.WriteAllText(path, "delete me");
        var previousRoot = Environment.GetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT");
        Environment.SetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT", root);
        try
        {
            var tool = new DeletePathTool();
            var result = await tool.ExecuteAsync(new Dictionary<string, object?>
            {
                ["path"] = "test.txt"
            });

            Assert.False(result.IsError, result.Content);
            Assert.False(File.Exists(path));
            using var document = JsonDocument.Parse(result.Content);
            Assert.Equal("success", document.RootElement.GetProperty("status").GetString());
            Assert.Equal("file", document.RootElement.GetProperty("kind").GetString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT", previousRoot);
        }
    }

    [Fact]
    public async Task DeletePathTool_DeletesEmptyWorkspaceFolder()
    {
        var root = CreateTempDirectory();
        var path = Path.Combine(root, "test");
        Directory.CreateDirectory(path);
        var previousRoot = Environment.GetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT");
        Environment.SetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT", root);
        try
        {
            var tool = new DeletePathTool();
            var result = await tool.ExecuteAsync(new Dictionary<string, object?>
            {
                ["path"] = "test"
            });

            Assert.False(result.IsError, result.Content);
            Assert.False(Directory.Exists(path));
            using var document = JsonDocument.Parse(result.Content);
            Assert.Equal("success", document.RootElement.GetProperty("status").GetString());
            Assert.Equal("directory", document.RootElement.GetProperty("kind").GetString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT", previousRoot);
        }
    }

    [Fact]
    public void ToolPermissionPolicy_CodingAllowsVerificationCommandsWithoutApproval()
    {
        var assessment = ToolPermissionClassifier.Assess(
            "bash",
            new Dictionary<string, object?>
            {
                ["command"] = "dotnet test csharp\\AgentQ.sln"
            });

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Coding);

        Assert.Equal(PermissionRiskLevel.VerificationCommand, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.Allow, result.Decision);
        Assert.False(result.IsBlocked);
    }

    [Fact]
    public void ToolPermissionPolicy_CodingAllowsReadOnlyShellInspection()
    {
        var assessment = ToolPermissionClassifier.Assess(
            "bash",
            new Dictionary<string, object?>
            {
                ["command"] = "Get-ChildItem -Path \"C:\\Users\\admin\\Desktop\\test\" -Force"
            });

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Coding);

        Assert.Equal(PermissionRiskLevel.SafeRead, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.Allow, result.Decision);
        Assert.False(result.IsBlocked);
    }

    [Fact]
    public void ToolPermissionPolicy_CodingBlocksChainedReadOnlyShellInspection()
    {
        var assessment = ToolPermissionClassifier.Assess(
            "bash",
            new Dictionary<string, object?>
            {
                ["command"] = "Get-ChildItem -Force; npm install"
            });

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.Coding);

        Assert.Equal(PermissionRiskLevel.Network, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.Block, result.Decision);
        Assert.True(result.IsBlocked);
    }

    [Fact]
    public void DesktopPermissionEnforcer_AllowSimilarApprovesOnlyCurrentReusableRisk()
    {
        var approvals = DesktopPermissionEnforcer.GetReusableApprovals(
            PermissionApprovalChoice.AllowSimilarForRun,
            PermissionRiskLevel.ProjectWrite);

        Assert.Equal([PermissionRiskLevel.ProjectWrite], approvals);
    }

    [Fact]
    public void DesktopPermissionEnforcer_AllowAllApprovesEditsAndVerificationForRun()
    {
        var approvals = DesktopPermissionEnforcer.GetReusableApprovals(
            PermissionApprovalChoice.AllowAllForRun,
            PermissionRiskLevel.ProjectWrite);

        Assert.Equal(
            [PermissionRiskLevel.ProjectWrite, PermissionRiskLevel.VerificationCommand],
            approvals);
    }

    [Fact]
    public void DesktopPermissionEnforcer_FormatsReusableApprovalStatus()
    {
        var status = DesktopPermissionEnforcer.FormatApprovedForRun(
            [PermissionRiskLevel.ProjectWrite, PermissionRiskLevel.VerificationCommand]);

        Assert.Equal("Run permissions: workspace edits, build/test", status);
    }

    [Fact]
    public void DesktopPermissionEnforcer_FormatsPermissionEventsForHistory()
    {
        var permissionEvent = new DesktopPermissionEvent(
            "Approved",
            "edit_file",
            PermissionRiskLevel.ProjectWrite,
            "Edit file",
            "Assets/Scripts/UI/ClickHandler.cs",
            PermissionApprovalChoice.AllowSimilarForRun);

        var text = DesktopPermissionEnforcer.FormatPermissionEvent(permissionEvent);

        Assert.Contains("Approved", text, StringComparison.Ordinal);
        Assert.Contains("AllowSimilarForRun", text, StringComparison.Ordinal);
        Assert.Contains("ProjectWrite", text, StringComparison.Ordinal);
        Assert.Contains("edit_file", text, StringComparison.Ordinal);
        Assert.Contains("Assets/Scripts/UI/ClickHandler.cs", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopPermissionEnforcer_BuildsReadablePermissionSummary()
    {
        var summary = DesktopPermissionEnforcer.BuildPermissionSummary(new ToolPermissionAssessment
        {
            RiskLevel = PermissionRiskLevel.VerificationCommand,
            Operation = "Verification command",
            Target = "dotnet build",
            Reason = "This appears to build or test the selected project."
        }, useKoreanUi: true);

        Assert.Contains("\uBE4C\uB4DC", summary, StringComparison.Ordinal);
        Assert.Contains("\uD14C\uC2A4\uD2B8", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopPermissionEnforcer_BuildsEnglishPermissionSummary()
    {
        var summary = DesktopPermissionEnforcer.BuildPermissionSummary(new ToolPermissionAssessment
        {
            RiskLevel = PermissionRiskLevel.ProjectWrite,
            Operation = "Edit file",
            Target = "README.md",
            Reason = "This will modify a file inside the selected workspace."
        }, useKoreanUi: false);

        Assert.Equal("AgentQ wants to modify a project file.", summary);
    }

    [Fact]
    public void DesktopPermissionEnforcer_BuildsLocalizedBlockedPermissionMessage()
    {
        var assessment = new ToolPermissionAssessment
        {
            RiskLevel = PermissionRiskLevel.Destructive,
            Operation = "Shell command",
            Target = "Remove-Item -Recurse",
            Reason = "This command matches a destructive shell pattern."
        };

        var message = DesktopPermissionEnforcer.BuildPermissionBlockedMessage(
            assessment,
            AgentWorkMode.Coding,
            "Destructive commands are blocked by desktop policy.",
            useKoreanUi: true);

        Assert.Contains("AgentQ \uC548\uC804 \uC815\uCC45", message, StringComparison.Ordinal);
        Assert.Contains("\uC704\uD5D8\uB3C4: Destructive", message, StringComparison.Ordinal);
        Assert.Contains("\uC815\uCC45: Destructive commands are blocked by desktop policy.", message, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopPermissionEnforcer_BuildsEnglishBlockedPermissionMessage()
    {
        var assessment = new ToolPermissionAssessment
        {
            RiskLevel = PermissionRiskLevel.Destructive,
            Operation = "Shell command",
            Target = "Remove-Item -Recurse",
            Reason = "This command matches a destructive shell pattern."
        };

        var message = DesktopPermissionEnforcer.BuildPermissionBlockedMessage(
            assessment,
            AgentWorkMode.Coding,
            "Destructive commands are blocked by desktop policy.",
            useKoreanUi: false);

        Assert.Contains("Blocked by AgentQ safety policy.", message, StringComparison.Ordinal);
        Assert.Contains("Risk: Destructive", message, StringComparison.Ordinal);
        Assert.Contains("Policy: Destructive commands are blocked by desktop policy.", message, StringComparison.Ordinal);
    }

    [Fact]
    public void PermissionDialogContent_SeparatesSummaryFromRawInput()
    {
        var content = new PermissionDialogContent(
            "AgentQ\uAC00 \uD504\uB85C\uC81D\uD2B8 \uD30C\uC77C\uC744 \uC218\uC815\uD558\uB824\uACE0 \uD569\uB2C8\uB2E4.",
            "ProjectWrite / Edit file",
            "Assets/Scripts/UI/ClickHandler.cs",
            "This will modify a file inside the selected workspace.",
            "Coding mode allows workspace file edits with explicit user approval.",
            "edit_file",
            "Edit a file by replacing a specific string with a new string",
            "Path: Assets/Scripts/UI/ClickHandler.cs",
            "{\"path\":\"Assets/Scripts/UI/ClickHandler.cs\"}");

        Assert.Equal("AgentQ\uAC00 \uD504\uB85C\uC81D\uD2B8 \uD30C\uC77C\uC744 \uC218\uC815\uD558\uB824\uACE0 \uD569\uB2C8\uB2E4.", content.Summary);
        Assert.Contains("ProjectWrite", content.RiskLabel, StringComparison.Ordinal);
        Assert.Contains("ClickHandler.cs", content.Target, StringComparison.Ordinal);
        Assert.StartsWith("{", content.RawInput, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("npm run build")]
    [InlineData("cmd /c cd frontend && npm test")]
    [InlineData("python -m pytest")]
    [InlineData("docker compose config")]
    public void ToolPermissionClassifier_DetectsFocusedVerificationCommands(string command)
    {
        var assessment = ToolPermissionClassifier.Assess(
            "bash",
            new Dictionary<string, object?>
            {
                ["command"] = command
            });

        Assert.Equal(PermissionRiskLevel.VerificationCommand, assessment.RiskLevel);
    }

    [Theory]
    [InlineData("cmd /c cd frontend && npm run build -- --watch", "npm run build")]
    [InlineData("powershell -Command cd app; dotnet test csharp\\AgentQ.Tests\\AgentQ.Tests.csproj --filter Smoke", "dotnet test")]
    [InlineData("git push origin main", "git push")]
    [InlineData("docker compose config --quiet", "docker compose config")]
    public void ToolPermissionClassifier_AddsHumanCommandLabelToShellTargets(string command, string expectedLabel)
    {
        var target = ToolPermissionClassifier.BuildShellCommandTarget(command);

        Assert.StartsWith(expectedLabel, target, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(command, target, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolPermissionPolicy_BlocksDestructiveCommandsInFullAgentMode()
    {
        var assessment = ToolPermissionClassifier.Assess(
            "bash",
            new Dictionary<string, object?>
            {
                ["command"] = "git reset --hard"
            });

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.FullAgent);

        Assert.Equal(PermissionRiskLevel.Destructive, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.Block, result.Decision);
    }

    [Theory]
    [InlineData("git clean -xfd")]
    [InlineData("git restore .")]
    [InlineData("git restore --source HEAD -- .")]
    [InlineData("git checkout -- .")]
    [InlineData("git checkout -f")]
    [InlineData("Remove-Item . -Recurse -Force")]
    [InlineData("powershell -EncodedCommand AAAA")]
    public void ToolPermissionPolicy_BlocksDestructiveRecoveryCommands(string command)
    {
        var assessment = ToolPermissionClassifier.Assess(
            "bash",
            new Dictionary<string, object?>
            {
                ["command"] = command
            });

        var result = ToolPermissionPolicy.Evaluate(assessment, AgentWorkMode.FullAgent);

        Assert.Equal(PermissionRiskLevel.Destructive, assessment.RiskLevel);
        Assert.Equal(ToolPermissionDecision.Block, result.Decision);
        Assert.Contains("blocked", result.PolicyReason, StringComparison.OrdinalIgnoreCase);
    }
}
