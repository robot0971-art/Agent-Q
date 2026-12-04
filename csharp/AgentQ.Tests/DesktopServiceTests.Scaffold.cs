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
    public void DesktopAgentService_RunsScaffoldFallbackAfterNonScaffoldPermissionDenied()
    {
        var root = CreateTempDirectory();
        var plan = new ProjectScaffoldPlanner().Plan(
            "IT개발자들이 알아야 하는 개발자용단어 웹을 만들고 싶다",
            root);
        var toolResults = new[]
        {
            ChatContent.CreateToolResult("tool-bash", "Permission denied by user", true)
        };
        var replayEntries = new[]
        {
            new ToolReplayEntry
            {
                ToolName = "bash",
                ResultPreview = "Permission denied by user",
                IsError = true
            }
        };

        Assert.True(DesktopAgentService.ShouldRunProjectScaffoldFallbackAfterPermissionDenied(
            toolResults,
            replayEntries,
            [],
            plan));
    }

    [Fact]
    public void DesktopAgentService_DoesNotRetryScaffoldFallbackWhenScaffoldPermissionDenied()
    {
        var root = CreateTempDirectory();
        var plan = new ProjectScaffoldPlanner().Plan("단어장 웹앱 만들어줘", root);
        var toolResults = new[]
        {
            ChatContent.CreateToolResult("tool-create", "Permission denied by user", true)
        };
        var replayEntries = new[]
        {
            new ToolReplayEntry
            {
                ToolName = "create_project_scaffold",
                ResultPreview = "Permission denied by user",
                IsError = true
            }
        };

        Assert.False(DesktopAgentService.ShouldRunProjectScaffoldFallbackAfterPermissionDenied(
            toolResults,
            replayEntries,
            [],
            plan));
    }

    [Fact]
    public void DesktopAgentService_SafeScaffoldDirectExecutionRequiresRegisteredPlanAndWritableMode()
    {
        var root = CreateTempDirectory();
        var unregisteredPlan = new ProjectScaffoldPlanner().Plan("포트폴리오 홈페이지 만들어줘", root);
        var registeredPlan = new ProjectScaffoldPlanRegistry().Register(unregisteredPlan, root);

        Assert.False(DesktopAgentService.ShouldExecuteSafeScaffoldDirectly(
            unregisteredPlan,
            AgentWorkMode.Coding));
        Assert.False(DesktopAgentService.ShouldExecuteSafeScaffoldDirectly(
            registeredPlan,
            AgentWorkMode.Readonly));
        Assert.True(DesktopAgentService.ShouldExecuteSafeScaffoldDirectly(
            registeredPlan,
            AgentWorkMode.Coding));
    }

    [Fact]
    public void DesktopAgentService_BuildsCollisionSummaryForExistingProjectScaffoldFiles()
    {
        var toolResults = new[]
        {
            ChatContent.CreateToolResult(
                "tool-create",
                JsonSerializer.Serialize(new
                {
                    succeeded = false,
                    createdFiles = Array.Empty<string>(),
                    skippedFiles = new[] { "package.json", "index.html", "vite.config.js" },
                    issues = new[] { "Project scaffold was not created because target files already exist." }
                }),
                false)
        };

        var shouldStop = DesktopAgentService.TryBuildProjectScaffoldCollisionSummary(toolResults, out var summary);

        Assert.True(shouldStop);
        Assert.Contains("프로젝트 생성은 진행하지 않았습니다", summary, StringComparison.Ordinal);
        Assert.Contains("package.json", summary, StringComparison.Ordinal);
        Assert.Contains("덮어쓰기 승인이 필요", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("게임", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopAgentService_BuildsScaffoldAwareNoToolRetryInstruction()
    {
        var root = CreateTempDirectory();
        var plan = new ProjectScaffoldPlanRegistry().Register(new ProjectScaffoldPlanner().Plan("Create a portfolio website", root), root);

        var retryInstruction = DesktopAgentService.BuildNoToolRetryInstruction(plan);
        var rejectMessage = DesktopAgentService.BuildNoToolCompletionMessage(plan);

        Assert.Contains("create_project_scaffold", retryInstruction, StringComparison.Ordinal);
        Assert.Contains("verify_project_scaffold", retryInstruction, StringComparison.Ordinal);
        Assert.DoesNotContain("list_directory first", retryInstruction, StringComparison.Ordinal);
        Assert.Contains("model did not call create_project_scaffold", rejectMessage, StringComparison.Ordinal);
        Assert.Contains("planId", retryInstruction, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectScaffoldPlanner_BuildPlanContext_IncludesExactToolInputs()
    {
        var root = CreateTempDirectory();
        var result = new ProjectScaffoldPlanRegistry().Register(new ProjectScaffoldPlanner().Plan("Create a portfolio website", root), root);

        var context = ProjectScaffoldPlanner.BuildPlanContext(result);

        Assert.Contains("Use this exact tool sequence", context, StringComparison.Ordinal);
        Assert.Contains("create_project_scaffold", context, StringComparison.Ordinal);
        Assert.Contains("\"planId\"", context, StringComparison.Ordinal);
        Assert.Contains("\"overwriteExistingFiles\": false", context, StringComparison.Ordinal);
        Assert.Contains("verify_project_scaffold", context, StringComparison.Ordinal);
        Assert.Contains("\"planHash\"", context, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopScaffoldIntentRouter_PrefersProjectScaffoldForPackageOnlyPortfolioRequest()
    {
        var root = CreateTempDirectory();
        await File.WriteAllTextAsync(Path.Combine(root, "package.json"), """{"dependencies":{"react":"latest"}}""");
        var recommendations = new List<WorkerScaffoldRecommendation>
        {
            new()
            {
                Name = "React application feature",
                Files =
                [
                    "<feature_dir>/<Feature>View.tsx",
                    "<feature_dir>/use<Feature>.ts"
                ],
                VerificationCommands = ["npm test"]
            },
            new()
            {
                Name = "Vite React TypeScript project",
                Files =
                [
                    "package.json",
                    "index.html",
                    "src/main.tsx",
                    "src/App.tsx"
                ],
                VerificationCommands = ["npm run build"]
            }
        };

        var selected = new DesktopScaffoldIntentRouter().SelectRecommendation(
            recommendations,
            "?ы듃?대━???앹꽦",
            root);

        Assert.Equal("Vite React TypeScript project", selected.Name);
    }

    [Fact]
    public async Task DesktopScaffoldIntentRouter_DoesNotForceProjectScaffoldForRunnableApp()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        await File.WriteAllTextAsync(Path.Combine(root, "package.json"), """{"dependencies":{"react":"latest"}}""");
        await File.WriteAllTextAsync(Path.Combine(root, "index.html"), "<div id=\"root\"></div>");
        await File.WriteAllTextAsync(Path.Combine(root, "src", "main.tsx"), "export {};");

        var shouldHandle = new DesktopScaffoldIntentRouter().ShouldHandleLocally("\uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uC0DD\uC131", root);

        Assert.False(shouldHandle);
    }

    [Fact]
    public void DesktopScaffoldIntentRouter_AsksForBriefBeforeAmbiguousPortfolioScaffold()
    {
        var root = CreateTempDirectory();

        var shouldAsk = new DesktopScaffoldIntentRouter().ShouldAskForProjectBrief(
            "\uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uC0DD\uC131",
            root);

        Assert.True(shouldAsk);
    }

    [Fact]
    public void DesktopScaffoldIntentRouter_DoesNotAskBriefForExplicitReactProjectScaffold()
    {
        var root = CreateTempDirectory();

        var router = new DesktopScaffoldIntentRouter();
        var shouldAsk = router.ShouldAskForProjectBrief("React project create", root);
        var shouldHandle = router.ShouldHandleLocally("React project create", root);

        Assert.False(shouldAsk);
        Assert.True(shouldHandle);
    }

    [Fact]
    public void ProjectScaffoldPlanner_AsksForProjectTypeForBareNewProjectWish()
    {
        var root = CreateTempDirectory();

        var result = new ProjectScaffoldPlanner().Plan(
            "\uC5EC\uAE30\uC5D0 \uC0C8\uB85C\uC6B4 \uD504\uB85C\uC81D\uD2B8\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4",
            root);

        Assert.True(result.IsGreenfieldRequest);
        Assert.False(result.CanProceed);
        Assert.Equal("generic", result.Intent?.ProjectType);
        Assert.Equal("javascript", result.Intent?.Language);
        Assert.Equal("vite-react", result.Intent?.Framework);
        Assert.Null(result.Plan);
        Assert.Contains("React", result.ClarifyingQuestion, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\uC548\uB155")]
    [InlineData("\uC694\uC998 \uD504\uB85C\uC81D\uD2B8 \uB54C\uBB38\uC5D0 \uACE0\uBBFC\uC774 \uC788\uC5B4")]
    [InlineData("\uC0C8\uB85C\uC6B4 \uD504\uB85C\uC81D\uD2B8\uB97C \uD574\uC57C \uD560\uC9C0 \uACE0\uBBFC\uC774\uC57C")]
    public void ProjectScaffoldPlanner_DoesNotPlanForConversationOnlyPrompts(string request)
    {
        var root = CreateTempDirectory();

        var result = new ProjectScaffoldPlanner().Plan(request, root);

        Assert.False(result.IsGreenfieldRequest);
        Assert.False(result.CanProceed);
        Assert.Null(result.Intent);
        Assert.Null(result.Plan);
    }

    [Fact]
    public void ProjectScaffoldPlanner_PlansPortfolioAsJavaScriptByDefault()
    {
        var root = CreateTempDirectory();

        var result = new ProjectScaffoldPlanner().Plan(
            "\uC5EC\uAE30\uC5D0 \uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uD648\uD398\uC774\uC9C0\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4",
            root);

        Assert.True(result.IsGreenfieldRequest);
        Assert.True(result.CanProceed);
        Assert.Equal("portfolio", result.Intent?.ProjectType);
        Assert.Equal("javascript", result.Intent?.Language);
        Assert.Equal("vite-react", result.Intent?.Framework);
        Assert.Contains("src/main.jsx", result.Plan!.Files);
        Assert.DoesNotContain("src/main.tsx", result.Plan.Files);
        Assert.Contains("npm run build", result.Plan.VerificationCommands);
    }

    [Fact]
    public void ProjectScaffoldPlanner_HonorsExplicitTypeScriptPortfolio()
    {
        var root = CreateTempDirectory();

        var result = new ProjectScaffoldPlanner().Plan("Create a TypeScript portfolio website", root);

        Assert.True(result.CanProceed);
        Assert.Equal("typescript", result.Intent?.Language);
        Assert.Contains("src/main.tsx", result.Plan!.Files);
        Assert.DoesNotContain("src/main.jsx", result.Plan.Files);
    }

    [Theory]
    [InlineData("Create a C++ console app project", "cpp", "cpp-cmake", "CMakeLists.txt")]
    [InlineData("Create a Go API service project", "go", "go-module", "go.mod")]
    [InlineData("Create a Rust CLI project", "rust", "rust-cargo", "Cargo.toml")]
    [InlineData("Create a Java API server project", "java", "java-maven", "pom.xml")]
    [InlineData("Create a SQL migration project", "sql", "sql-migrations", "migrations/001_initial_schema.sql")]
    [InlineData("Create a PHP web project", "php", "php-composer", "composer.json")]
    [InlineData("Create a Kotlin JVM project", "kotlin", "kotlin-gradle", "build.gradle.kts")]
    [InlineData("Create a Swift package project", "swift", "swift-package", "Package.swift")]
    [InlineData("Create a PowerShell automation project", "powershell", "powershell-script", "scripts/app.ps1")]
    [InlineData("Create a Bash shell script project", "shell", "shell-script", "scripts/app.sh")]
    [InlineData("Create an R analysis project", "r", "r-analysis", "DESCRIPTION")]
    public void ProjectScaffoldPlanner_RecognizesNativeWorkerLanguagesForGreenfieldProjects(
        string request,
        string expectedLanguage,
        string expectedFramework,
        string expectedFile)
    {
        var root = CreateTempDirectory();

        var result = new ProjectScaffoldPlanner().Plan(request, root);

        Assert.True(result.IsGreenfieldRequest);
        Assert.True(result.CanProceed);
        Assert.Equal(expectedLanguage, result.Intent?.Language);
        Assert.Equal(expectedFramework, result.Intent?.Framework);
        Assert.Contains(expectedFile, result.Plan!.Files);
    }

    [Fact]
    public void ProjectScaffoldPlanner_DoesNotMisreadDjangoAsGo()
    {
        var root = CreateTempDirectory();

        var result = new ProjectScaffoldPlanner().Plan("Create a Django app project", root);

        Assert.True(result.CanProceed);
        Assert.Equal("javascript", result.Intent?.Language);
        Assert.NotEqual("go", result.Intent?.Language);
    }

    [Fact]
    public void ProjectScaffoldPlanner_HonorsExplicitNativeLanguageInWebsiteRequest()
    {
        var root = CreateTempDirectory();

        var result = new ProjectScaffoldPlanner().Plan("Create a Go website project", root);

        Assert.True(result.CanProceed);
        Assert.Equal("go", result.Intent?.Language);
        Assert.Equal("go-module", result.Intent?.Framework);
        Assert.Contains("go.mod", result.Plan!.Files);
        Assert.DoesNotContain("package.json", result.Plan.Files);
    }

    [Fact]
    public void ProjectScaffoldPlanner_PlansPythonDataAnalysisTool()
    {
        var root = CreateTempDirectory();

        var result = new ProjectScaffoldPlanner().Plan(
            "\uD30C\uC774\uC36C\uC73C\uB85C \uAC04\uB2E8\uD55C \uB370\uC774\uD130 \uBD84\uC11D \uB3C4\uAD6C\uB97C \uB9CC\uB4E4\uC790",
            root);

        Assert.True(result.IsGreenfieldRequest);
        Assert.True(result.CanProceed);
        Assert.Equal("data-analysis-tool", result.Intent?.ProjectType);
        Assert.Equal("python", result.Intent?.Language);
        Assert.Contains("src/main.py", result.Plan!.Files);
        Assert.Contains("python -m pytest", result.Plan.VerificationCommands);
    }

    [Fact]
    public void ProjectScaffoldPlanner_CreatesSubdirectoryPlanForExistingProject()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        File.WriteAllText(Path.Combine(root, "README.md"), "existing");

        var result = new ProjectScaffoldPlanner().Plan(
            "\uC5EC\uAE30\uC5D0 \uC0C8\uB85C\uC6B4 React \uC8FC\uC2DD \uBD84\uC11D \uC0AC\uC774\uD2B8\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4",
            root);

        Assert.True(result.IsGreenfieldRequest);
        Assert.True(result.CanProceed);
        Assert.Equal("stock-analysis", result.Intent?.ProjectType);
        Assert.All(result.Plan!.Files, file => Assert.StartsWith("stock-analysis-site/", file, StringComparison.Ordinal));
        Assert.Contains("stock-analysis-site/package.json", result.Plan.Files);
        Assert.Contains("stock-analysis-site/src/main.jsx", result.Plan.Files);
        Assert.Contains("cmd /c cd stock-analysis-site && npm install", result.Plan.VerificationCommands);
        Assert.Contains("cmd /c cd stock-analysis-site && npm run build", result.Plan.VerificationCommands);
        Assert.All(result.Plan.VerificationCommands, command => Assert.True(VerificationCommandPolicy.IsAllowed(command)));
    }

    [Fact]
    public void ProjectScaffoldPlanner_TreatsOnlyAgentMetadataAndEmptyCommandArtifactsAsEmptyWorkspace()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        Directory.CreateDirectory(Path.Combine(root, ".agentq"));
        Directory.CreateDirectory(Path.Combine(root, ".agents"));
        Directory.CreateDirectory(Path.Combine(root, ".codex"));
        Directory.CreateDirectory(Path.Combine(root, ".codex-build"));
        File.WriteAllText(Path.Combine(root, "cd"), string.Empty);
        File.WriteAllText(Path.Combine(root, "dotnet"), string.Empty);

        var result = new ProjectScaffoldPlanner().Plan("\uC0C8\uB85C\uC6B4 \uD504\uB85C\uC81D\uD2B8\uB85C \uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uD648\uD398\uC774\uC9C0 \uB9CC\uB4E4\uC5B4\uC918", root);

        Assert.True(result.IsGreenfieldRequest);
        Assert.True(result.CanProceed);
        Assert.NotNull(result.Plan);
        Assert.Equal("portfolio", result.Intent?.ProjectType);
    }

    [Fact]
    public void ProjectScaffoldPlanner_UsesSubdirectoryWhenNonEmptyCommandArtifactExists()
    {
        var root = CreateTempDirectory();
        File.WriteAllText(Path.Combine(root, "dotnet"), "not an empty shell artifact");

        var result = new ProjectScaffoldPlanner().Plan("\uC0C8\uB85C\uC6B4 \uD504\uB85C\uC81D\uD2B8\uB85C \uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uD648\uD398\uC774\uC9C0 \uB9CC\uB4E4\uC5B4\uC918", root);

        Assert.True(result.IsGreenfieldRequest);
        Assert.True(result.CanProceed);
        Assert.All(result.Plan!.Files, file => Assert.StartsWith("portfolio-site/", file, StringComparison.Ordinal));
        Assert.DoesNotContain("package.json", result.Plan.Files);
        Assert.Contains("portfolio-site/package.json", result.Plan.Files);
    }

    [Fact]
    public void ProjectScaffoldPlanner_BuildsPlanContext()
    {
        var root = CreateTempDirectory();
        var result = new ProjectScaffoldPlanRegistry().Register(new ProjectScaffoldPlanner().Plan("Create a portfolio website", root), root);

        var context = ProjectScaffoldPlanner.BuildPlanContext(result);

        Assert.Contains("Project scaffold preflight plan", context, StringComparison.Ordinal);
        Assert.Contains("projectType: portfolio", context, StringComparison.Ordinal);
        Assert.Contains("language: javascript", context, StringComparison.Ordinal);
        Assert.Contains("src/main.jsx", context, StringComparison.Ordinal);
        Assert.Contains("planId:", context, StringComparison.Ordinal);
        Assert.Contains("\"planId\"", context, StringComparison.Ordinal);
        Assert.Contains("planHash:", context, StringComparison.Ordinal);
        Assert.Contains("\"planHash\"", context, StringComparison.Ordinal);
        Assert.Contains("Do not show it to the user", context, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("IT \uC6A9\uC5B4 \uBAA8\uC544\uB193\uC740 \uC6F9\uC0AC\uC774\uD2B8 \uB9CC\uB4E4\uC5B4\uC918", "glossary")]
    [InlineData("\uC6A9\uC5B4\uC9D1 \uB9CC\uB4E4\uC5B4\uC918", "glossary")]
    [InlineData("Create a terminology glossary website", "glossary")]
    [InlineData("IT개발자들이 알아야 하는 개발자용단어 웹을 만들고 싶다", "wordbook")]
    [InlineData("개발자 기본 단어장 웹앱 만들어줘", "wordbook")]
    [InlineData("단어장 만들어줘", "wordbook")]
    [InlineData("쇼핑몰 장바구니 앱 생성", "shopping-cart")]
    [InlineData("쇼핑몰 만들어줘", "shopping-cart")]
    [InlineData("블로그 웹사이트 만들자", "blog")]
    [InlineData("블로그 만들어줘", "blog")]
    public void ProjectScaffoldPlanner_BuildsViteReactPlanForCommonKoreanWebApps(string request, string expectedProjectType)
    {
        var root = CreateTempDirectory();
        var result = new ProjectScaffoldPlanner().Plan(request, root);

        Assert.True(result.IsGreenfieldRequest);
        Assert.True(result.CanProceed);
        Assert.NotNull(result.Intent);
        Assert.NotNull(result.Plan);
        Assert.Equal(expectedProjectType, result.Intent.ProjectType);
        Assert.Equal("javascript", result.Intent.Language);
        Assert.Equal("vite-react", result.Intent.Framework);
        Assert.Contains("src/App.jsx", result.Plan.Files);
    }

    [Fact]
    public void ProjectScaffoldPlanner_DoesNotTreatBareWordQuestionAsWordbookProject()
    {
        var root = CreateTempDirectory();
        var result = new ProjectScaffoldPlanner().Plan("단어 몇 개 설명해줘", root);

        Assert.False(result.CanProceed);
        Assert.Null(result.Intent);
        Assert.Null(result.Plan);
    }

    [Fact]
    public async Task DesktopProjectScaffoldPlanTool_ReturnsProceedingPlan()
    {
        var root = CreateTempDirectory();
        var tool = new DesktopProjectScaffoldPlanTool(root);

        var result = await tool.ExecuteAsync(new Dictionary<string, object?>
        {
            ["request"] = "\uADF8\uB7FC Python \uB370\uC774\uD130 \uBD84\uC11D \uB3C4\uAD6C\uB85C \uD558\uC790"
        });

        Assert.False(result.IsError, result.ErrorMessage);
        using var document = JsonDocument.Parse(result.Content);
        var rootElement = document.RootElement;
        Assert.True(rootElement.GetProperty("isGreenfieldRequest").GetBoolean());
        Assert.True(rootElement.GetProperty("canProceed").GetBoolean());
        Assert.Equal("python", rootElement.GetProperty("intent").GetProperty("language").GetString());
        Assert.False(string.IsNullOrWhiteSpace(rootElement.GetProperty("planId").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(rootElement.GetProperty("planHash").GetString()));
        var files = rootElement.GetProperty("plan").GetProperty("files").EnumerateArray()
            .Select(file => file.GetString())
            .ToList();
        Assert.Contains("src/main.py", files);
        Assert.Contains("Project scaffold preflight plan", rootElement.GetProperty("planContext").GetString());
    }

    [Fact]
    public async Task DesktopProjectScaffoldPlanTool_DefaultsBareNewProjectRequest()
    {
        var root = CreateTempDirectory();
        var tool = new DesktopProjectScaffoldPlanTool(root);

        var result = await tool.ExecuteAsync(new Dictionary<string, object?>
        {
            ["request"] = "\uC0C8 \uD504\uB85C\uC81D\uD2B8 \uB9CC\uB4E4\uC790"
        });

        Assert.False(result.IsError, result.ErrorMessage);
        using var document = JsonDocument.Parse(result.Content);
        var rootElement = document.RootElement;
        Assert.True(rootElement.GetProperty("isGreenfieldRequest").GetBoolean());
        Assert.True(rootElement.GetProperty("canProceed").GetBoolean());
        Assert.Equal("generic", rootElement.GetProperty("intent").GetProperty("projectType").GetString());
        Assert.Equal("javascript", rootElement.GetProperty("intent").GetProperty("language").GetString());
        Assert.Equal("vite-react", rootElement.GetProperty("intent").GetProperty("framework").GetString());
        Assert.NotEqual(JsonValueKind.Null, rootElement.GetProperty("plan").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(rootElement.GetProperty("planId").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(rootElement.GetProperty("planHash").GetString()));
        var files = rootElement.GetProperty("plan").GetProperty("files").EnumerateArray()
            .Select(file => file.GetString())
            .ToList();
        Assert.Contains("src/main.jsx", files);
    }

    [Fact]
    public async Task DesktopProjectScaffoldCreateTool_CreatesJavaScriptPortfolioFiles()
    {
        var root = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = PortfolioIntent();
        var plan = PortfolioPlan();
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldCreateTool(root, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.False(result.IsError, result.ErrorMessage);
        using var document = JsonDocument.Parse(result.Content);
        var rootElement = document.RootElement;
        Assert.True(rootElement.GetProperty("succeeded").GetBoolean());
        var created = rootElement.GetProperty("createdFiles").EnumerateArray()
            .Select(file => file.GetString())
            .ToList();
        Assert.Contains("package.json", created);
        Assert.Contains("src/main.jsx", created);
        Assert.Contains("src/App.jsx", created);
        Assert.True(File.Exists(Path.Combine(root, "package.json")));
        Assert.True(File.Exists(Path.Combine(root, "src", "main.jsx")));
        Assert.True(File.Exists(Path.Combine(root, "vite.config.js")));
        Assert.Contains("/src/main.jsx", File.ReadAllText(Path.Combine(root, "index.html")), StringComparison.Ordinal);
        Assert.Contains("defineConfig", File.ReadAllText(Path.Combine(root, "vite.config.js")), StringComparison.Ordinal);
        Assert.Contains("@vitejs/plugin-react", File.ReadAllText(Path.Combine(root, "vite.config.js")), StringComparison.Ordinal);
        Assert.Contains("import App from \"./App.jsx\"", File.ReadAllText(Path.Combine(root, "src", "main.jsx")), StringComparison.Ordinal);
        Assert.Contains("\"build\": \"vite build\"", File.ReadAllText(Path.Combine(root, "package.json")), StringComparison.Ordinal);
        Assert.DoesNotContain("typescript", File.ReadAllText(Path.Combine(root, "package.json")), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DesktopProjectScaffoldCreateTool_CreatesSubdirectoryProjectFilesInExistingWorkspace()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        File.WriteAllText(Path.Combine(root, "README.md"), "existing");
        var registry = new ProjectScaffoldPlanRegistry();
        var plan = new ProjectScaffoldPlanner().Plan(
            "\uC5EC\uAE30\uC5D0 \uC0C8\uB85C\uC6B4 React \uC8FC\uC2DD \uBD84\uC11D \uC0AC\uC774\uD2B8\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4",
            root);
        var record = RegisterScaffoldPlan(registry, plan.Intent!, plan.Plan!, root);
        var tool = new DesktopProjectScaffoldCreateTool(root, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.False(result.IsError, result.ErrorMessage);
        using var document = JsonDocument.Parse(result.Content);
        var rootElement = document.RootElement;
        Assert.True(rootElement.GetProperty("succeeded").GetBoolean());
        var created = rootElement.GetProperty("createdFiles").EnumerateArray()
            .Select(file => file.GetString())
            .ToList();
        Assert.Contains("stock-analysis-site/package.json", created);
        Assert.Contains("stock-analysis-site/src/main.jsx", created);
        Assert.False(File.Exists(Path.Combine(root, "package.json")));
        Assert.True(File.Exists(Path.Combine(root, "stock-analysis-site", "package.json")));
        Assert.Contains("/src/main.jsx", File.ReadAllText(Path.Combine(root, "stock-analysis-site", "index.html")), StringComparison.Ordinal);
        Assert.Contains("import App from \"./App.jsx\"", File.ReadAllText(Path.Combine(root, "stock-analysis-site", "src", "main.jsx")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopAgentService_RecordsProjectScaffoldCreatedFilesAsFileChanges()
    {
        var root = CreateTempDirectory();
        var planRegistry = new ProjectScaffoldPlanRegistry();
        var record = RegisterScaffoldPlan(planRegistry, PortfolioIntent(), PortfolioPlan(), root);
        var toolRegistry = new ToolRegistry();
        toolRegistry.Register(new DesktopProjectScaffoldCreateTool(root, planRegistry: planRegistry));
        var changedFiles = new List<FileChangeRecord>();
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var toolUse = ChatContent.CreateToolUse(
            "tool-scaffold",
            "create_project_scaffold",
            JsonSerializer.Serialize(ScaffoldToolInput(record)));

        await InvokeExecuteToolsAsync(
            service,
            [toolUse],
            toolRegistry,
            new AllowAllPermissionEnforcer(),
            new DesktopToolCallbacks
            {
                OnFileChanged = changedFiles.Add
            },
            root);

        Assert.Contains(changedFiles, change => change.RelativePath == "package.json");
        Assert.Contains(changedFiles, change => change.RelativePath == "src/main.jsx");
        Assert.All(changedFiles, change => Assert.False(string.IsNullOrWhiteSpace(change.SnapshotPath)));
    }

    [Fact]
    public async Task DesktopAgentService_SafeScaffoldModeCreatesProjectBeforeModelCall()
    {
        var root = CreateTempDirectory();
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var permissionEnforcer = new RecordingPermissionEnforcer(toolName =>
            toolName is "create_project_scaffold" or "verify_project_scaffold");

        var result = await service.SendAsync(
            new ProviderConfiguration
            {
                DesktopAutoAttachWorkspaceContext = false,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding"
            },
            "포트폴리오 홈페이지 만들어줘",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer);

        Assert.True(File.Exists(Path.Combine(root, "package.json")));
        Assert.True(File.Exists(Path.Combine(root, "src", "App.jsx")));
        Assert.Contains("Prepared project scaffold was created", result, StringComparison.Ordinal);
        Assert.Contains("Verification:", result, StringComparison.Ordinal);
        Assert.Contains("create_project_scaffold", permissionEnforcer.RequestedTools);
        Assert.DoesNotContain("verify_project_scaffold", permissionEnforcer.RequestedTools);
        Assert.Null(httpClientFactory.LastRequest);
    }

    [Fact]
    public async Task DesktopAgentService_WritesDiagnosticsForSafeScaffoldLifecycle()
    {
        var root = CreateTempDirectory();
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var permissionEnforcer = new RecordingPermissionEnforcer(toolName =>
            toolName is "create_project_scaffold" or "verify_project_scaffold");

        await service.SendAsync(
            new ProviderConfiguration
            {
                DesktopAutoAttachWorkspaceContext = false,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding"
            },
            "React 포트폴리오 사이트 만들어줘",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer);

        var log = await File.ReadAllTextAsync(DesktopDiagnosticsService.GetWorkspaceDiagnosticsPath(root));

        Assert.Contains("turn_started", log, StringComparison.Ordinal);
        Assert.Contains("safe_scaffold_direct_decision", log, StringComparison.Ordinal);
        Assert.Contains("tool_execution_starting", log, StringComparison.Ordinal);
        Assert.Contains("tool_execution_completed", log, StringComparison.Ordinal);
        Assert.Contains("file_change_recorded", log, StringComparison.Ordinal);
        Assert.Contains("turn_completed", log, StringComparison.Ordinal);
        Assert.Contains("tool_replay_saved", log, StringComparison.Ordinal);
        Assert.Contains("trace=", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopAgentService_DoesNotPrimaryScaffoldWhenProviderIntentJsonFails()
    {
        const string responseBody =
            """
            {
              "id": "chatcmpl_intent_invalid",
              "model": "intent-test",
              "choices": [
                {
                  "index": 0,
                  "message": {
                    "role": "assistant",
                    "content": "This is not structured JSON."
                  },
                  "finish_reason": "stop"
                }
              ]
            }
            """;
        var root = CreateTempDirectory();
        using var httpClientFactory = new StubHttpClientFactory(responseBody, contentType: "application/json");
        var service = CreateDesktopAgentService(httpClientFactory);
        var permissionEnforcer = new RecordingPermissionEnforcer(toolName => toolName == "create_project_scaffold");

        var result = await service.SendAsync(
            new ProviderConfiguration
            {
                Provider = "openai",
                BaseUrl = "http://localhost/v1",
                Model = "intent-test",
                DesktopAutoAttachWorkspaceContext = false,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding"
            },
            "React 주식 분석 사이트 만들어줘",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer);

        Assert.False(File.Exists(Path.Combine(root, "package.json")));
        Assert.False(File.Exists(Path.Combine(root, "src", "App.jsx")));
        Assert.DoesNotContain("Prepared project scaffold was created", result, StringComparison.Ordinal);
        Assert.DoesNotContain("create_project_scaffold", permissionEnforcer.RequestedTools);
        Assert.NotEmpty(result);
        Assert.NotNull(httpClientFactory.LastRequest);
    }

    [Fact]
    public async Task DesktopAgentService_DoesNotRecoverBareProjectScaffoldWhenIntentJsonFails()
    {
        const string responseBody =
            """
            {
              "id": "chatcmpl_intent_invalid",
              "model": "intent-test",
              "choices": [
                {
                  "index": 0,
                  "message": {
                    "role": "assistant",
                    "content": "This is not structured JSON."
                  },
                  "finish_reason": "stop"
                }
              ]
            }
            """;
        var root = CreateTempDirectory();
        using var httpClientFactory = new StubHttpClientFactory(responseBody, contentType: "application/json");
        var service = CreateDesktopAgentService(httpClientFactory);
        var permissionEnforcer = new RecordingPermissionEnforcer(_ => true);

        var result = await service.SendAsync(
            new ProviderConfiguration
            {
                Provider = "openai",
                BaseUrl = "http://localhost/v1",
                Model = "intent-test",
                DesktopAutoAttachWorkspaceContext = false,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding"
            },
            "\uC0C8 \uD504\uB85C\uC81D\uD2B8 \uB9CC\uB4E4\uC5B4\uC918",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer);

        Assert.False(File.Exists(Path.Combine(root, "package.json")));
        Assert.False(Directory.Exists(Path.Combine(root, "src")));
        Assert.Contains("\uBB34\uC5C7\uC744 \uB9CC\uB4E4\uC9C0", result, StringComparison.Ordinal);
        Assert.DoesNotContain("create_project_scaffold", permissionEnforcer.RequestedTools);
        Assert.NotNull(httpClientFactory.LastRequest);
    }

    [Fact]
    public async Task DesktopAgentService_DoesNotScaffoldForConsultativeWebsiteQuestion()
    {
        const string responseBody =
            """
            {
              "id": "chatcmpl_intent_action",
              "model": "intent-test",
              "choices": [
                {
                  "index": 0,
                  "message": {
                    "role": "assistant",
                    "content": "{\"type\":\"Action\",\"confidence\":0.96,\"rationale\":\"The user mentions making a website.\",\"actionKind\":\"create\",\"requiresWrite\":true,\"requiresShell\":false,\"requiresNetwork\":false,\"isConcreteEnough\":true,\"clarifyingQuestion\":\"\"}"
                  },
                  "finish_reason": "stop"
                }
              ]
            }
            """;
        var root = CreateTempDirectory();
        using var httpClientFactory = new StubHttpClientFactory(responseBody, contentType: "application/json");
        var service = CreateDesktopAgentService(httpClientFactory);
        var permissionEnforcer = new RecordingPermissionEnforcer(_ => true);

        var result = await service.SendAsync(
            new ProviderConfiguration
            {
                Provider = "openai",
                BaseUrl = "http://localhost/v1",
                Model = "intent-test",
                DesktopAutoAttachWorkspaceContext = false,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding"
            },
            "그럼 웹사이트는 어떤걸 만들어 볼까",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer);

        Assert.False(File.Exists(Path.Combine(root, "package.json")));
        Assert.False(Directory.Exists(Path.Combine(root, "portfolio-site")));
        Assert.DoesNotContain("create_project_scaffold", permissionEnforcer.RequestedTools);
        Assert.NotNull(httpClientFactory.LastRequest);
        Assert.NotEmpty(result);
    }

    [Fact]
    public async Task DesktopAgentService_SafeScaffoldModeDoesNotCreateWithoutApproval()
    {
        var root = CreateTempDirectory();
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var permissionEnforcer = new RecordingPermissionEnforcer(_ => false);

        var result = await service.SendAsync(
            new ProviderConfiguration
            {
                DesktopAutoAttachWorkspaceContext = false,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding"
            },
            "\uC5EC\uAE30\uC5D0 \uC0C8 \uD504\uB85C\uC81D\uD2B8 \uB9CC\uB4E4\uC790",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer);

        Assert.False(File.Exists(Path.Combine(root, "package.json")));
        Assert.False(Directory.Exists(Path.Combine(root, "src")));
        Assert.Contains("\uBB34\uC5C7\uC744 \uB9CC\uB4E4\uC9C0", result, StringComparison.Ordinal);
        Assert.DoesNotContain("create_project_scaffold", permissionEnforcer.RequestedTools);
        Assert.DoesNotContain("verify_project_scaffold", permissionEnforcer.RequestedTools);
        Assert.Null(httpClientFactory.LastRequest);
    }

    [Fact]
    public async Task DesktopAgentService_SafeScaffoldPrimaryRunsEveryVerificationCommand()
    {
        var root = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = new ProjectScaffoldIntentModel
        {
            ProjectType = "multi-verify",
            Language = "javascript",
            Framework = "vite-react"
        };
        var plan = new ProjectScaffoldPlanModel
        {
            Name = "Multi verification scaffold",
            Files = ["package.json"],
            VerificationCommands = ["npm run lint", "npm run build"]
        };
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var projectScaffoldPlan = new ProjectScaffoldPlanningResult
        {
            IsGreenfieldRequest = true,
            CanProceed = true,
            Intent = record.Intent,
            Plan = record.Plan,
            PlanId = record.PlanId,
            PlanHash = record.PlanHash
        };
        var toolRegistry = new ToolRegistry();
        var verificationTool = new RecordingProjectScaffoldVerifyTool();
        toolRegistry.Register(verificationTool);
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var executedCommands = new List<string>();

        await InvokeExecutePreparedProjectScaffoldVerificationAsync(
            service,
            projectScaffoldPlan,
            toolRegistry,
            new AllowAllPermissionEnforcer(),
            root,
            executedCommands);

        Assert.Equal(["npm run lint", "npm run build"], verificationTool.Commands);
        Assert.Equal(["npm run lint", "npm run build"], executedCommands);
    }

    [Fact]
    public async Task DesktopAgentService_BlocksScaffoldPlanningToolForConversationIntent()
    {
        var root = CreateTempDirectory();
        var planRegistry = new ProjectScaffoldPlanRegistry();
        var toolRegistry = new ToolRegistry();
        toolRegistry.Register(new DesktopProjectScaffoldPlanTool(root, planRegistry: planRegistry));
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var input = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["request"] = "Vite React JavaScript IT developer glossary website"
        });

        var results = await InvokeExecuteToolsAsync(
            service,
            [ChatContent.CreateToolUse("tool-plan", "plan_project_scaffold", input)],
            toolRegistry,
            new AllowAllPermissionEnforcer(),
            new DesktopToolCallbacks(),
            root,
            TurnIntentClassifier.Classify("\uC774 \uD3F4\uB354\uC5D0 IT \uC6A9\uC5B4\uC9D1 \uC6F9\uC740 \uC5B4\uB5BB\uAC8C \uD574\uC57C \uD560\uAE4C?"));

        var result = Assert.Single(results);
        Assert.False(result.IsToolError, result.ToolResult);
        Assert.Contains("planId", result.ToolResult, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopProjectScaffoldCreateTool_CreatesPythonDataAnalysisFilesWithMatchingImports()
    {
        var root = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = PythonDataAnalysisIntent();
        var plan = PythonDataAnalysisPlan();
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldCreateTool(root, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.False(result.IsError, result.ErrorMessage);
        using var document = JsonDocument.Parse(result.Content);
        var rootElement = document.RootElement;
        Assert.True(rootElement.GetProperty("succeeded").GetBoolean());
        Assert.True(File.Exists(Path.Combine(root, "src", "analyzer.py")));
        Assert.True(File.Exists(Path.Combine(root, "src", "main.py")));
        Assert.True(File.Exists(Path.Combine(root, "tests", "test_analyzer.py")));
        Assert.Contains("from src.analyzer import create_data_analysis_tool_message", File.ReadAllText(Path.Combine(root, "src", "main.py")), StringComparison.Ordinal);
        Assert.Contains("from src.analyzer import create_data_analysis_tool_message", File.ReadAllText(Path.Combine(root, "tests", "test_analyzer.py")), StringComparison.Ordinal);
        Assert.Contains("pytest", File.ReadAllText(Path.Combine(root, "requirements.txt")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopProjectScaffoldCreateTool_CreatesFastApiFilesWithMatchingImports()
    {
        var root = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = FastApiIntent();
        var plan = FastApiPlan();
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldCreateTool(root, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.False(result.IsError, result.ErrorMessage);
        using var document = JsonDocument.Parse(result.Content);
        var rootElement = document.RootElement;
        Assert.True(rootElement.GetProperty("succeeded").GetBoolean());
        Assert.Contains("from app.routes import router", File.ReadAllText(Path.Combine(root, "app", "main.py")), StringComparison.Ordinal);
        Assert.Contains("app = FastAPI()", File.ReadAllText(Path.Combine(root, "app", "main.py")), StringComparison.Ordinal);
        Assert.Contains("router = APIRouter", File.ReadAllText(Path.Combine(root, "app", "routes.py")), StringComparison.Ordinal);
        Assert.Contains("from app.main import app", File.ReadAllText(Path.Combine(root, "tests", "test_app.py")), StringComparison.Ordinal);
        Assert.Contains("fastapi", File.ReadAllText(Path.Combine(root, "requirements.txt")), StringComparison.Ordinal);
        Assert.Contains("httpx", File.ReadAllText(Path.Combine(root, "requirements.txt")), StringComparison.Ordinal);
        Assert.Contains("pytest", File.ReadAllText(Path.Combine(root, "requirements.txt")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProjectScaffoldIntegration_JavaScriptPortfolioBuildsWithNpm()
    {
        if (!ProjectScaffoldIntegrationEnabled())
        {
            return;
        }

        var root = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = PortfolioIntent();
        var plan = PortfolioPlan();
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldCreateTool(root, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.False(result.IsError, result.ErrorMessage);
        var install = await RunCommandAsync(root, "cmd.exe", "/c npm install", timeoutSeconds: 180);
        Assert.True(install.ExitCode == 0, install.CombinedOutput);
        var build = await RunCommandAsync(root, "cmd.exe", "/c npm run build", timeoutSeconds: 120);
        Assert.True(build.ExitCode == 0, build.CombinedOutput);
        Assert.True(Directory.Exists(Path.Combine(root, "dist")));
    }

    [Fact]
    public async Task ProjectScaffoldIntegration_PythonDataAnalysisPassesPytest()
    {
        if (!ProjectScaffoldIntegrationEnabled())
        {
            return;
        }

        var root = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = PythonDataAnalysisIntent();
        var plan = PythonDataAnalysisPlan();
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldCreateTool(root, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.False(result.IsError, result.ErrorMessage);
        var pytest = await RunCommandAsync(root, "python", "-m pytest", timeoutSeconds: 120);
        Assert.True(pytest.ExitCode == 0, pytest.CombinedOutput);
    }

    [Fact]
    public async Task DesktopProjectScaffoldCreateTool_SkipsExistingFilesAndCreatesMissingFilesByDefault()
    {
        var root = CreateTempDirectory();
        File.WriteAllText(Path.Combine(root, "package.json"), "{}");
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = PortfolioIntent();
        var plan = PortfolioPlan();
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldCreateTool(root, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.False(result.IsError, result.ErrorMessage);
        using var document = JsonDocument.Parse(result.Content);
        var rootElement = document.RootElement;
        Assert.True(rootElement.GetProperty("succeeded").GetBoolean());
        var skipped = rootElement.GetProperty("skippedFiles").EnumerateArray()
            .Select(file => file.GetString())
            .ToList();
        var created = rootElement.GetProperty("createdFiles").EnumerateArray()
            .Select(file => file.GetString())
            .ToList();
        Assert.Contains("package.json", skipped);
        Assert.Contains("src/App.jsx", created);
        Assert.Equal("{}", File.ReadAllText(Path.Combine(root, "package.json")));
        Assert.True(File.Exists(Path.Combine(root, "src", "App.jsx")));
        Assert.Empty(rootElement.GetProperty("issues").EnumerateArray());
    }

    [Fact]
    public async Task DesktopProjectScaffoldCreateTool_CompletesPartialViteScaffoldWhenTopLevelFilesExist()
    {
        var root = CreateTempDirectory();
        File.WriteAllText(Path.Combine(root, "package.json"), "{}");
        File.WriteAllText(Path.Combine(root, "index.html"), "<div id=\"root\"></div>");
        File.WriteAllText(Path.Combine(root, "vite.config.js"), "export default {};");
        var registry = new ProjectScaffoldPlanRegistry();
        var record = RegisterScaffoldPlan(registry, PortfolioIntent(), PortfolioPlan(), root);
        var tool = new DesktopProjectScaffoldCreateTool(root, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.False(result.IsError, result.ErrorMessage);
        using var document = JsonDocument.Parse(result.Content);
        var rootElement = document.RootElement;
        Assert.True(rootElement.GetProperty("succeeded").GetBoolean());
        var skipped = rootElement.GetProperty("skippedFiles").EnumerateArray()
            .Select(file => file.GetString())
            .ToList();
        var created = rootElement.GetProperty("createdFiles").EnumerateArray()
            .Select(file => file.GetString())
            .ToList();
        Assert.Contains("package.json", skipped);
        Assert.Contains("index.html", skipped);
        Assert.Contains("vite.config.js", skipped);
        Assert.Contains("src/main.jsx", created);
        Assert.Contains("src/App.jsx", created);
        Assert.Contains("src/styles.css", created);
        Assert.Equal("{}", File.ReadAllText(Path.Combine(root, "package.json")));
    }

    [Fact]
    public async Task DesktopProjectScaffoldCreateTool_ReportsAllExistingFilesWhenNothingWasCreated()
    {
        var root = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = PortfolioIntent();
        var plan = PortfolioPlan();
        foreach (var file in plan.Files)
        {
            var path = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "existing");
        }

        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldCreateTool(root, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.False(result.IsError, result.ErrorMessage);
        using var document = JsonDocument.Parse(result.Content);
        var rootElement = document.RootElement;
        Assert.False(rootElement.GetProperty("succeeded").GetBoolean());
        Assert.Empty(rootElement.GetProperty("createdFiles").EnumerateArray());
        Assert.Equal(plan.Files.Count, rootElement.GetProperty("skippedFiles").EnumerateArray().Count());
        Assert.Contains("every target file already exists", string.Join(" ", rootElement.GetProperty("issues").EnumerateArray().Select(issue => issue.GetString())), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopProjectScaffoldCreateTool_RejectsRequestWithoutApprovedPlan()
    {
        var root = CreateTempDirectory();
        var tool = new DesktopProjectScaffoldCreateTool(root);

        var result = await tool.ExecuteAsync(new Dictionary<string, object?>
        {
            ["request"] = "Create a portfolio website"
        });

        Assert.True(result.IsError);
        Assert.Contains("Call plan_project_scaffold first", result.ErrorMessage, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(root, "package.json")));
    }

    [Fact]
    public async Task DesktopProjectScaffoldCreateTool_RejectsPlanThatEscapesWorkspace()
    {
        var root = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = PortfolioIntent();
        var plan = new ProjectScaffoldPlanModel
        {
            Name = "unsafe scaffold",
            Files = ["../outside.txt"],
            VerificationCommands = []
        };
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldCreateTool(root, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.True(result.IsError);
        Assert.Contains("escapes the workspace", result.ErrorMessage, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Directory.GetParent(root)!.FullName, "outside.txt")));
    }

    [Fact]
    public async Task DesktopProjectScaffoldCreateTool_RejectsMismatchedPlanHash()
    {
        var root = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = PortfolioIntent();
        var plan = PortfolioPlan();
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldCreateTool(root, planRegistry: registry);

        var input = ScaffoldToolInput(record);
        input["planHash"] = "bad-hash";
        var result = await tool.ExecuteAsync(input);

        Assert.True(result.IsError);
        Assert.Contains("plan hash", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(root, "package.json")));
    }

    [Fact]
    public async Task DesktopProjectScaffoldCreateTool_RejectsUnknownPlanId()
    {
        var root = CreateTempDirectory();
        var tool = new DesktopProjectScaffoldCreateTool(root, planRegistry: new ProjectScaffoldPlanRegistry());

        var result = await tool.ExecuteAsync(new Dictionary<string, object?>
        {
            ["planId"] = "psc_missing",
            ["planHash"] = "unused"
        });

        Assert.True(result.IsError);
        Assert.Contains("planId", result.ErrorMessage, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(root, "package.json")));
    }

    [Fact]
    public async Task DesktopProjectScaffoldCreateTool_RejectsPlanIdFromDifferentWorkspace()
    {
        var originalRoot = CreateTempDirectory();
        var selectedRoot = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var record = RegisterScaffoldPlan(registry, PortfolioIntent(), PortfolioPlan(), originalRoot);
        var tool = new DesktopProjectScaffoldCreateTool(selectedRoot, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.True(result.IsError);
        Assert.Contains("different workspace", result.ErrorMessage, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(selectedRoot, "package.json")));
    }

    [Fact]
    public async Task DesktopProjectScaffoldCreateTool_RejectsSnapshotThatDoesNotMatchPlanId()
    {
        var root = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var record = RegisterScaffoldPlan(registry, PortfolioIntent(), PortfolioPlan(), root);
        var tool = new DesktopProjectScaffoldCreateTool(root, planRegistry: registry);
        var input = ScaffoldToolInput(record);
        input["plan"] = PythonDataAnalysisPlan();

        var result = await tool.ExecuteAsync(input);

        Assert.True(result.IsError);
        Assert.Contains("snapshot does not match", result.ErrorMessage, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(root, "package.json")));
    }

    [Fact]
    public async Task DesktopProjectScaffoldVerifyTool_RunsApprovedPlanCommand()
    {
        var root = CreateTempDirectory();
        File.WriteAllText(Path.Combine(root, "test.cmd"), "@echo off\r\necho scaffold ok\r\nexit /b 0\r\n");
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = TestScaffoldIntent();
        var plan = TestCommandPlan();
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldVerifyTool(root, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.False(result.IsError, result.ErrorMessage);
        using var document = JsonDocument.Parse(result.Content);
        var rootElement = document.RootElement;
        Assert.True(rootElement.GetProperty("succeeded").GetBoolean());
        Assert.Equal("cmd /c .\\test.cmd", rootElement.GetProperty("command").GetString());
        Assert.Equal(0, rootElement.GetProperty("exitCode").GetInt32());
        Assert.Contains("scaffold ok", rootElement.GetProperty("combinedOutput").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DesktopProjectScaffoldVerifyTool_RejectsCommandOutsideApprovedPlan()
    {
        var root = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = PortfolioIntent();
        var plan = PortfolioPlan();
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldVerifyTool(root, planRegistry: registry);

        var input = ScaffoldToolInput(record);
        input["command"] = "npm test";
        var result = await tool.ExecuteAsync(input);

        Assert.True(result.IsError);
        Assert.Contains("not part of the approved", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopProjectScaffoldVerifyTool_RejectsUnsafeCommandEvenWhenListedInPlan()
    {
        var root = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = TestScaffoldIntent();
        var plan = new ProjectScaffoldPlanModel
        {
            Name = "unsafe scaffold",
            Files = [],
            VerificationCommands = ["Remove-Item -Recurse . -Force"]
        };
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldVerifyTool(root, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.True(result.IsError);
        Assert.Contains("not allowed by the verification command policy", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopProjectScaffoldVerifyTool_RejectsMismatchedPlanHash()
    {
        var root = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = TestScaffoldIntent();
        var plan = TestCommandPlan();
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldVerifyTool(root, planRegistry: registry);

        var input = ScaffoldToolInput(record);
        input["planHash"] = "bad-hash";
        var result = await tool.ExecuteAsync(input);

        Assert.True(result.IsError);
        Assert.Contains("plan hash", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DesktopProjectScaffoldVerifyTool_RejectsUnknownPlanId()
    {
        var root = CreateTempDirectory();
        var tool = new DesktopProjectScaffoldVerifyTool(root, planRegistry: new ProjectScaffoldPlanRegistry());

        var result = await tool.ExecuteAsync(new Dictionary<string, object?>
        {
            ["planId"] = "psc_missing",
            ["planHash"] = "unused"
        });

        Assert.True(result.IsError);
        Assert.Contains("planId", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopProjectScaffoldVerifyTool_RejectsPlanIdFromDifferentWorkspace()
    {
        var originalRoot = CreateTempDirectory();
        var selectedRoot = CreateTempDirectory();
        var registry = new ProjectScaffoldPlanRegistry();
        var record = RegisterScaffoldPlan(registry, TestScaffoldIntent(), TestCommandPlan(), originalRoot);
        var tool = new DesktopProjectScaffoldVerifyTool(selectedRoot, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.True(result.IsError);
        Assert.Contains("different workspace", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopProjectScaffoldVerifyTool_ReturnsRepairContextForFailedVerification()
    {
        var root = CreateTempDirectory();
        File.WriteAllText(Path.Combine(root, "test.cmd"), "@echo off\r\necho scaffold failed\r\nexit /b 1\r\n");
        var registry = new ProjectScaffoldPlanRegistry();
        var intent = TestScaffoldIntent();
        var plan = TestCommandPlan();
        var record = RegisterScaffoldPlan(registry, intent, plan, root);
        var tool = new DesktopProjectScaffoldVerifyTool(root, planRegistry: registry);

        var result = await tool.ExecuteAsync(ScaffoldToolInput(record));

        Assert.False(result.IsError, result.ErrorMessage);
        using var document = JsonDocument.Parse(result.Content);
        var rootElement = document.RootElement;
        Assert.False(rootElement.GetProperty("succeeded").GetBoolean());
        Assert.Equal(1, rootElement.GetProperty("exitCode").GetInt32());
        Assert.Contains("scaffold failed", rootElement.GetProperty("combinedOutput").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Tests failed", rootElement.GetProperty("failureAnalysis").GetProperty("title").GetString());
        Assert.Contains("The last verification command failed", rootElement.GetProperty("repairPrompt").GetString(), StringComparison.Ordinal);
        Assert.Contains("Repair failed project scaffold verification", rootElement.GetProperty("repairPlan").GetProperty("goal").GetString(), StringComparison.Ordinal);
    }
}
