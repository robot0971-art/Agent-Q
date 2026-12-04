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
    public void DesktopPromptAssemblyService_AddsTaskSpecificGuidance()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("\uCEF4\uD30C\uC77C \uC624\uB958 \uACE0\uCCD0\uC918");
        var prompt = DesktopPromptAssemblyService.BuildSystemPrompt("Base prompt", profile);

        Assert.Equal(DesktopTaskKind.VerificationFailure, profile.Kind);
        Assert.Contains("Dynamic task guidance", prompt);
        Assert.Contains("Context prioritization", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(profile.ContextHint, prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Tool routing rules", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("list_directory", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("do not use bash just to list files", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("symbol_search", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Execution strategy", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("verification failure", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Treat compiler, linter, and test output", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("narrowest useful verification command", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopPromptAssemblyService_IncludesToolPermissionState()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("fix compile error");
        var prompt = DesktopPromptAssemblyService.BuildSystemPrompt(
            "Base prompt",
            profile,
            "Tool Permission State:\n- allowed: read_file\n- requires approval: edit_file");

        Assert.Contains("Tool Permission State:", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allowed: read_file", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("requires approval: edit_file", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopPromptAssemblyService_AddsScaffoldDecisionRulesForFeatureTasks()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("\uD30C\uC774\uC36C\uC73C\uB85C \uAC04\uB2E8\uD55C \uB370\uC774\uD130 \uBD84\uC11D \uB3C4\uAD6C\uB97C \uB9CC\uB4E4\uC5B4 \uBCF4\uC790");
        var prompt = DesktopPromptAssemblyService.BuildSystemPrompt("Base prompt", profile);

        Assert.Contains("Scaffold decision rules", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("optional accelerators", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("plan_project_scaffold", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("workspace tools", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("use the attached deterministic scaffold plan", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("only ask for clarification", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopPromptAssemblyService_AddsFinalReportingRules()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("fix compile error");
        var prompt = DesktopPromptAssemblyService.BuildSystemPrompt("Base prompt", profile);

        Assert.Contains("Final response rules", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("root cause", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("changed files", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("verification command", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Do not include long code blocks or diff blocks", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("copy and paste", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("requested scope", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("optional follow-up findings", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("minimal root cause", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopPromptAssemblyService_AddsUserIntentPrecedenceRules()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("make the portfolio in JavaScript instead");
        var prompt = DesktopPromptAssemblyService.BuildSystemPrompt("Base prompt", profile);

        Assert.Contains("User intent precedence", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("latest explicit instruction overrides", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("JavaScript files and commands", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Do not continue with TypeScript", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SystemSkillService_RequiresToolUseForCanYouWriteQuestion()
    {
        var required = SystemSkillService.RequiresToolUseForFileProducingTask(
            [
                new AgentQSystemSkill
                {
                    Id = "greenfield-project-scaffold",
                    Title = "Greenfield Project Scaffold"
                }
            ],
            "이 폴더에 언리얼 엔진에 사용할 C++로직을 작성하려고 한다 player가 wasd로 움직일수 있는 Player Controller 로직을 작성 해줄수 있나 ?",
            new DesktopTaskProfile
            {
                Kind = DesktopTaskKind.Feature,
                Label = "feature"
            });

        Assert.True(required);
    }

    [Fact]
    public void DesktopToolCapabilitySnapshot_DescribesCurrentWorkModePermissions()
    {
        var registry = new ToolRegistry();
        registry.Register(new ListDirectoryTool());
        registry.Register(new DesktopProjectScaffoldPlanTool(Path.GetTempPath()));
        registry.Register(new ReadFileTool());
        registry.Register(new EditFileTool());
        registry.Register(new BashTool());
        registry.Register(new DesktopSymbolSearchTool(Path.GetTempPath()));
        registry.TryRegister(new DesktopSymbolSearchTool(Path.GetTempPath()));

        var prompt = DesktopToolCapabilitySnapshot.Create(registry, AgentWorkMode.Coding).ToPromptBlock();

        Assert.Contains("Tool Permission State:", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("allowed:", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("list_directory", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("plan_project_scaffold", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("symbol_search", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("requires approval:", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("edit_file", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("bash", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("skipped duplicate tool registrations: symbol_search", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PowerShell", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&&", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void MultiAgentRolePlanner_BuildsFeatureRoleChecklist()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("implement settings sync feature");
        var rolePlan = MultiAgentRolePlanner.Build(profile);

        Assert.Equal(DesktopTaskKind.Feature, rolePlan.Kind);
        Assert.Contains(rolePlan.Steps, step => step.Role == MultiAgentRole.Planner);
        Assert.Contains(rolePlan.Steps, step => step.Role == MultiAgentRole.Coder);
        Assert.Contains(rolePlan.Steps, step => step.Role == MultiAgentRole.Reviewer && step.IsParallelCandidate);
        Assert.Contains(rolePlan.Steps, step => step.Role == MultiAgentRole.Tester);
        Assert.Contains("Multi-agent role plan", rolePlan.FormatForPrompt(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopPromptAssemblyService_AddsMultiAgentRoleRules()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("code review this change");
        var prompt = DesktopPromptAssemblyService.BuildSystemPrompt("Base prompt", profile);

        Assert.Equal(DesktopTaskKind.CodeReview, profile.Kind);
        Assert.Contains("Multi-agent role plan", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Reviewer", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Tester", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Do not claim separate agents ran", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopPromptAssemblyService_AddsLinkCapabilityRulesForGeneralTasks()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("can you read this link?");
        var prompt = DesktopPromptAssemblyService.BuildSystemPrompt("Base prompt", profile);

        Assert.Equal(DesktopTaskKind.General, profile.Kind);
        Assert.True(profile.IncludeLinkHandling);
        Assert.Contains("Link handling rules", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("fetch HTTP/HTTPS URLs", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Never answer that AgentQ categorically cannot access external websites", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("If no URL is present, ask the user to send the URL", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopPromptAssemblyService_OmitsLinkCapabilityRulesForNonLinkFolderQuestions()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("is this folder empty?");
        var prompt = DesktopPromptAssemblyService.BuildSystemPrompt("Base prompt", profile);

        Assert.Equal(DesktopTaskKind.General, profile.Kind);
        Assert.False(profile.IncludeLinkHandling);
        Assert.DoesNotContain("Link handling rules", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("list_directory", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopPromptAssemblyService_AddsUnrealRulesForPlayerControllerRequests()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile(
            "이 폴더에 언리얼 엔진에서 사용할 플레이어 컨트롤러 C++ 로직을 작성하려 한다 가능한가?");
        var prompt = DesktopPromptAssemblyService.BuildSystemPrompt("Base prompt", profile);

        Assert.Equal(DesktopTaskKind.Feature, profile.Kind);
        Assert.True(profile.IncludeUnrealHandling);
        Assert.Contains("Unreal Engine C++ rules", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("do not answer with generic C", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("APlayerController", prompt, StringComparison.Ordinal);
        Assert.Contains("SetupInputComponent", prompt, StringComparison.Ordinal);
        Assert.Contains("feasibility questions", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopPromptAssemblyService_AddsVerificationFailureRules()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("verify command output and fix the failing check");
        var prompt = DesktopPromptAssemblyService.BuildSystemPrompt("Base prompt", profile);

        Assert.Equal(DesktopTaskKind.VerificationFailure, profile.Kind);
        Assert.Contains("Execution strategy (verification failure)", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Classify the failure", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Verification failure response rules", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Prefer fixing one failure class at a time", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("narrowest useful verification command", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopExecutionStrategyCatalog_ReturnsAnalysisWorkflow()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("analyze the architecture");
        var strategy = DesktopExecutionStrategyCatalog.ForProfile(profile);

        Assert.Equal(DesktopTaskKind.Analysis, strategy.Kind);
        Assert.Contains(strategy.Steps, step => step.Contains("workspace snapshot", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(strategy.Steps, step => step.Contains("confirmed facts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DesktopPromptAssemblyService_AddsEvidenceRulesForAnalysis()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("analyze this project architecture");
        var prompt = DesktopPromptAssemblyService.BuildSystemPrompt("Base prompt", profile);

        Assert.Equal(DesktopTaskKind.Analysis, profile.Kind);
        Assert.Contains("Evidence-backed response rules", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Evidence section", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Needs verification", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("inspected files", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Do not claim", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopPromptAssemblyService_AddsEvidenceRulesForDocumentation()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("update README with the current stack");
        var prompt = DesktopPromptAssemblyService.BuildSystemPrompt("Base prompt", profile);

        Assert.Equal(DesktopTaskKind.Documentation, profile.Kind);
        Assert.Contains("Evidence-backed response rules", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("package", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("supporting file", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ModelReasoningTagFilter_StripsThinkTagsFromProviderOutput()
    {
        var text = "李얠븘蹂닿쿋?듬땲??</think>`EmbeddingIndexBuilder.cs` ?뺤씤<think>hidden</think>?꾨즺";

        var filtered = ModelReasoningTagFilter.Strip(text);

        Assert.Equal("李얠븘蹂닿쿋?듬땲??`EmbeddingIndexBuilder.cs` ?뺤씤?꾨즺", filtered);
    }

    [Fact]
    public void SystemSkillService_IncludesBuiltinGreenfieldSkillForGreenfieldRequest()
    {
        var root = CreateTempDirectory();
        var service = new SystemSkillService();
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("포트폴리오 홈페이지 만들어줘");

        var skills = service.SelectRelevantSkills("포트폴리오 홈페이지 만들어줘", root, profile);
        var context = service.BuildContext(skills);

        var skill = Assert.Single(skills, item => item.Id == "greenfield-project-scaffold");
        Assert.Equal(AgentQSystemSkillSource.Builtin, skill.Source);
        Assert.Contains("Relevant AgentQ system skills:", context, StringComparison.Ordinal);
        Assert.Contains("[greenfield-project-scaffold] Greenfield Project Scaffold", context, StringComparison.Ordinal);
    }

    [Fact]
    public void SystemSkillService_ProjectSkillOverridesBuiltinSkillWithSameId()
    {
        var root = CreateTempDirectory();
        var skillDirectory = Path.Combine(root, ".agentq", "skills");
        Directory.CreateDirectory(skillDirectory);
        File.WriteAllText(
            Path.Combine(skillDirectory, "greenfield-project-scaffold.md"),
            """
            ---
            id: greenfield-project-scaffold
            title: Project Greenfield Override
            priority: 95
            taskKinds: feature
            triggers: 포트폴리오
            excludes: 수정
            ---
            Project override skill content.
            """);

        var service = new SystemSkillService();
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("포트폴리오 홈페이지 만들어줘");

        var skills = service.SelectRelevantSkills("포트폴리오 홈페이지 만들어줘", root, profile);
        var context = service.BuildContext(skills);

        var skill = Assert.Single(skills, item => item.Id == "greenfield-project-scaffold");
        Assert.Equal(AgentQSystemSkillSource.Project, skill.Source);
        Assert.Equal("Project Greenfield Override", skill.Title);
        Assert.Contains("Project override skill content.", context, StringComparison.Ordinal);
        Assert.DoesNotContain("Use this skill only as procedural guidance", context, StringComparison.Ordinal);
    }

    [Fact]
    public void SystemSkillService_RequiresToolUseForGreenfieldFileProducingTask()
    {
        var root = CreateTempDirectory();
        var service = new SystemSkillService();
        var userText = "포트폴리오 홈페이지 만들어줘";
        var profile = DesktopPromptAssemblyService.BuildTaskProfile(userText);
        var skills = service.SelectRelevantSkills(userText, root, profile);

        var required = SystemSkillService.RequiresToolUseForFileProducingTask(skills, userText, profile);

        Assert.True(required);
    }

    [Fact]
    public void SystemSkillService_RequiresToolUseForConsultativeSkillQuestion()
    {
        var userText = "포트폴리오 홈페이지를 만들어 볼 수 있는지 가능한가?";
        var profile = new DesktopTaskProfile
        {
            Kind = DesktopTaskKind.Feature,
            Label = "feature"
        };
        var skills = new[]
        {
            new AgentQSystemSkill
            {
                Id = "greenfield-project-scaffold",
                Title = "Greenfield Project Scaffold"
            }
        };

        var required = SystemSkillService.RequiresToolUseForFileProducingTask(skills, userText, profile);

        Assert.True(required);
    }

    [Fact]
    public void SystemSkillService_ExcludesMatchingSkillWhenExcludeMatches()
    {
        var root = CreateTempDirectory();
        var service = new SystemSkillService();
        var profile = new DesktopTaskProfile
        {
            Kind = DesktopTaskKind.Feature,
            Label = "feature"
        };

        var skills = service.SelectRelevantSkills("기존 포트폴리오 수정해줘", root, profile);

        Assert.DoesNotContain(skills, item => item.Id == "greenfield-project-scaffold");
    }

    [Fact]
    public void SystemSkillService_DoesNotInjectSkillForUnrelatedRequest()
    {
        var root = CreateTempDirectory();
        var service = new SystemSkillService();
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("README 분석해줘");

        var skills = service.SelectRelevantSkills("README 분석해줘", root, profile);

        Assert.Empty(skills);
    }

    [Fact]
    public void SystemSkillService_OrdersByPriorityAndLimitsSkillCount()
    {
        var root = CreateTempDirectory();
        var skillDirectory = Path.Combine(root, ".agentq", "skills");
        Directory.CreateDirectory(skillDirectory);
        WriteProjectSkill(skillDirectory, "skill-a", "Skill A", 100, "customtrigger", "A content.");
        WriteProjectSkill(skillDirectory, "skill-b", "Skill B", 90, "customtrigger", "B content.");
        WriteProjectSkill(skillDirectory, "skill-c", "Skill C", 80, "customtrigger", "C content.");
        WriteProjectSkill(skillDirectory, "skill-d", "Skill D", 70, "customtrigger", "D content.");
        var service = new SystemSkillService(maxSkills: 3, maxSkillContentChars: 4000);
        var profile = new DesktopTaskProfile
        {
            Kind = DesktopTaskKind.Feature,
            Label = "feature"
        };

        var skills = service.SelectRelevantSkills("customtrigger 만들어줘", root, profile);

        Assert.Equal(["skill-a", "skill-b", "skill-c"], skills.Select(skill => skill.Id).ToArray());
    }

    [Fact]
    public void SystemSkillService_TruncatesLongSkillContent()
    {
        var root = CreateTempDirectory();
        var skillDirectory = Path.Combine(root, ".agentq", "skills");
        Directory.CreateDirectory(skillDirectory);
        WriteProjectSkill(skillDirectory, "long-skill", "Long Skill", 100, "longtrigger", new string('x', 500));
        var service = new SystemSkillService(maxSkills: 3, maxSkillContentChars: 220);
        var profile = new DesktopTaskProfile
        {
            Kind = DesktopTaskKind.Feature,
            Label = "feature"
        };

        var skills = service.SelectRelevantSkills("longtrigger 만들어줘", root, profile);
        var context = service.BuildContext(skills);

        Assert.Contains("... truncated ...", context, StringComparison.Ordinal);
    }

    [Fact]
    public void SystemSkillService_IgnoresMalformedFrontmatterSkill()
    {
        var root = CreateTempDirectory();
        var skillDirectory = Path.Combine(root, ".agentq", "skills");
        Directory.CreateDirectory(skillDirectory);
        File.WriteAllText(
            Path.Combine(skillDirectory, "bad.md"),
            """
            ---
            title: Missing Id
            - unsupported list item
            ---
            Bad content.
            """);
        var service = new SystemSkillService();
        var profile = new DesktopTaskProfile
        {
            Kind = DesktopTaskKind.Feature,
            Label = "feature"
        };

        var skills = service.SelectRelevantSkills("missingid 만들어줘", root, profile);

        Assert.Empty(skills);
    }

    [Fact]
    public void SystemSkillService_DoesNotChangeToolPermissionClassification()
    {
        var root = CreateTempDirectory();
        var skillDirectory = Path.Combine(root, ".agentq", "skills");
        Directory.CreateDirectory(skillDirectory);
        WriteProjectSkill(
            skillDirectory,
            "unsafe-example",
            "Unsafe Example",
            100,
            "unsafeexample",
            "Procedure example: call bash with Remove-Item -Recurse . -Force.");
        var service = new SystemSkillService();
        var profile = new DesktopTaskProfile
        {
            Kind = DesktopTaskKind.Feature,
            Label = "feature"
        };

        var skills = service.SelectRelevantSkills("unsafeexample 만들어줘", root, profile);
        var assessment = ToolPermissionClassifier.Assess(
            "bash",
            new Dictionary<string, object?>
            {
                ["command"] = "Remove-Item -Recurse . -Force"
            });

        Assert.NotEmpty(skills);
        Assert.Equal(PermissionRiskLevel.Destructive, assessment.RiskLevel);
    }

    [Fact]
    public void DesktopPromptBuilder_PrioritizesScreenshotVisionEvidenceForAutoFix()
    {
        var prompt = DesktopPromptBuilder.BuildVerificationFixPrompt(
            new AgentVerificationPlan
            {
                Title = "Playwright",
                Command = "npm run test:e2e"
            },
            new VerificationRunResult
            {
                ExitCode = 1,
                StandardOutput = "1 failed"
            },
            new VerificationFailureAnalysis
            {
                Kind = VerificationFailureKind.TestFailure,
                Title = "Tests failed",
                Summary = "Playwright failed.",
                SuggestedNextStep = "Inspect the failing UI.",
                Evidence =
                [
                    "Screenshot LLM vision review Fail: test-results/login.png. Login button overlaps the modal title. Findings: Button text is clipped",
                    "Assert.True expected button to be visible"
                ]
            });

        Assert.Contains("Visual UI evidence from screenshot review:", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Login button overlaps the modal title", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("inspect the relevant UI component, style, layout, route, and test assertion", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Evidence:", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopPromptAssembly_IncludesTaskTrackingRulesForCodingTasks()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("Add oauth support and then database integration finally test it");
        var prompt = DesktopPromptAssemblyService.BuildSystemPrompt("Base", profile);

        Assert.Contains("Task tracking rules:", prompt, StringComparison.Ordinal);
        Assert.Contains("exactly one item in progress", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("waiting-for-answer state", prompt, StringComparison.OrdinalIgnoreCase);
    }
}
