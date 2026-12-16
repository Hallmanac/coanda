using Coanda.Sdk.Commands;

namespace Coanda.Sdk.Repositories;

/// <summary>
/// Builds and runs the git commands the worktree system step and a worktree's removal run, through the
/// command runner. Every one runs with <c>GIT_TERMINAL_PROMPT=0</c> and with ssh in batch mode, so
/// none waits on a prompt for credentials; the runner closes its standard input besides. Every one
/// is also ended once it has run for <see cref="Limit"/>, so a fetch from a remote that stops
/// answering cannot hold the step, or the clone's turn at git, without end.
/// <para>
/// Every one also reads commits with replacement objects and grafts turned off, and without the
/// commit-graph, whatever replace refs, graft file, or commit-graph file the repository holds or its
/// configuration says. A replace ref makes git show one commit's content under another commit's id, a
/// graft line in the repository's <c>info/grafts</c> gives a commit other parents under its own id, and a
/// commit-graph file (<c>objects/info/commit-graph</c>, or a chain under <c>objects/info/commit-graphs</c>,
/// in the repository's object directory or an alternate's) gives git a commit's parents without its
/// checking them against the commit. All three can live in the bare clone every flow run of a repo shares, so
/// one planted from a work path would otherwise change what a later merge base, diff, log, checkout, or
/// ancestry check reads of a commit while its id stays the same. Replacement is turned off in two ways:
/// <c>GIT_NO_REPLACE_OBJECTS=1</c>, and <c>core.useReplaceRefs=false</c> given through
/// <c>GIT_CONFIG_COUNT</c>, which outranks every configuration file, so a release that reads a
/// repository's own <c>core.useReplaceRefs</c> after the variable still keeps replacement off. Grafts
/// are turned off by <c>GIT_GRAFT_FILE</c>, which points git at the null device in place of the
/// repository's own graft file, with <c>advice.graftFileDeprecated=false</c> so git does not print its
/// deprecation hint for reading it. The commit-graph is turned off by <c>core.commitGraph=false</c>, given
/// through <c>GIT_CONFIG_COUNT</c> as well, so git takes no commit's parents from a commit-graph file; a
/// command that would write a commit-graph then warns that it writes none and still succeeds.
/// <c>gc.writeCommitGraph=false</c> keeps a gc from trying to write one, so it leaves no such warning on its
/// standard error, which an automatic gc that detaches writes into the repository's <c>gc.log</c>, where it
/// makes every later automatic gc skip its work for a day. <c>fetch.writeCommitGraph=false</c> does the same
/// for a fetch, which a configuration file may otherwise ask to write one.
/// <c>GIT_TEST_COMMIT_GRAPH=0</c> is set because git reads a commit-graph despite <c>core.commitGraph=false</c>
/// when the daemon's own environment holds <c>GIT_TEST_COMMIT_GRAPH=1</c>, and a command's value is written
/// over the process's own.
/// </para>
/// <para>
/// Because every command is given <c>GIT_CONFIG_COUNT</c>, and a command's variables are written over the
/// process's own, no setting the daemon's own process environment gives git through
/// <c>GIT_CONFIG_COUNT</c> reaches a git command the daemon or a module runs. A setting an operator needs
/// those commands to have, such as a proxy, belongs in a git configuration file, which every command still
/// reads. A call site that substitutes its own variables builds them from <see cref="Environment"/> and
/// continues its <c>GIT_CONFIG_COUNT</c> rather than starting it again.
/// </para>
/// </summary>
public sealed class Git(ICommandRunner runner)
{
    /// <summary>The name the node's clone gives the project's remote.</summary>
    public const string Remote = "origin";

    /// <summary>How many lines of a failing command's error output a failure quotes.</summary>
    public const int QuotedLines = 20;

    /// <summary>How long one git command may run before it is ended and fails.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(30);

    /// <summary>
    /// The settings Coanda gives every git command through <c>GIT_CONFIG_COUNT</c>, from index 0, so
    /// <c>core.useReplaceRefs</c> is <c>GIT_CONFIG_KEY_0</c>.
    /// </summary>
    /// <remarks>Declared before <see cref="Environment"/>, whose initializer reads it.</remarks>
    internal static readonly IReadOnlyList<(string Key, string Value)> Settings =
    [
        ("core.useReplaceRefs", "false"),
        ("advice.graftFileDeprecated", "false"),
        ("core.commitGraph", "false"),
        ("gc.writeCommitGraph", "false"),
        ("fetch.writeCommitGraph", "false"),
    ];

