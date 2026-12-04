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
    public async Task FileMutationSnapshotService_SavesSnapshotUnderWorkspace()
    {
        var root = CreateTempDirectory();
        var service = new FileMutationSnapshotService();

        var path = await service.SaveAsync(
            new FileMutationSnapshot
            {
                WorkspaceRoot = root,
                Path = Path.Combine(root, "src", "app.cs"),
                RelativePath = "src/app.cs",
                ExistedBefore = true,
                ExistsAfter = true,
                Before = "old",
                After = "new"
            },
            CancellationToken.None);

        Assert.True(File.Exists(path));
        Assert.StartsWith(Path.Combine(root, ".agentq", "snapshots"), path, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"Before\": \"old\"", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task DesktopFileChangeReviewService_RevertDeletesNewFile()
    {
        var root = CreateTempDirectory();
        var file = Path.Combine(root, "new-file.txt");
        await File.WriteAllTextAsync(file, "created");
        var viewModel = new MainViewModel { WorkspaceRoot = root };
        var change = new FileChangeRecord
        {
            Path = file,
            RelativePath = "new-file.txt",
            Before = string.Empty,
            After = "created",
            ExistedBefore = false
        };

        await new DesktopFileChangeReviewService().RevertAsync(viewModel, change, CancellationToken.None);

        Assert.False(File.Exists(file));
        Assert.Equal(FileChangeReviewStatus.Reverted, change.ReviewStatus);
    }

    [Fact]
    public void FileChangeRecord_ExposesAfterTextForSidePreview()
    {
        var change = new FileChangeRecord
        {
            Path = @"C:\repo\src\App.cs",
            RelativePath = "src/App.cs",
            Before = "old",
            After = "new code"
        };

        Assert.Equal("new code", change.SourcePreviewText);
    }

    [Fact]
    public void FileChangeReviewPanel_ExposesDiffAndFilePreviewTabs()
    {
        var xaml = System.IO.File.ReadAllText(FindRepoFile("csharp", "AgentQ.Desktop", "Views", "FileChangeReviewPanel.xaml"));

        Assert.Contains("Header=\"Diff\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Header=\"File\"", xaml, StringComparison.Ordinal);
        Assert.Contains("SelectedFileChange.SourcePreviewText", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void FileChangeReviewPanel_ExposesSourceBrowser()
    {
        var xaml = System.IO.File.ReadAllText(FindRepoFile("csharp", "AgentQ.Desktop", "Views", "FileChangeReviewPanel.xaml"));
        var codeBehind = System.IO.File.ReadAllText(FindRepoFile("csharp", "AgentQ.Desktop", "Views", "FileChangeReviewPanel.xaml.cs"));

        Assert.Contains("FileChangesList_OnSelectionChanged", xaml, StringComparison.Ordinal);
        Assert.Contains("Header=\"Browse\"", xaml, StringComparison.Ordinal);
        Assert.Contains("<TreeView", xaml, StringComparison.Ordinal);
        Assert.Contains("HierarchicalDataTemplate", xaml, StringComparison.Ordinal);
        Assert.Contains("SourceFilesTree_OnSelectedItemChanged", xaml, StringComparison.Ordinal);
        Assert.Contains("SourceFileFilter", xaml, StringComparison.Ordinal);
        Assert.Contains("SourceFiles", xaml, StringComparison.Ordinal);
        Assert.Contains("TreeDisplayName", xaml, StringComparison.Ordinal);
        Assert.Contains("DetailText", xaml, StringComparison.Ordinal);
        Assert.Contains("SourceFilePreviewText", xaml, StringComparison.Ordinal);
        Assert.Contains("RefreshSourceFilesRequested", codeBehind, StringComparison.Ordinal);
        Assert.Contains("SelectedSourceFileChanged", codeBehind, StringComparison.Ordinal);
        Assert.Contains("SelectedFileChangeChanged", codeBehind, StringComparison.Ordinal);
    }

    [Fact]
    public void CodePreviewWindow_UsesRichTextBoxForHighlightedPreview()
    {
        var xaml = System.IO.File.ReadAllText(FindRepoFile("csharp", "AgentQ.Desktop", "Views", "CodePreviewWindow.xaml"));
        var mainWindow = System.IO.File.ReadAllText(FindRepoFile("csharp", "AgentQ.Desktop", "MainWindow.xaml.cs"));

        Assert.Contains("<RichTextBox", xaml, StringComparison.Ordinal);
        Assert.Contains("ShowSelectedFileChangePreview", mainWindow, StringComparison.Ordinal);
        Assert.Contains("OpenSelectedSourceFileAsync", mainWindow, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopCodeHighlighter_ColorsCSharpTokens()
    {
        var document = DesktopCodeHighlighter.CreateDocument("public class Slime { // note");
        var paragraph = Assert.IsType<System.Windows.Documents.Paragraph>(Assert.Single(document.Blocks));
        var text = new System.Windows.Documents.TextRange(document.ContentStart, document.ContentEnd).Text;

        Assert.Equal(5000, document.PageWidth);
        Assert.Equal(5000, document.ColumnWidth);
        Assert.Contains("public class Slime", text, StringComparison.Ordinal);
        Assert.Contains(paragraph.Inlines.OfType<System.Windows.Documents.Run>(), run =>
            run.Text == "public" && run.Foreground.ToString().Contains("569CD6", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(paragraph.Inlines.OfType<System.Windows.Documents.Run>(), run =>
            run.Text == "Slime" && run.Foreground.ToString().Contains("4EC9B0", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DesktopSourceBrowserService_LoadsAndOpensWorkspaceFiles()
    {
        var root = CreateTempDirectory();
        var sourceDirectory = Path.Combine(root, "src");
        Directory.CreateDirectory(sourceDirectory);
        await File.WriteAllTextAsync(Path.Combine(sourceDirectory, "App.cs"), "class App {}");
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        await File.WriteAllTextAsync(Path.Combine(root, "bin", "Ignored.cs"), "ignored");
        var viewModel = new MainViewModel
        {
            WorkspaceRoot = root,
            SourceFileFilter = "App"
        };
        var service = new DesktopSourceBrowserService();

        service.Refresh(viewModel);
        var sourceDirectoryEntry = Assert.Single(viewModel.SourceFiles, file => file.IsDirectory && file.RelativePath == "src/");
        viewModel.SelectedSourceFile = Assert.Single(sourceDirectoryEntry.Children);
        await service.OpenSelectedAsync(viewModel);

        Assert.Equal("src/App.cs", viewModel.SelectedSourceFile.RelativePath);
        Assert.Equal("  \u2022 App.cs", viewModel.SelectedSourceFile.TreeDisplayName);
        Assert.Equal("class App {}", viewModel.SourceFilePreviewText);
    }
}
