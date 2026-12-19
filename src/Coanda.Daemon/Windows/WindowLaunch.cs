using System.Text;
using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Executors.ClaudeCode;

namespace Coanda.Daemon.Windows;

/// <summary>
/// How a project's window is launched from its stored recipe, the published agent named <see cref="AgentName"/>:
/// one POSIX shell line that starts the node's claude executable as an interactive session with the recipe's
/// model, effort, persona, and tools, bound to the project and the node home. Only the persona file is written;
/// everything else here is pure, so the line can be read and checked apart from any process it would start.
/// </summary>
/// <remarks>
/// The line carries none of the hardening an agent step's headless session gets: no settings document, no
/// permission mode, no setting sources, no credential profile. The window is the operator's own session and
/// runs under their own Claude Code settings and login. It does carry the recipe's tools, mapped as an agent
/// step's are (<see cref="ClaudeCodeInvocation.ToolsOf"/>), so a recipe with no shell tool gives a window with no
/// shell, and since the catalog has no tool for spawning sub-agents, no window gets one.
/// </remarks>
public static class WindowLaunch
{
    /// <summary>The one agent name a project's window recipe is resolved by.</summary>
    public const string AgentName = "window";

    /// <summary>The refusal for a project that resolves no published agent named <see cref="AgentName"/>.</summary>
    public static string NoRecipe(string project) =>
        $"No published agent named '{AgentName}' governs project '{project}', so there is no recipe to launch its window from; "
        + $"one comes to govern it when an agent named '{AgentName}' is published for it (coa definition draft agent, then coa definition publish) "
        + "or when a module that ships one is switched on for it.";

    /// <summary>
    /// The claude executable the line starts: the one the node's Claude Code executor runs, which is the node
    /// configuration's <c>claudeExecutable</c> as the daemon resolved it at its start, or
    /// <see cref="ClaudeCodeExecutor.DefaultExecutable"/> when the node runs another executor.
    /// </summary>
    public static string ExecutableOf(IAgentExecutor executor) =>
        executor is ClaudeCodeExecutor claude
            ? claude.Executable
            : ClaudeCodeExecutor.DefaultExecutable;

    /// <summary>
    /// Refuses a recipe the line cannot start: one whose vendor is not <see cref="ClaudeCodeInvocation.Vendor"/>,
    /// whose model or effort is not a plain token, or which declares itself confined, since the guard that makes
    /// confinement hold is installed only for an agent step's headless session.
    /// </summary>
    public static void Require(AgentDefinition agent, int version)
    {
        ArgumentNullException.ThrowIfNull(agent);
        string recipe = $"Agent '{agent.Name}' version {version}";
        if (!string.Equals(agent.Model.Vendor, ClaudeCodeInvocation.Vendor, StringComparison.Ordinal))
        {
            throw new DomainException(
                $"{recipe} names the vendor '{agent.Model.Vendor}', and a window is launched only from a recipe of the vendor '{ClaudeCodeInvocation.Vendor}', so no launch line was printed.");
        }

        if (agent.Confined)
        {
            throw new DomainException(
                $"{recipe} declares itself confined, and the guard that makes confinement hold is installed only for an agent step's headless session, never for a window, so no launch line was printed.");
        }

        try
        {
            ClaudeCodeInvocation.Require(agent);
        }
        catch (InvalidOperationException refused)
        {
            throw new DomainException(refused.Message.Replace("so no process was started", "so no launch line was printed", StringComparison.Ordinal));
        }
    }

    /// <summary>The persona file's content: exactly what an agent step's session is given for the same persona with no skills.</summary>
    public static string Persona(AgentDefinition agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return ClaudeCodeInvocation.Persona(agent.Persona, []);
    }

    /// <summary>
    /// Writes the recipe's persona (<see cref="Persona"/>) owner-only to <paramref name="project"/>'s window persona
    /// file (<see cref="NodeHome.WindowPersonaPath"/>), replacing whatever was there, and returns its path. A file
    /// or link left at the path is removed rather than written through.
    /// </summary>
    public static string WritePersona(NodeHome home, string project, AgentDefinition agent)
    {
        ArgumentNullException.ThrowIfNull(home);
        string path = home.WindowPersonaPath(project);
        OwnerOnly.EnsurePrivateDirectory(home.WindowsPath);
        OwnerOnly.EnsurePrivateDirectory(Path.GetDirectoryName(path) ?? home.WindowsPath);
        File.Delete(path);
        using FileStream stream = OwnerOnly.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(Persona(agent));
        return path;
    }