    /// <summary>
    /// The variables every git command is given. <c>GIT_SSH_COMMAND</c> takes precedence over
    /// <c>core.sshCommand</c> and <c>GIT_SSH</c>, so it overrides any of those the operator set;
    /// ssh's own configuration still applies. <c>LC_ALL=C</c> keeps git's output untranslated, so
    /// what the daemon reads from it, such as a worktree's <c>initializing</c> lock reason, reads the
    /// same under any locale. <c>GIT_NO_REPLACE_OBJECTS</c>, <c>GIT_GRAFT_FILE</c>,
    /// <c>GIT_TEST_COMMIT_GRAPH</c>, and <see cref="Settings"/> turn replacement objects, grafts, and the
    /// commit-graph off, as the class's summary says.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Environment = EnvironmentVariables();

    private static Dictionary<string, string> EnvironmentVariables()
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes",
            ["LC_ALL"] = "C",
            ["GIT_NO_REPLACE_OBJECTS"] = "1",
            ["GIT_GRAFT_FILE"] = "/dev/null",
            ["GIT_TEST_COMMIT_GRAPH"] = "0",
        };

        for (int i = 0; i < Settings.Count; i++)
        {
            variables[$"GIT_CONFIG_KEY_{i}"] = Settings[i].Key;
            variables[$"GIT_CONFIG_VALUE_{i}"] = Settings[i].Value;
        }

        variables["GIT_CONFIG_COUNT"] = Settings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return variables;
    }

    /// <summary>A git command against the repository at <paramref name="gitDirectory"/>, run from its parent directory.</summary>
    public static CommandLine Against(string gitDirectory, params string[] arguments) =>
        new("git", [$"--git-dir={gitDirectory}", .. arguments], System.IO.Path.GetDirectoryName(gitDirectory) ?? gitDirectory, Environment) { Limit = Limit };

    /// <summary>A git command run in <paramref name="workingDirectory"/>, finding its repository from there.</summary>
    public static CommandLine In(string workingDirectory, params string[] arguments) =>
        new("git", arguments, workingDirectory, Environment) { Limit = Limit };

    /// <summary>
    /// Runs the command and returns its standard output; a nonzero exit, or output longer than the
    /// runner keeps, so that what is returned would be only its end, throws <see cref="GitCommandException"/>.
    /// </summary>
    public async Task<string> RunAsync(CommandLine command, CancellationToken cancellationToken)
    {
        CommandResult result = await runner.RunAsync(command, cancellationToken);
        return result is { Succeeded: true, Truncated: false }
            ? result.StandardOutput
            : throw new GitCommandException(command, result);
    }

    /// <summary>Runs the command and returns how it ended, whatever its exit code.</summary>
    public Task<CommandResult> TryRunAsync(CommandLine command, CancellationToken cancellationToken) =>
        runner.RunAsync(command, cancellationToken);
}

/// <summary>
/// A git command exited nonzero, or wrote more output than the runner keeps. Its message names the
/// command and, for a nonzero exit, quotes at most the last
/// <see cref="Git.QuotedLines"/> lines of its error output, with the user information of any URL
/// removed, because it becomes a pause reason stored on the flow run.
/// </summary>
public sealed class GitCommandException(CommandLine command, CommandResult result)
    : Exception(Describe(command, result))
{
    private static string Describe(CommandLine command, CommandResult result)
    {
        if (result.Succeeded)
        {
            return OutputText.Redact($"{command.Display} wrote more output than the daemon keeps of a command, so what it wrote cannot be read in full.");
        }

        IReadOnlyList<string> lines = OutputText.LastLines(result.StandardError, Git.QuotedLines);
        string quoted = lines.Count == 0
            ? "it wrote no error output."
            : $"its error output ends:\n{string.Join('\n', lines)}";
        string ended = result.TimedOut && command.Limit is { } limit
            ? $"was still running after {Durations.Describe(limit)} and was ended"
            : $"exited with code {result.ExitCode}";
        return OutputText.Redact($"{command.Display} {ended}; {quoted}");
    }
}
