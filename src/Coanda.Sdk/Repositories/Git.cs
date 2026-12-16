using Coanda.Sdk.Commands;

namespace Coanda.Sdk.Repositories;

/// <summary>
/// Builds and runs the git commands the worktree system step and a worktree's removal run, through the
/// command runner. Every one runs with <c>GIT_TERMINAL_PROMPT=0</c> and with ssh in batch mode, so
/// none waits on a prompt for credentials; the runner closes its standard input besides. Every one
/// is also ended once it has run for <see cref="Limit"/>, so a fetch from a remote that stops
/// answering cannot hold the step, or the clone's turn at git, without end.
/// <para>
/// Every one also reads commits with replacement objects and grafts turned off, whatever replace refs or
/// graft file the repository holds or its configuration says. A replace ref makes git show one commit's
/// content under another commit's id, and a graft line in the repository's <c>info/grafts</c> gives a
/// commit other parents under its own id. Both live in the bare clone every flow run of a repo shares, so
/// one planted from a work path would otherwise change what a later merge base, diff, log, or checkout
/// reads of a commit while its id stays the same. Replacement is turned off in two ways:
/// <c>GIT_NO_REPLACE_OBJECTS=1</c>, and <c>core.useReplaceRefs=false</c> given through
/// <c>GIT_CONFIG_COUNT</c>, which outranks every configuration file, so a release that reads a
/// repository's own <c>core.useReplaceRefs</c> after the variable still keeps replacement off. Grafts
/// are turned off by <c>GIT_GRAFT_FILE</c>, which points git at the null device in place of the
/// repository's own graft file, with <c>advice.graftFileDeprecated=false</c> so git does not print its
/// deprecation hint for reading it.
/// </para>
/// <para>
/// A command's variables are written over the process's own, so the settings the daemon's own process
/// environment gives git through <c>GIT_CONFIG_COUNT</c> are copied into <see cref="Environment"/> first,
/// in their order, and Coanda's own settings follow them, so an operator's settings still reach every git
/// command and Coanda's win over any of the same key. A call site that substitutes its own variables
/// builds them from <see cref="Environment"/> and continues its <c>GIT_CONFIG_COUNT</c> rather than
/// starting it again.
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
    /// The settings Coanda gives every git command through <c>GIT_CONFIG_COUNT</c>, after any the
    /// daemon's own process environment gives.
    /// </summary>
    /// <remarks>Declared before <see cref="Environment"/>, whose initializer reads it.</remarks>
    internal static readonly IReadOnlyList<(string Key, string Value)> Settings =
    [
        ("core.useReplaceRefs", "false"),
        ("advice.graftFileDeprecated", "false"),
    ];

    /// <summary>
    /// The variables every git command is given. <c>GIT_SSH_COMMAND</c> takes precedence over
    /// <c>core.sshCommand</c> and <c>GIT_SSH</c>, so it overrides any of those the operator set;
    /// ssh's own configuration still applies. <c>LC_ALL=C</c> keeps git's output untranslated, so
    /// what the daemon reads from it, such as a worktree's <c>initializing</c> lock reason, reads the
    /// same under any locale. <c>GIT_NO_REPLACE_OBJECTS</c>, <c>GIT_GRAFT_FILE</c>, and the settings
    /// after the operator's own turn replacement objects and grafts off, as the class's summary says.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Environment = EnvironmentFrom(System.Environment.GetEnvironmentVariable);

    /// <summary>
    /// The variables every git command is given, when <paramref name="processVariable"/> reads the
    /// daemon's own process environment: the settings that environment gives git through
    /// <c>GIT_CONFIG_COUNT</c>, in their order, then <see cref="Settings"/>. A count that is not a
    /// whole number, or that names a key or value the environment lacks, carries none of the process's settings,
    /// since git itself refuses to run with such a count.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> EnvironmentFrom(Func<string, string?> processVariable)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes",
            ["LC_ALL"] = "C",
            ["GIT_NO_REPLACE_OBJECTS"] = "1",
            ["GIT_GRAFT_FILE"] = "/dev/null",
        };

        List<(string Key, string Value)> settings = [.. ProcessSettings(processVariable), .. Settings];
        for (int i = 0; i < settings.Count; i++)
        {
            variables[$"GIT_CONFIG_KEY_{i}"] = settings[i].Key;
            variables[$"GIT_CONFIG_VALUE_{i}"] = settings[i].Value;
        }

        variables["GIT_CONFIG_COUNT"] = settings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return variables;
    }

    /// <summary>The settings <paramref name="processVariable"/>'s <c>GIT_CONFIG_COUNT</c> gives git, in order, or none when it gives none git would accept.</summary>
    private static IReadOnlyList<(string Key, string Value)> ProcessSettings(Func<string, string?> processVariable)
    {
        if (!int.TryParse(processVariable("GIT_CONFIG_COUNT"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int count))
        {
            return [];
        }

        List<(string Key, string Value)> settings = [];
        for (int i = 0; i < count; i++)
        {
            if (processVariable($"GIT_CONFIG_KEY_{i}") is not { Length: > 0 } key
                || processVariable($"GIT_CONFIG_VALUE_{i}") is not { } value)
            {
                return [];
            }

            settings.Add((key, value));
        }

        return settings;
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