    /// <summary>
    /// The variables the line clears before it starts the window: <see cref="SessionAccess.TokenVariable"/> and
    /// <see cref="SessionAccess.HomeVariable"/>, so <c>coa</c> inside the window never presents a session token the
    /// shell it was run in carried; <see cref="ClaudeCodeInvocation.EnvironmentFileVariable"/>, so the window's claude
    /// does not source an agent step's script that removes the inbox variables it exports for itself;
    /// <see cref="ClaudeCodeInvocation.EnclosingSessionVariables"/>, so the window is not taken for a child of the
    /// session it was launched from; and <see cref="ClaudeCodeInvocation.HookSkippingVariables"/>, since they are state an
    /// enclosing session set through a flag (<c>--safe-mode</c>, <c>--bare</c>), not a setting the operator keeps, and a
    /// window started with them would skip the operator's own hooks. <see cref="ClaudeCodeInvocation.ConfigDirectoryVariable"/>
    /// is left alone, since an operator may set it on purpose to choose the login and settings their own sessions run
    /// under, and so are <see cref="ClaudeCodeInvocation.CredentialVariables"/>, since the window runs under the
    /// operator's own login.
    /// </summary>
    public static IReadOnlyList<string> ClearedVariables { get; } =
    [
        SessionAccess.TokenVariable,
        SessionAccess.HomeVariable,
        ClaudeCodeInvocation.EnvironmentFileVariable,
        .. ClaudeCodeInvocation.EnclosingSessionVariables,
        .. ClaudeCodeInvocation.HookSkippingVariables,
    ];

    /// <summary>
    /// The one shell line that starts the window: in a subshell, every one of <see cref="ClearedVariables"/> cleared,
    /// then <see cref="SessionAccess.ProjectVariable"/> set to
    /// <paramref name="project"/> and <see cref="NodeHome.EnvironmentVariable"/> to <paramref name="home"/>, then
    /// <paramref name="executable"/> as an interactive session (not print mode) with the persona file appended to its
    /// system prompt, the recipe's model and effort, and its tools. The subshell leaves the shell the line is run in
    /// with those variables as they were. Every path and value is quoted for a POSIX shell (<see cref="Quoted"/>).
    /// </summary>
    public static string Line(string executable, AgentDefinition agent, string personaPath, string home, string project)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentException.ThrowIfNullOrWhiteSpace(personaPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        ArgumentException.ThrowIfNullOrWhiteSpace(project);
        string[] words =
        [
            "(", "unset", .. ClearedVariables.SkipLast(1), $"{ClearedVariables[^1]};",
            $"{SessionAccess.ProjectVariable}={Quoted(project)}",
            $"{NodeHome.EnvironmentVariable}={Quoted(home)}",
            Quoted(executable),
            "--append-system-prompt-file", Quoted(personaPath),
            "--model", Quoted(agent.Model.Model),
            "--effort", Quoted(agent.Model.Effort),
            "--tools", Quoted(string.Join(',', ClaudeCodeInvocation.ToolsOf(agent))),
            ")",
        ];
        return string.Join(' ', words);
    }

    /// <summary>
    /// <paramref name="value"/> as one word of a POSIX shell: inside single quotes, which keep every character as it
    /// is, with each single quote it holds closed, escaped, and reopened.
    /// </summary>
    public static string Quoted(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return "'" + value.Replace("'", @"'\''", StringComparison.Ordinal) + "'";
    }

    /// <summary>
    /// Whose recipe the line carries: the agent's version and content hash and the scope it resolved from, the
    /// project, the owner, or a module, naming the module.
    /// </summary>
    public static string Provenance(string project, int version, string hash, DefinitionScope scope, string? module)
    {
        string from = scope switch
        {
            DefinitionScope.Project => "the project's own scope",
            DefinitionScope.Owner => "the owner's scope",
            DefinitionScope.Module => $"the module '{module}'",
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "The scope is not one a definition resolves from."),
        };
        return $"Launching the window of project '{project}' from agent '{AgentName}' version {version}, content hash {hash}, resolved from {from}.";
    }

    /// <summary>The sentence saying the window is not given the skills its recipe names.</summary>
    public static string SkillsNotGiven(IReadOnlyList<string> skills)
    {
        ArgumentNullException.ThrowIfNull(skills);
        return $"The recipe names the skills {string.Join(", ", skills.Select(skill => $"'{skill}'"))}, and the window is not given them.";
    }
}
