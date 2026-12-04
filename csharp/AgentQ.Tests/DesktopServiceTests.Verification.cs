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
    public void ShellVerificationResultDetector_CreatesCardForPassedDotnetTest()
    {
        var content = JsonSerializer.Serialize(new
        {
            exitCode = 0,
            stdout = "Passed!  - Failed:     0, Passed:     2, Skipped:     0, Total:     2",
            stderr = "",
            stdoutTruncated = false,
            stderrTruncated = false,
            timeoutMs = 120000
        });

        var created = ShellVerificationResultDetector.TryCreate(
            "bash",
            new Dictionary<string, object?> { ["command"] = "dotnet test --filter ParserTests" },
            content,
            out var result);

        Assert.True(created);
        Assert.Equal("PASSED", result.Status);
        Assert.Equal("dotnet test", result.Title);
        Assert.Contains("dotnet test", result.Command);
        Assert.Contains("Shell verification passed", result.Summary);
    }

    [Fact]
    public void ShellVerificationResultDetector_CreatesCardForLocalizedPassedDotnetTest()
    {
        var content = JsonSerializer.Serialize(new
        {
            exitCode = 0,
            stdout = "\uD1B5\uACFC!  - \uC2E4\uD328:     0, \uD1B5\uACFC:     2, \uAC74\uB108\uB700:     0, \uC804\uCCB4:     2",
            stderr = "",
            stdoutTruncated = false,
            stderrTruncated = false,
            timeoutMs = 120000
        });

        var created = ShellVerificationResultDetector.TryCreate(
            "bash",
            new Dictionary<string, object?> { ["command"] = "dotnet test --filter ParserTests" },
            content,
            out var result);

        Assert.True(created);
        Assert.Equal("PASSED", result.Status);
        Assert.Equal("dotnet test", result.Title);
    }

    [Fact]
    public void ShellVerificationResultDetector_CreatesCardForLocalizedPassedDotnetBuild()
    {
        var content = JsonSerializer.Serialize(new
        {
            exitCode = 0,
            stdout = "\uBE4C\uB4DC\uD588\uC2B5\uB2C8\uB2E4.\r\n    \uACBD\uACE0 0\uAC1C\r\n    \uC624\uB958 0\uAC1C",
            stderr = "",
            stdoutTruncated = false,
            stderrTruncated = false,
            timeoutMs = 120000
        });

        var created = ShellVerificationResultDetector.TryCreate(
            "bash",
            new Dictionary<string, object?> { ["command"] = "dotnet build .\\Game.csproj --no-restore" },
            content,
            out var result);

        Assert.True(created);
        Assert.Equal("PASSED", result.Status);
        Assert.Equal("dotnet build", result.Title);
        Assert.Contains("dotnet build", result.Command);
    }

    [Fact]
    public void ShellVerificationResultDetector_IgnoresFailedVerificationCommand()
    {
        var content = JsonSerializer.Serialize(new
        {
            exitCode = 1,
            stdout = "Failed!  - Failed:     1, Passed:     1",
            stderr = "",
            stdoutTruncated = false,
            stderrTruncated = false,
            timeoutMs = 120000
        });

        var created = ShellVerificationResultDetector.TryCreate(
            "bash",
            new Dictionary<string, object?> { ["command"] = "dotnet test" },
            content,
            out _);

        Assert.False(created);
    }

    [Fact]
    public void ShellVerificationResultDetector_CreatesCardForPassedViteBuild()
    {
        var content = JsonSerializer.Serialize(new
        {
            exitCode = 0,
            stdout = "vite v8.0.14 building client environment for production...\n\u2713 built in 234ms",
            stderr = "",
            stdoutTruncated = false,
            stderrTruncated = false,
            timeoutMs = 120000
        });

        var created = ShellVerificationResultDetector.TryCreate(
            "bash",
            new Dictionary<string, object?> { ["command"] = "npm run build" },
            content,
            out var result);

        Assert.True(created);
        Assert.Equal("PASSED", result.Status);
        Assert.Equal("frontend build", result.Title);
    }

    [Fact]
    public void ShellVerificationResultDetector_IgnoresNonVerificationCommand()
    {
        var content = JsonSerializer.Serialize(new
        {
            exitCode = 0,
            stdout = "Passed!",
            stderr = "",
            stdoutTruncated = false,
            stderrTruncated = false,
            timeoutMs = 120000
        });

        var created = ShellVerificationResultDetector.TryCreate(
            "bash",
            new Dictionary<string, object?> { ["command"] = "git status --short" },
            content,
            out _);

        Assert.False(created);
    }

    [Fact]
    public void DesktopVerificationSelector_SelectsFrontendBuildForTypeScriptChanges()
    {
        var plans = DesktopVerificationSelector.SelectPlans(
            [
                new FileChangeRecord
                {
                    Path = "C:\\repo\\frontend\\src\\App.tsx",
                    RelativePath = "frontend/src/App.tsx"
                }
            ],
            executedCommands: []);

        var plan = Assert.Single(plans);
        Assert.Equal("Focused verification", plan.Title);
        Assert.Equal("cmd /c cd frontend && npm run build", plan.Command);
        Assert.True(VerificationCommandPolicy.IsAllowed(plan.Command));
    }

    [Fact]
    public void DesktopVerificationSelector_SelectsBackendPytestForPythonChanges()
    {
        var plans = DesktopVerificationSelector.SelectPlans(
            [
                new FileChangeRecord
                {
                    Path = "C:\\repo\\backend\\app\\main.py",
                    RelativePath = "backend/app/main.py"
                }
            ],
            executedCommands: []);

        var plan = Assert.Single(plans);
        Assert.Equal("Focused verification", plan.Title);
        Assert.Equal("cmd /c cd backend && python -m pytest", plan.Command);
        Assert.True(VerificationCommandPolicy.IsAllowed(plan.Command));
    }

    [Fact]
    public void DesktopVerificationSelector_SelectsDockerComposeConfigForComposeChanges()
    {
        var plans = DesktopVerificationSelector.SelectPlans(
            [
                new FileChangeRecord
                {
                    Path = "C:\\repo\\docker-compose.yml",
                    RelativePath = "docker-compose.yml"
                }
            ],
            executedCommands: []);

        var plan = Assert.Single(plans);
        Assert.Equal("docker compose config", plan.Command);
        Assert.True(VerificationCommandPolicy.IsAllowed(plan.Command));
    }

    [Fact]
    public void DesktopVerificationSelector_SelectsFocusedDotnetTestForCSharpTestChanges()
    {
        var plans = DesktopVerificationSelector.SelectPlans(
            [
                new FileChangeRecord
                {
                    Path = "C:\\repo\\csharp\\AgentQ.Tests\\DesktopServiceTests.cs",
                    RelativePath = "csharp/AgentQ.Tests/DesktopServiceTests.cs"
                }
            ],
            executedCommands: []);

        var plan = Assert.Single(plans);
        Assert.Equal("Focused verification", plan.Title);
        Assert.Equal(
            "dotnet test csharp\\AgentQ.Tests\\AgentQ.Tests.csproj --filter FullyQualifiedName~DesktopServiceTests",
            plan.Command);
        Assert.True(VerificationCommandPolicy.IsAllowed(plan.Command));
    }

    [Fact]
    public void VerificationCommandPolicy_BlocksUnsafeDirectoryScopedCommands()
    {
        Assert.False(VerificationCommandPolicy.IsAllowed("cmd /c cd .. && npm run build"));
        Assert.False(VerificationCommandPolicy.IsAllowed("cmd /c cd frontend & del * && npm run build"));
        Assert.False(VerificationCommandPolicy.IsAllowed("dotnet test csharp\\AgentQ.Tests\\AgentQ.Tests.csproj --filter FullyQualifiedName~DesktopServiceTests;Remove-Item"));
    }

    [Fact]
    public void VerificationCommandPolicy_AllowsExplicitAndLegacyWorkspaceScriptCommands()
    {
        Assert.True(VerificationCommandPolicy.IsAllowed("cmd /c .\\build.cmd"));
        Assert.True(VerificationCommandPolicy.IsAllowed("cmd /c .\\test.cmd"));
        Assert.True(VerificationCommandPolicy.IsAllowed("cmd /c build.cmd"));
        Assert.True(VerificationCommandPolicy.IsAllowed("cmd /c test.cmd"));
        Assert.True(VerificationCommandPolicy.IsAllowed("cmd /c cd backend && cmd /c .\\test.cmd"));
        Assert.False(VerificationCommandPolicy.IsAllowed("cmd /c ..\\test.cmd"));
        Assert.False(VerificationCommandPolicy.IsAllowed("cmd /c .\\other.cmd"));
    }

    [Fact]
    public void DesktopVerificationSelector_DefaultsCSharpScriptsToExplicitWorkspacePath()
    {
        var plans = DesktopVerificationSelector.SelectPlans(
            [
                new FileChangeRecord
                {
                    Path = "C:\\repo\\src\\App\\Program.cs",
                    RelativePath = "src/App/Program.cs"
                }
            ],
            executedCommands: []);

        Assert.Contains(plans, plan => plan.Command == "cmd /c .\\build.cmd");
        Assert.Contains(plans, plan => plan.Command == "cmd /c .\\test.cmd");
        Assert.All(plans, plan => Assert.True(VerificationCommandPolicy.IsAllowed(plan.Command)));
    }

    [Fact]
    public async Task WorkspaceAnalysisAndProjectMemory_DetectScriptsWithExplicitWorkspacePath()
    {
        var root = CreateTempDirectory();
        File.WriteAllText(Path.Combine(root, "build.cmd"), "@echo off\r\n");
        File.WriteAllText(Path.Combine(root, "test.cmd"), "@echo off\r\n");

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);
        var memory = await new ProjectMemoryService().LoadOrDiscoverAsync(root, CancellationToken.None);

        Assert.Contains("cmd /c .\\build.cmd", analysis.VerificationCommands);
        Assert.Contains("cmd /c .\\test.cmd", analysis.VerificationCommands);
        Assert.Contains("cmd /c .\\build.cmd", memory.VerificationCommands);
        Assert.Contains("cmd /c .\\test.cmd", memory.VerificationCommands);
        Assert.DoesNotContain("cmd /c test.cmd", memory.VerificationCommands);
    }

    [Fact]
    public void VerificationCommandPolicy_AllowsPlaywrightCommands()
    {
        Assert.True(VerificationCommandPolicy.IsAllowed("npx playwright test"));
        Assert.True(VerificationCommandPolicy.IsAllowed("npm run test:e2e"));
        Assert.True(VerificationCommandPolicy.IsAllowed("cmd /c cd frontend && npm run test:e2e"));
        Assert.True(VerificationCommandPolicy.IsAllowed("cmd /c cd frontend && npx playwright test"));
    }

    [Fact]
    public void PlaywrightVerificationArtifactCollector_FindsReportsAndScreenshots()
    {
        var root = CreateTempDirectory();
        var screenshotDirectory = Path.Combine(root, "frontend", "test-results", "login-chromium");
        Directory.CreateDirectory(screenshotDirectory);
        File.WriteAllBytes(Path.Combine(screenshotDirectory, "failure.png"), [1, 2, 3]);
        Directory.CreateDirectory(Path.Combine(root, "frontend", "playwright-report"));

        var artifacts = new PlaywrightVerificationArtifactCollector().Collect(
            new AgentVerificationPlan
            {
                Title = "E2E",
                Command = "cmd /c cd frontend && npm run test:e2e",
                Reason = "Run Playwright checks."
            },
            new VerificationRunResult
            {
                ExitCode = 1,
                StandardOutput = "Running playwright test"
            },
            root);

        Assert.Contains(artifacts, artifact => artifact.Kind == "playwright-report" &&
                                              artifact.Path == "frontend/playwright-report");
        Assert.Contains(artifacts, artifact => artifact.Kind == "screenshot" &&
                                              artifact.Path == "frontend/test-results/login-chromium/failure.png");
    }

    [Fact]
    public void PlaywrightVerificationArtifactCollector_IgnoresNonPlaywrightRuns()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "test-results"));
        File.WriteAllBytes(Path.Combine(root, "test-results", "failure.png"), [1, 2, 3]);

        var artifacts = new PlaywrightVerificationArtifactCollector().Collect(
            new AgentVerificationPlan
            {
                Title = "Unit tests",
                Command = "npm test",
                Reason = "Run unit tests."
            },
            new VerificationRunResult
            {
                ExitCode = 1,
                StandardOutput = "failed"
            },
            root);

        Assert.Empty(artifacts);
    }

    [Fact]
    public void VerificationArtifactEvidenceBuilder_SummarizesArtifacts()
    {
        var summary = new VerificationArtifactEvidenceBuilder().BuildSummary(
            [
                new VerificationArtifact
                {
                    Kind = "screenshot",
                    Path = "frontend/test-results/login/failure.png",
                    Description = "Playwright screenshot evidence."
                },
                new VerificationArtifact
                {
                    Kind = "playwright-report",
                    Path = "frontend/playwright-report",
                    Description = "Playwright HTML report directory."
                }
            ]);

        Assert.Contains("Artifact screenshot", summary);
        Assert.Contains("frontend/test-results/login/failure.png", summary);
        Assert.Contains("Artifact playwright-report", summary);
    }

    [Fact]
    public void ScreenshotEvidenceQualityChecker_FlagsSmallMissingAndDuplicateScreenshots()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "test-results"));
        File.WriteAllBytes(Path.Combine(root, "test-results", "small.png"), [1, 2, 3]);
        var largeBytes = Enumerable.Range(0, 1024).Select(index => (byte)(index % 255)).ToArray();
        File.WriteAllBytes(Path.Combine(root, "test-results", "a.png"), largeBytes);
        File.WriteAllBytes(Path.Combine(root, "test-results", "b.png"), largeBytes);

        var results = new ScreenshotEvidenceQualityChecker().Check(
            [
                new VerificationArtifact { Kind = "screenshot", Path = "test-results/small.png" },
                new VerificationArtifact { Kind = "screenshot", Path = "test-results/missing.png" },
                new VerificationArtifact { Kind = "screenshot", Path = "test-results/a.png" },
                new VerificationArtifact { Kind = "screenshot", Path = "test-results/b.png" },
                new VerificationArtifact { Kind = "screenshot", Path = "test-results/raw.bmp" }
            ],
            root);

        Assert.Contains(results, result => result.Path == "test-results/small.png" &&
                                           result.Status == ScreenshotEvidenceQualityStatus.TooSmall);
        Assert.Contains(results, result => result.Path == "test-results/missing.png" &&
                                           result.Status == ScreenshotEvidenceQualityStatus.Missing);
        Assert.Contains(results, result => result.Path == "test-results/a.png" &&
                                           result.Status == ScreenshotEvidenceQualityStatus.Valid);
        Assert.Contains(results, result => result.Path == "test-results/b.png" &&
                                           result.Status == ScreenshotEvidenceQualityStatus.Duplicate);
        Assert.Contains(results, result => result.Path == "test-results/raw.bmp" &&
                                           result.Status == ScreenshotEvidenceQualityStatus.UnsupportedExtension);
    }

    [Fact]
    public void VerificationArtifactEvidenceBuilder_IncludesScreenshotQualityEvidence()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "test-results"));
        File.WriteAllBytes(Path.Combine(root, "test-results", "failure.png"), [1, 2, 3]);

        var evidence = new VerificationArtifactEvidenceBuilder().BuildEvidence(
            [
                new VerificationArtifact
                {
                    Kind = "screenshot",
                    Path = "test-results/failure.png",
                    Description = "Playwright screenshot evidence."
                }
            ],
            root);

        Assert.Contains(evidence, item => item.Contains("Artifact screenshot", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(evidence, item => item.Contains("Screenshot quality TooSmall", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ScreenshotVisualReviewService_QueuesOnlyValidScreenshots()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "test-results"));
        var largeBytes = Enumerable.Range(0, 1024).Select(index => (byte)(index % 255)).ToArray();
        File.WriteAllBytes(Path.Combine(root, "test-results", "valid.png"), largeBytes);
        File.WriteAllBytes(Path.Combine(root, "test-results", "tiny.png"), [1, 2, 3]);

        var candidates = new ScreenshotVisualReviewService().SelectCandidates(
            [
                new VerificationArtifact { Kind = "screenshot", Path = "test-results/valid.png" },
                new VerificationArtifact { Kind = "screenshot", Path = "test-results/tiny.png" },
                new VerificationArtifact { Kind = "playwright-report", Path = "playwright-report" }
            ],
            root);

        var candidate = Assert.Single(candidates);
        Assert.Equal("test-results/valid.png", candidate.RelativePath);
        Assert.True(Path.IsPathRooted(candidate.FullPath));
        Assert.Contains("reviewed", candidate.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ScreenshotVisualHeuristicEvaluator_FlagsDarkScreensAndPassesVariedScreenshots()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "test-results"));
        var darkPath = Path.Combine(root, "test-results", "dark.png");
        var variedPath = Path.Combine(root, "test-results", "varied.png");
        SaveTestPng(darkPath, 32, 32, (_, _) => (0, 0, 0));
        SaveTestPng(variedPath, 32, 32, (x, y) => ((byte)(x * 7), (byte)(y * 7), (byte)((x + y) * 3)));

        var evaluator = new ScreenshotVisualHeuristicEvaluator();
        var dark = evaluator.Evaluate(new ScreenshotVisualReviewCandidate
        {
            RelativePath = "test-results/dark.png",
            FullPath = darkPath
        });
        var varied = evaluator.Evaluate(new ScreenshotVisualReviewCandidate
        {
            RelativePath = "test-results/varied.png",
            FullPath = variedPath
        });

        Assert.Equal(ScreenshotVisualReviewStatus.Fail, dark.Status);
        Assert.Equal(ScreenshotVisualReviewStatus.Pass, varied.Status);
        Assert.True(varied.BrightnessVariance > dark.BrightnessVariance);
    }

    [Fact]
    public void ScreenshotVisualReviewService_ReturnsHeuristicEvidence()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "test-results"));
        SaveTestPng(Path.Combine(root, "test-results", "valid.png"), 160, 120, (x, y) => ((byte)((x * 17 + y) % 255), (byte)((y * 13 + x) % 255), (byte)((x * y) % 255)));

        var evidence = new ScreenshotVisualReviewService().BuildEvidence(
            [new VerificationArtifact { Kind = "screenshot", Path = "test-results/valid.png" }],
            root);

        Assert.Contains(evidence, item => item.Contains("Screenshot visual review Pass", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(evidence, item => item.Contains("brightness=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void VerificationArtifactEvidenceBuilder_QueuesValidScreenshotVisualReview()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "test-results"));
        SaveTestPng(Path.Combine(root, "test-results", "valid.png"), 160, 120, (x, y) => ((byte)((x * 17 + y) % 255), (byte)((y * 13 + x) % 255), (byte)((x * y) % 255)));

        var evidence = new VerificationArtifactEvidenceBuilder().BuildEvidence(
            [new VerificationArtifact { Kind = "screenshot", Path = "test-results/valid.png" }],
            root);

        Assert.Contains(evidence, item => item.Contains("Screenshot quality Valid", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(evidence, item => item.Contains("Screenshot visual review Pass", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ScreenshotLlmVisionReviewer_SendsScreenshotAndParsesJson()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "test-results"));
        var screenshotPath = Path.Combine(root, "test-results", "valid.png");
        SaveTestPng(screenshotPath, 160, 120, (x, y) => ((byte)((x * 17 + y) % 255), (byte)((y * 13 + x) % 255), (byte)((x * y) % 255)));
        var provider = new CapturingLlmProvider("""{"status":"fail","summary":"Primary button overlaps the header.","findings":["Button text is clipped","Header overlaps content"]}""");

        var result = await new ScreenshotLlmVisionReviewer(provider).ReviewAsync(
            new ScreenshotLlmVisionReviewRequest
            {
                Candidate = new ScreenshotVisualReviewCandidate
                {
                    RelativePath = "test-results/valid.png",
                    FullPath = screenshotPath,
                    Reason = "Review for broken layout."
                },
                HeuristicResult = new ScreenshotVisualReviewResult
                {
                    RelativePath = "test-results/valid.png",
                    Status = ScreenshotVisualReviewStatus.Pass,
                    Message = "Screenshot passed first-pass heuristic review.",
                    AverageBrightness = 0.45,
                    BrightnessVariance = 0.02
                },
                Evidence = ["Playwright failed: button should be visible."],
                VerificationOutput = "1 failed"
            });

        Assert.Equal(ScreenshotLlmVisionReviewStatus.Fail, result.Status);
        Assert.Equal("Primary button overlaps the header.", result.Summary);
        Assert.Contains("Button text is clipped", result.Findings);
        var message = Assert.Single(provider.LastContext!.Messages);
        Assert.Contains(message.Content, content => content.Type == ContentType.Image &&
                                                   content.MediaType == "image/png" &&
                                                   !string.IsNullOrWhiteSpace(content.Base64Data));
        Assert.Contains(message.Content, content => content.Type == ContentType.Text &&
                                                   content.Text!.Contains("Heuristic status: Pass", StringComparison.OrdinalIgnoreCase) &&
                                                   content.Text.Contains("Playwright failed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ScreenshotLlmVisionReviewer_FallsBackForNonJsonResponse()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "test-results"));
        var screenshotPath = Path.Combine(root, "test-results", "valid.png");
        SaveTestPng(screenshotPath, 160, 120, (x, y) => ((byte)((x + y) % 255), (byte)((x * 2) % 255), (byte)((y * 3) % 255)));

        var result = await new ScreenshotLlmVisionReviewer(new CapturingLlmProvider("The page looks mostly okay.")).ReviewAsync(
            new ScreenshotLlmVisionReviewRequest
            {
                Candidate = new ScreenshotVisualReviewCandidate
                {
                    RelativePath = "test-results/valid.png",
                    FullPath = screenshotPath
                }
            });

        Assert.Equal(ScreenshotLlmVisionReviewStatus.Unknown, result.Status);
        Assert.Contains("mostly okay", result.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ScreenshotLlmVisionEvidenceBuilder_SummarizesFindings()
    {
        var evidence = new ScreenshotLlmVisionEvidenceBuilder().BuildEvidence(
            new ScreenshotLlmVisionReviewResult
            {
                RelativePath = "test-results/failure.png",
                Status = ScreenshotLlmVisionReviewStatus.Warning,
                Summary = "The UI may be clipped.",
                Findings = ["Footer text is cut off", "Modal is too narrow"]
            });

        Assert.Contains("Screenshot LLM vision review Warning", evidence, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Footer text is cut off", evidence, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DesktopScreenshotLlmVisionWorkflowService_RunsOnlyWhenEnabled()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "test-results"));
        var screenshotPath = Path.Combine(root, "test-results", "failure.png");
        SaveTestPng(screenshotPath, 160, 120, (x, y) => ((byte)((x * 11 + y) % 255), (byte)((y * 7 + x) % 255), (byte)((x + y) % 255)));
        var provider = new CapturingLlmProvider("""{"status":"warning","summary":"The submit button may be clipped.","findings":["Submit text is partially hidden"]}""");
        var service = new DesktopScreenshotLlmVisionWorkflowService(
            new CapturingLlmProviderFactory(provider),
            new ScreenshotVisualReviewService(),
            new ScreenshotVisualHeuristicEvaluator(),
            new ScreenshotLlmVisionEvidenceBuilder());
        var result = new VerificationRunResult
        {
            ExitCode = 1,
            StandardOutput = "1 failed",
            Artifacts = [new VerificationArtifact { Kind = "screenshot", Path = "test-results/failure.png" }]
        };

        Assert.Empty(await service.BuildEvidenceAsync(result, root, new ProviderConfiguration(), CancellationToken.None));

        var evidence = await service.BuildEvidenceAsync(
            result,
            root,
            new ProviderConfiguration
            {
                Provider = "openai",
                Model = "vision-model",
                DesktopEnableScreenshotLlmVisionReview = true
            },
            CancellationToken.None);

        Assert.Contains(evidence, item => item.Contains("Screenshot LLM vision review Warning", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(evidence, item => item.Contains("Submit text is partially hidden", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(provider.LastContext);
    }

    [Fact]
    public void VerificationResultCard_FailedHighlightsVisualEvidence()
    {
        var card = VerificationResultCard.Failed(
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
                Summary = "The browser test failed.",
                Evidence =
                [
                    "Screenshot LLM vision review Fail: test-results/login.png. Login button overlaps the modal title.",
                    "Assert.True expected button to be visible"
                ]
            },
            "Exit code: 1");

        Assert.True(card.HasVisualEvidence);
        Assert.Contains("Screenshot LLM vision review Fail", card.VisualEvidenceSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Assert.True", card.VisualEvidenceSummary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void VerificationFailureClassifier_IncludesArtifactEvidence()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "frontend", "test-results", "login"));
        File.WriteAllBytes(Path.Combine(root, "frontend", "test-results", "login", "failure.png"), [1, 2, 3]);

        var analysis = new VerificationFailureClassifier().Analyze(
            new AgentVerificationPlan
            {
                Title = "E2E",
                Command = "cmd /c cd frontend && npm run test:e2e",
                Reason = "Run browser checks."
            },
            new VerificationRunResult
            {
                ExitCode = 1,
                StandardOutput = "1 failed",
                Artifacts =
                [
                    new VerificationArtifact
                    {
                        Kind = "screenshot",
                        Path = "frontend/test-results/login/failure.png",
                        Description = "Playwright screenshot evidence."
                    }
                ]
            },
            root);

        Assert.Equal(VerificationFailureKind.TestFailure, analysis.Kind);
        Assert.Contains(analysis.Evidence, evidence => evidence.Contains("frontend/test-results/login/failure.png", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.Evidence, evidence => evidence.Contains("Screenshot quality TooSmall", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AutoFixLoopGuard_StopsAfterThreeIdenticalFailures()
    {
        var guard = new AutoFixLoopGuard();

        var first = guard.RecordFailure(AutoFixLoopGuardState.Empty, "Tests failed|button hidden");
        var second = guard.RecordFailure(first.State, "Tests failed|button hidden");
        var third = guard.RecordFailure(second.State, "Tests failed|button hidden");

        Assert.False(first.ShouldStop);
        Assert.False(second.ShouldStop);
        Assert.True(third.ShouldStop);
        Assert.Equal(3, third.State.RepeatedCount);
        Assert.Contains("repeated 3", third.Message);
    }

    [Fact]
    public void AutoFixLoopGuard_ResetsCountForDifferentFailure()
    {
        var guard = new AutoFixLoopGuard();

        var first = guard.RecordFailure(AutoFixLoopGuardState.Empty, "Tests failed|button hidden");
        var second = guard.RecordFailure(first.State, "Compilation failed|CS1002");

        Assert.False(second.ShouldStop);
        Assert.Equal(1, second.State.RepeatedCount);
        Assert.Equal("Compilation failed|CS1002", second.State.FailureSignature);
    }

    [Fact]
    public void VerificationFailureClassifier_DetectsCompilerErrors()
    {
        var classifier = new VerificationFailureClassifier();
        var analysis = classifier.Analyze(
            new AgentVerificationPlan
            {
                Title = "Build",
                Command = "dotnet build"
            },
            new VerificationRunResult
            {
                ExitCode = 1,
                StandardError = "Program.cs(10,5): error CS1002: ; expected"
            });

        Assert.Equal(VerificationFailureKind.CompileError, analysis.Kind);
        Assert.Equal("Compilation failed", analysis.Title);
        Assert.Contains(analysis.Evidence, line => line.Contains("CS1002", StringComparison.Ordinal));
    }

    [Fact]
    public void VerificationFailureClassifier_DetectsMissingDependency()
    {
        var classifier = new VerificationFailureClassifier();
        var analysis = classifier.Analyze(
            new AgentVerificationPlan
            {
                Title = "Custom verification",
                Command = "my-missing-command"
            },
            new VerificationRunResult
            {
                ExitCode = 1,
                StandardError = "my-missing-command: command not found"
            });

        Assert.Equal(VerificationFailureKind.MissingDependency, analysis.Kind);
        Assert.Contains("Missing command", analysis.Title, StringComparison.OrdinalIgnoreCase);
    }
}
