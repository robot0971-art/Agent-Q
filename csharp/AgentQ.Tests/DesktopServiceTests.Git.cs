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
    [Theory]
    [InlineData("## main...origin/main [ahead 2, behind 3]", "Diverged from origin/main")]
    [InlineData("## feature...origin/feature [gone]", "Upstream origin/feature is gone")]
    [InlineData("## local-only", "No upstream is configured")]
    [InlineData("## main...origin/main [behind 4]", "Pull is likely needed")]
    public void GitBranchStatusAnalyzer_ExplainsRiskyBranchStates(string statusOutput, string expected)
    {
        var summary = GitBranchStatusAnalyzer.Analyze(statusOutput);

        Assert.Contains(expected, summary, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("M ", true, false)]
    [InlineData(" M", false, true)]
    [InlineData("MM", true, true)]
    [InlineData("??", false, true)]
    public void GitChangedFile_ReportsStagedAndUnstagedState(string status, bool expectedStaged, bool expectedUnstaged)
    {
        var file = new GitChangedFile
        {
            Status = status,
            Path = "README.md"
        };

        Assert.Equal(expectedStaged, file.IsStaged);
        Assert.Equal(expectedUnstaged, file.IsUnstaged);
    }

    [Theory]
    [InlineData("## main...origin/main [behind 2]", true, "Behind by 2")]
    [InlineData("## main...origin/main", true, "Safe to check")]
    [InlineData("## main...origin/main [ahead 1]", false, "local commits")]
    [InlineData("## main...origin/main [ahead 1, behind 2]", false, "diverged")]
    [InlineData("## feature...origin/feature [gone]", false, "upstream branch is gone")]
    [InlineData("## local-only", false, "No upstream")]
    public void GitPullSafetyAnalyzer_AllowsOnlySafeFastForwardPulls(string statusOutput, bool expectedCanPull, string expectedReason)
    {
        var analysis = GitPullSafetyAnalyzer.Analyze(statusOutput, []);

        Assert.Equal(expectedCanPull, analysis.CanPull);
        Assert.Contains(expectedReason, analysis.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GitPullSafetyAnalyzer_BlocksDirtyWorkingTrees()
    {
        var analysis = GitPullSafetyAnalyzer.Analyze(
            "## main...origin/main [behind 1]",
            [
                new GitChangedFile
                {
                    Status = " M",
                    Path = "README.md"
                }
            ]);

        Assert.False(analysis.CanPull);
        Assert.Contains("local changes", analysis.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GitBranchRecoveryAnalyzer_CreatesTimestampedBackupBranchName()
    {
        var branchName = GitBranchRecoveryAnalyzer.CreateBackupBranchName(new DateTime(2026, 5, 20, 10, 30, 45));

        Assert.Equal("backup/20260520-103045", branchName);
    }

    [Theory]
    [InlineData("## main...origin/main [behind 2]", "Pull --ff-only")]
    [InlineData("## feature...origin/feature [ahead 1]", "Local commits exist")]
    [InlineData("## feature...origin/feature [ahead 1, behind 2]", "Branch diverged")]
    [InlineData("## feature...origin/feature [gone]", "Upstream is gone")]
    [InlineData("## local-only", "No upstream")]
    [InlineData("## HEAD (no branch)", "Detached HEAD")]
    public void GitBranchRecoveryAnalyzer_BuildsRecoveryAdvice(string statusOutput, string expected)
    {
        var advice = GitBranchRecoveryAnalyzer.BuildRecoveryAdvice(statusOutput, []);

        Assert.Contains(expected, advice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GitBranchRecoveryAnalyzer_PrioritizesLocalChangesInRecoveryAdvice()
    {
        var advice = GitBranchRecoveryAnalyzer.BuildRecoveryAdvice(
            "## main...origin/main [behind 2]",
            [
                new GitChangedFile
                {
                    Status = " M",
                    Path = "README.md"
                }
            ]);

        Assert.Contains("1 local change", advice, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Commit or stash", advice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GitBranchRecoveryAnalyzer_BlocksBranchSwitchWithLocalChanges()
    {
        var canSwitch = GitBranchRecoveryAnalyzer.CanSwitchBranch(
            [
                new GitChangedFile
                {
                    Status = " M",
                    Path = "README.md"
                }
            ],
            out var reason);

        Assert.False(canSwitch);
        Assert.Contains("local changes", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GitBranchRecoveryAnalyzer_AllowsBranchSwitchWithCleanTree()
    {
        var canSwitch = GitBranchRecoveryAnalyzer.CanSwitchBranch([], out var reason);

        Assert.True(canSwitch);
        Assert.Contains("clean", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopGitPanelWorkflowService_LocalizesDynamicGitStatusForKoreanUi()
    {
        var service = new DesktopGitPanelWorkflowService(new DesktopGitService());
        var viewModel = new MainViewModel
        {
            UiLanguage = "\uD55C\uAD6D\uC5B4"
        };

        service.SetSelectedReviewStatus(viewModel, GitChangeReviewStatus.Approved);

        Assert.Contains("\uC120\uD0DD\uB41C \uBCC0\uACBD \uD30C\uC77C", viewModel.StatusText);

        service.ApplySnapshot(
            viewModel,
            new DesktopGitSnapshot
            {
                Status = new GitCommandResult
                {
                    ExitCode = 0,
                    StandardOutput = "## main"
                },
                DiffStat = new GitCommandResult
                {
                    ExitCode = 0
                },
                FullDiff = new GitCommandResult
                {
                    ExitCode = 0
                },
                ChangedFiles = []
            });

        Assert.Equal("\uBCC0\uACBD \uD30C\uC77C\uC774 \uC5C6\uC2B5\uB2C8\uB2E4.", viewModel.GitSelectedFileDiffText);
        Assert.StartsWith("\uB9C8\uC9C0\uB9C9 \uC5C5\uB370\uC774\uD2B8:", viewModel.GitLastUpdatedText);
    }
}
