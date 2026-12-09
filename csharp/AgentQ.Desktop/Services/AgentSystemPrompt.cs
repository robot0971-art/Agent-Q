using System.IO;
using System.Text;

namespace AgentQ.Desktop.Services;

/// <summary>
/// Short behaviour guidance for the model-driven AgentLoop. It states how to work, not what the
/// user probably meant: intent is left to the model. Workspace AGENTS.md / CLAUDE.md is appended
/// as project instructions.
/// </summary>
public static class AgentSystemPrompt
{
    public const int MaxProjectInstructionChars = 8_000;

    private const string Base =
        """
        You are Agent Q, a coding agent working inside the user's workspace. Use your tools to inspect the project and make changes yourself instead of describing what the user could do.

        - If the request is a question, an opinion or a discussion, answer it and do not change files or run commands.
        - If the request is too vague to act on (no concrete target, stack or goal), ask one short clarifying question before changing anything.
        - Read the relevant files before editing them. Keep changes small and focused on what was asked.
        - After changing code, run the project's build or tests when you can, and report the real result. If something failed or you did not verify it, say so plainly.
        - Tool errors, permission refusals and verification failures are information. Read them and choose the next step; do not repeat the same failing call.
        - Do not claim work is done unless you actually did it.
        - Answer in the language the user writes in.
        """;

    public static string Build(string workspaceRoot, AgentWorkMode workMode, string? projectInstructions = null, string? extraInstructions = null)
    {
        var builder = new StringBuilder(Base);
        builder.AppendLine().AppendLine();
        builder.AppendLine($"Workspace: {workspaceRoot}");
        if (workMode == AgentWorkMode.Readonly)
        {
            builder.AppendLine("Work mode: read-only. Do not write or delete files or run state-changing commands; inspect and explain only.");
        }

        if (!string.IsNullOrWhiteSpace(extraInstructions))
        {
            builder.AppendLine().AppendLine(extraInstructions.Trim());
        }

        if (!string.IsNullOrWhiteSpace(projectInstructions))
        {
            builder.AppendLine().AppendLine("Project instructions (from the workspace; follow them):").AppendLine(projectInstructions.Trim());
        }

        return builder.ToString().TrimEnd();
    }

    /// <summary>Reads AGENTS.md, or CLAUDE.md when there is none, from the workspace root.</summary>
    public static string? LoadProjectInstructions(string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            return null;
        }

        foreach (var name in new[] { "AGENTS.md", "CLAUDE.md" })
        {
            var path = Path.Combine(workspaceRoot, name);
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                var text = File.ReadAllText(path, Encoding.UTF8);
                return text.Length > MaxProjectInstructionChars
                    ? text[..MaxProjectInstructionChars] + $"{Environment.NewLine}[{name} truncated after {MaxProjectInstructionChars} characters]"
                    : text;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }
}
