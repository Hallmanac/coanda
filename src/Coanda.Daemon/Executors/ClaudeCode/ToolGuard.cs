using System.Text.Json;

namespace Coanda.Daemon.Executors.ClaudeCode;

/// <summary>What the guard answers a call with: its exit code, and the reason when it refuses.</summary>
public sealed record ToolGuardOutcome(int ExitCode, string? Reason)
{
    /// <summary>The exit code with which a pre-tool-use hook lets the call through.</summary>
    public const int AllowCode = 0;

    /// <summary>The exit code with which a pre-tool-use hook denies the call, its standard error being the reason.</summary>
    public const int DenyCode = 2;

    public static ToolGuardOutcome Allowed { get; } = new(AllowCode, null);

    public bool IsAllowed => ExitCode == AllowCode;

    public static ToolGuardOutcome Denied(string reason) => new(DenyCode, reason);
}

/// <summary>
/// The pre-tool-use hook every Claude Code session carries, run as the hidden <c>coa tool-guard</c>
/// subcommand. It reads the call the CLI is about to make from standard input and refuses it when a
/// path the call names is the node home, a Claude Code config directory, or a directory Claude Code
/// binds sessions' inboxes in (<see cref="ToolGuardRules.InboxDirectories"/>), is inside one, or
/// contains one, unless the path is the session's own work directory or inside it, or inside the
/// directory the CLI keeps for this session's own conversation. In a confined session
/// (<see cref="ToolGuardRules.Confined"/>) it also refuses a call to any tool but those in
/// <see cref="ConfinedTools"/>, and a path that is neither in the work directory nor in that
/// conversation's directory. In a session whose agent names skills
/// (<see cref="ToolGuardRules.SkillsRoot"/>), it refuses an Edit or Write whose path is at or inside
/// the session's skills root, judged ahead of the work directory's allowance, so a session cannot
/// rewrite or add to the skills it is told to follow; reading them stays allowed. Anything it cannot
/// read or decide is a refusal.
/// </summary>
/// <remarks>
/// The paths a call names are the file path of a Read, Edit, or Write; the path of a Glob or a Grep
/// and the pattern of a Glob; and every word of a Bash command that, once expanded, is absolute,
/// begins with <c>~</c> or <c>.</c>, or holds a path separator, together with the part after the
/// first <c>=</c> of a word that holds one. A relative word is judged against each directory a
/// <c>cd</c> or <c>pushd</c> earlier in the command may have moved to, and also the one it was in
/// before unless the word's command is joined to the <c>cd</c> by <c>&amp;&amp;</c>, and a
/// <c>cd</c>'s destination is itself a path the call names. A <c>popd</c>, or a <c>pushd</c> that
/// rotates the directory stack, may return the shell to any directory it has been in, so a word after
/// one is judged against all of them. A <c>cd</c>, or zsh's <c>chdir</c>, is recognised behind shell keywords and the
/// wrappers <c>builtin</c>, <c>command</c>, and <c>eval</c>, and every word is judged both as written and with its
/// backslashes removed. <c>$PWD</c> is the directory the
/// shell is in at that point; a call that depends on <c>$OLDPWD</c>, <c>cd -</c>, <c>~-</c>, a
/// <c>~NAME</c> lookup, or zsh's two-directory <c>cd</c>, which nothing the guard receives names, is
/// refused, as is one that may set <c>CDPATH</c> or an option that changes where a <c>cd</c> goes
/// (<see cref="ShellWords.DirectoryRuleChange"/>), or that changes into a directory the
/// <c>CDPATH</c> it inherits may be searched for. A Bash word or a Glob pattern holding braces is judged as each word
/// its brace expansion gives (<see cref="ShellWords.Braces"/>), and one giving too many is refused. A
/// path holding a wildcard is judged by the highest directory it may reach
/// (<see cref="ShellWords.HighestReach"/>); a Bash word, a file tool's path, and a Glob's or a Grep's
/// path is also judged as written, with every component and every link in it resolved, and is refused
/// when either reading refuses. A Bash word is judged as written because the guard does not track
/// quotes, inside which a shell opens a wildcard as the character it is, and because a shell leaves a
/// pattern that matches nothing as written; for the same reason a relative word after a <c>cd</c> into a
/// destination holding a wildcard is judged from where that destination leads as written as well as
/// from its reach. A Glob's pattern alone is judged only by its reach. Files a
/// process the command starts reads on its own are not paths a call names, and stay allowed. The
/// reason never quotes a file's contents: it names the path, the directory it reaches, and nothing else.
/// <para>
/// In every session, confined or not, a file tool's path is judged as the Claude Code CLI opens it,
/// as well as with its variables expanded, and a call either reading refuses is refused. The CLI,
/// as confirmed against version 2.1.329, trims the white space around the path, expands only a
/// leading <c>~</c> or <c>~/</c> to the home directory, takes <c>$NAME</c>, <c>${NAME}</c>, and
/// <c>~NAME</c> as written, and collapses <c>.</c> and <c>..</c> by name before it follows any link.
/// Variable expansion is the reading of a Bash command's words alone; for a file tool's path it is
/// kept only beside the CLI's reading, so no call refused for it before is allowed now.
/// </para>
/// </remarks>
public static class ToolGuard
{
    /// <summary>The Claude Code tools the hook is registered for, as the settings document's matcher lists them.</summary>
    public static IReadOnlyList<string> GuardedTools { get; } = ["Read", "Edit", "Write", "Glob", "Grep", "Bash"];

    /// <summary>The only Claude Code tools a confined session may call, for whose every call the hook is registered.</summary>
    public static IReadOnlyList<string> ConfinedTools { get; } = ["Read", "Glob", "Grep", "Edit", "Write"];

    /// <summary>
    /// Runs the guard as <c>coa</c> does: <paramref name="arguments"/> is the whole argument list,
    /// the subcommand first, and <paramref name="input"/> the call's JSON on standard input.
    /// </summary>
    public static ToolGuardOutcome Run(IReadOnlyList<string> arguments, TextReader input, IReadOnlyDictionary<string, string> environment)
    {
        try
        {
            ToolGuardRules? rules = ToolGuardRules.Parse(arguments, out string? problem);
            if (rules is null)
            {
                return ToolGuardOutcome.Denied($"coa refused this call because the tool guard's arguments are malformed: {problem}.");
            }

            string text = input.ReadToEnd();
            JsonDocument call;
            try
            {
                call = JsonDocument.Parse(text);
            }
            catch (JsonException)
            {
                return ToolGuardOutcome.Denied("coa refused this call because the tool guard could not read it: its input is not JSON.");
            }

            using (call)
            {
                return Decide(rules, call.RootElement, environment);
            }
        }
        catch (Exception failure)
        {
            // The type alone: a message could quote the input, and a Write's input is a file's contents.
            return ToolGuardOutcome.Denied($"coa refused this call because the tool guard failed while deciding it ({failure.GetType().Name}).");
        }
    }

    /// <summary>The decision on one pre-tool-use call, given as the JSON the CLI delivers.</summary>
    public static ToolGuardOutcome Decide(ToolGuardRules rules, JsonElement call, IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(environment);
        if (call.ValueKind != JsonValueKind.Object
            || Text(call, "hook_event_name") != "PreToolUse"
            || Text(call, "tool_name") is not { Length: > 0 } tool
            || !call.TryGetProperty("tool_input", out JsonElement toolInput)
            || toolInput.ValueKind != JsonValueKind.Object)
        {
            return Unreadable("it is not a pre-tool-use call naming a tool and its input");
        }

        if (rules.Confined && !ConfinedTools.Contains(tool, StringComparer.Ordinal))
        {
            return ToolGuardOutcome.Denied($"coa refused this call: this session is confined, and a confined session may call only {string.Join(", ", ConfinedTools)}, not '{tool}'.");
        }

        string work = GuardPath.Resolve(string.Empty, rules.WorkDirectory);
        string cwd = Text(call, "cwd") is { Length: > 0 } reported
            ? GuardPath.Resolve(reported, work)
            : work;
        string home = HomeDirectory(environment);
        IReadOnlyList<string> atCwd = [cwd];
        string pwd = cwd;
        string? unknowable = null;

        IReadOnlyList<Named>? named = tool switch
        {
            "Read" or "Edit" or "Write" => Text(toolInput, "file_path") is { } file
                ? [new(Expanded(file), atCwd, Literal: true)]
                : null,
            "Glob" => Text(toolInput, "pattern") is { } pattern
                ? Glob(pattern, Text(toolInput, "path"))
                : null,
            "Grep" => Text(toolInput, "path") is { } path
                ? [new(Expanded(path), atCwd, Literal: true)]
                : [new(string.Empty, atCwd)],
            "Bash" => Text(toolInput, "command") is { } command
                ? Bash(command)
                : null,
            _ => null,
        };
        if (named is null)
        {
            return Unreadable($"it names the tool '{tool}' without the input the guard reads");
        }

        // A file tool's path is also judged as the CLI itself opens it, which no shell reads first; a
        // Bash command has no such reading, since its shell does expand its words.
        named = [.. named, .. Opened()];

        if (unknowable is not null)
        {
            return ToolGuardOutcome.Denied($"coa refused this call: it depends on {unknowable}, which the tool guard cannot know, so it cannot tell where the call reaches.");
        }

        Boundaries boundaries = new(rules, work, ConversationDirectory(rules, call, cwd), writes: tool is "Edit" or "Write");
        foreach (Named path in named)
        {
            if (boundaries.Refusal(path) is { } reason)
            {
                return ToolGuardOutcome.Denied(reason);
            }
        }

        return ToolGuardOutcome.Allowed;

        string Expanded(string text) => ShellWords.Expand(text, Value, home, UserHome);

        // The CLI trims the white space around a path, expands only a leading ~ or ~/, takes $NAME and
        // ${NAME} as written, and collapses . and .. by name before it opens the path, so a link a .. follows
        // is never followed. The path as written, and a ~ it may leave as written, are judged too.
        IReadOnlyList<string> AsOpened(string text)
        {
            string trimmed = Trimmed(text);
            IReadOnlyList<string> readings = trimmed == "~" || trimmed.StartsWith("~/", StringComparison.Ordinal) || (OperatingSystem.IsWindows() && trimmed.StartsWith("~\\", StringComparison.Ordinal))
                ? [home + trimmed[1..], trimmed]
                : [trimmed];
            return [.. readings.Append(text).Distinct(StringComparer.Ordinal)];
        }

        // JavaScript's trim, which also removes the byte order mark that .NET does not count as white space.
        static string Trimmed(string text)
        {
            int start = 0;
            int end = text.Length;
            while (start < end && IsSpace(text[start]))
            {
                start++;
            }

            while (end > start && IsSpace(text[end - 1]))
            {
                end--;
            }

            return text[start..end];

            static bool IsSpace(char c) => char.IsWhiteSpace(c) || c == '\uFEFF';
        }

        List<Named> Opened()
        {
            switch (tool)
            {
                case "Read" or "Edit" or "Write" when Text(toolInput, "file_path") is { } file:
                    return [.. AsOpened(file).Select(text => new Named(text, atCwd, Collapsed: true, Literal: true))];
                case "Grep":
                    return [.. AsOpened(Text(toolInput, "path") ?? string.Empty).Select(text => new Named(text, atCwd, Collapsed: true, Literal: true))];
                case "Glob" when Text(toolInput, "pattern") is { } pattern:
                    IReadOnlyList<string> patterns = ShellWords.Braces(pattern) is { } words
                        ? [.. words.SelectMany(AsOpened)]
                        : [];
                    List<Named> paths = [.. patterns.Select(text => new Named(text, atCwd, Collapsed: true))];
                    if (Text(toolInput, "path") is { } path)
                    {
                        foreach (string under in AsOpened(path))
                        {
                            paths.Add(new(under, atCwd, Collapsed: true, Literal: true));
                            IReadOnlyList<string> bases = [.. GlobBases(under).Select(reading => GuardPath.Collapsed(reading, cwd))];
                            paths.AddRange(patterns.Select(text => new Named(text, bases, Collapsed: true)));
                        }
                    }

                    return paths;
                default:
                    return [];
            }
        }

        // A shell looks ~NAME up as a user's home or, in zsh, a named directory, neither of which the hook receives.
        string UserHome(string name)
        {
            unknowable ??= $"~{name}, a directory the shell looks up by name";
            return string.Empty;
        }

        // A shell, and the Glob tool, expand a word's braces before anything else, so each word a
        // brace makes is expanded and judged on its own.
        IReadOnlyList<string> ExpandedWords(string text)
        {
            if (ShellWords.Braces(text) is { } words)
            {
                return [.. words.Select(Expanded)];
            }

            unknowable ??= $"a brace expansion of more than {ShellWords.BraceLimit} words";
            return [];
        }

        // The shell sets PWD to the directory it is in, whatever the hook inherited, and its OLDPWD is
        // the directory it was in before, which nothing the hook receives names.
        string Value(string name)
        {
            switch (name)
            {
                case "PWD":
                    return pwd;
                case "OLDPWD":
                    unknowable ??= "$OLDPWD, the shell's previous directory";
                    return string.Empty;
                default:
                    return environment.TryGetValue(name, out string? value)
                        ? value
                        : string.Empty;
            }
        }

        List<Named> Glob(string pattern, string? path)
        {
            IReadOnlyList<string> patterns = ExpandedWords(pattern);
            List<Named> paths = [.. patterns.Select(expanded => new Named(expanded, atCwd))];
            if (path is not null)
            {
                // A relative pattern is matched under the Glob's own path, so it is judged there too.
                string under = Expanded(path);
                paths.Add(new(under, atCwd, Literal: true));
                IReadOnlyList<string> bases = [.. GlobBases(under).Select(reading => GuardPath.Resolve(reading, cwd))];
                paths.AddRange(patterns.Select(expanded => new Named(expanded, bases)));
            }

            return paths;
        }

        // A Glob's path, under which its pattern is matched, read by the highest directory it may reach and as written.
        static IReadOnlyList<string> GlobBases(string under) => Readings(under, literal: true);

        // A relative word is judged against each directory a cd or pushd earlier in the command may
        // have moved the shell to, or the one the call starts in when there is none. A directory change
        // inside a subshell lasts until the subshell ends. Only the commands joined to a cd by && run
        // where it moved the shell and nowhere else; any other command after it may also run where the
        // shell was, because the cd may have failed, been skipped, or run in a pipeline's or a
        // background job's own process.
        List<Named> Bash(string command)
        {
            List<Named> paths = [];
            List<Level> levels = [new(atCwd, [])];

            // Every directory the shell may have been in, which is all a popd may return to.
            List<string> visited = [cwd];

            // A shell that inherits a CDPATH looks a cd's relative directory up in it, which the guard does not follow.
            bool searched = environment.TryGetValue("CDPATH", out string? cdpath) && cdpath.Length > 0;

            // A function or alias the line defines may make a program's name run shell of its own.
            bool definesCommands = ShellWords.DefinesCommands(command);
            foreach (ShellCommand next in ShellWords.Commands(command))
            {
                while (levels.Count > next.Depth + 1)
                {
                    levels.RemoveAt(levels.Count - 1);
                }

                while (levels.Count < next.Depth + 1)
                {
                    levels.Add(new(levels[^1].Bases, []));
                }

                if (next.Before is not ("&&" or "|" or "("))
                {
                    levels[^1] = new(Union(levels[^1].Bases, levels[^1].Unless), []);
                }

                if (ShellWords.DirectoryRuleChange(next, definesCommands) is { } rule)
                {
                    unknowable ??= rule;
                }

                IReadOnlyList<string> at = levels[^1].Bases;
                foreach (string word in next.Words)
                {
                    int equals = word.IndexOf('=', StringComparison.Ordinal);
                    string[] texts = equals >= 0
                        ? [word, word[(equals + 1)..]]
                        : [word];
                    foreach (string text in Unescaped(texts))
                    {
                        foreach (string expanded in ExpandedAt(text, at))
                        {
                            if (ShellWords.IsPathLike(expanded))
                            {
                                // The guard does not track quotes, so a word holding a wildcard may be opened as written.
                                paths.Add(new(expanded, at, Literal: true));
                            }
                        }
                    }
                }

                switch (ShellWords.DirectoryChange(next))
                {
                    case null:
                        break;
                    case { Kind: DirectoryMoveKind.Unknown, Destination: { } reason }:
                        unknowable ??= reason;
                        break;
                    case { Kind: DirectoryMoveKind.To, Destination: "-" }:
                        unknowable ??= "cd -, which returns to the shell's previous directory";
                        break;
                    case { Kind: DirectoryMoveKind.Back }:
                        // A popd, or a pushd that rotates the stack, may return to any directory the shell has been in.
                        levels[^1] = levels[^1] with { Bases = Union(at, visited) };
                        break;
                    case { Kind: DirectoryMoveKind.To, Destination: { } destination }:
                        List<string> moved = [];
                        foreach (string expanded in Unescaped([destination]).SelectMany(text => ExpandedAt(text, at)))
                        {
                            if (searched && ShellWords.IsSearched(expanded))
                            {
                                unknowable ??= $"the CDPATH the shell inherits, which a cd to '{expanded}' searches";
                            }

                            // A destination holding a wildcard may be entered as written, so the shell
                            // may be there as well as anywhere under the highest directory it may reach.
                            paths.Add(new(expanded, at, Literal: true));
                            moved.AddRange(
                                from reading in Readings(expanded, literal: true)
                                from directory in at
                                select GuardPath.Resolve(reading, directory));
                        }

                        visited = [.. Union(visited, moved)];

                        // A cd that starts a list or follows && and is followed by && moves the shell for
                        // the rest of that && chain; the directories it left come back when the chain ends.
                        levels[^1] = next.Before is "" or ";" or "&&" or "(" or "&" && next.After == "&&"
                            ? new(Union(moved, []), Union(levels[^1].Unless, at))
                            : levels[^1] with { Bases = Union(at, moved) };
                        break;
                }
            }

            return paths;
        }

        // The words a shell expands a word to in each directory it may be in, which differ only through $PWD.
        IReadOnlyList<string> ExpandedAt(string text, IReadOnlyList<string> at) =>
            [.. at.SelectMany(directory =>
            {
                pwd = directory;
                return ExpandedWords(text);
            }).Distinct(StringComparer.Ordinal)];

        // A word as written and as a shell reads it with its backslashes removed; the guard does not
        // track quotes, inside which a backslash may stand for itself, so it judges both.
        static IReadOnlyList<string> Unescaped(IReadOnlyList<string> texts) =>
            [.. texts.Concat(texts.Select(ShellWords.Unescape)).Distinct(StringComparer.Ordinal)];

        static IReadOnlyList<string> Union(IReadOnlyList<string> first, IReadOnlyList<string> second) =>
            [.. first.Concat(second).Distinct(GuardPath.Comparer)];
    }

    /// <summary>
    /// The directory the CLI keeps for this session's own conversation, beside its transcript:
    /// <c>&lt;config dir&gt;/projects/&lt;encoded work directory&gt;/&lt;session id&gt;</c>, taken from the
    /// call's <c>transcript_path</c> only when that is <c>&lt;session id&gt;.jsonl</c> directly under a
    /// directory in <c>projects/</c> of the config directory the session runs under. Null otherwise.
    /// </summary>
    private static string? ConversationDirectory(ToolGuardRules rules, JsonElement call, string cwd)
    {
        if (Text(call, "session_id") is not { Length: > 0 } session
            || session is "." or ".."
            || session.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || session.IndexOfAny(['/', '\\']) >= 0
            || Text(call, "transcript_path") is not { Length: > 0 } transcript
            || !string.Equals(Path.GetFileName(transcript), session + ".jsonl", GuardPath.Comparison)
            || Path.GetDirectoryName(Path.Combine(cwd, transcript)) is not { } encoded)
        {
            return null;
        }

        string resolved = GuardPath.Resolve(encoded, cwd);
        string projects = GuardPath.Resolve("projects", GuardPath.Resolve(string.Empty, rules.SessionConfigDirectory));
        return Path.GetDirectoryName(resolved) is { } parent && string.Equals(parent, projects, GuardPath.Comparison)
            ? Path.Combine(resolved, session)
            : null;
    }

    /// <summary>
    /// The directory a shell expands <c>~</c> to: <c>HOME</c>, which Git Bash also reads on Windows,
    /// then <c>USERPROFILE</c> on Windows, then the user's profile directory as .NET finds it.
    /// </summary>
    private static string HomeDirectory(IReadOnlyDictionary<string, string> environment)
    {
        foreach (string name in OperatingSystem.IsWindows() ? new[] { "HOME", "USERPROFILE" } : ["HOME"])
        {
            if (environment.TryGetValue(name, out string? value) && value.Length > 0)
            {
                return value;
            }
        }

        return System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static ToolGuardOutcome Unreadable(string why) =>
        ToolGuardOutcome.Denied($"coa refused this call because the tool guard could not read it: {why}.");

    /// <summary>
    /// A path a call names, expanded but not yet resolved, with the directories it is resolved against
    /// when it is relative. It is judged against each of them.
    /// </summary>
    /// <remarks>
    /// A <see cref="Collapsed"/> path has its <c>.</c> and <c>..</c> collapsed by name before its links
    /// are resolved, as the CLI opens the path of a Read, Edit, Write, Glob, or Grep. A
    /// <see cref="Literal"/> path is one that may be opened as the name it is rather than as a pattern:
    /// the file path of a Read, Edit, or Write, the path of a Grep or a Glob, and a Bash word, which a
    /// shell opens as written when it is quoted or matches nothing. It is judged as written as well as
    /// by the highest directory it may reach (<see cref="Readings(string, bool)"/>).
    /// </remarks>
    private sealed record Named(string Text, IReadOnlyList<string> Bases, bool Collapsed = false, bool Literal = false);

    /// <summary>
    /// The texts a path is resolved as before it is judged. Everything a pattern may match lies under
    /// the highest directory it may reach, so every path is judged there; a <paramref name="literal"/>
    /// path, which may be opened as the name it is, is also judged as
    /// written, so that a component holding <c>*</c>, <c>?</c>, <c>[</c>, or <c>{</c> and everything
    /// after it are resolved, links and all, rather than cut off, and a call either reading refuses
    /// is refused.
    /// </summary>
    private static IReadOnlyList<string> Readings(string text, bool literal)
    {
        IReadOnlyList<string> reach = GuardPath.Readings(ShellWords.HighestReach(text));
        return literal
            ? [.. GuardPath.Readings(text).Concat(reach).Distinct(StringComparer.Ordinal)]
            : reach;
    }

    /// <summary>
    /// Where the shell may be at one subshell depth: <see cref="Bases"/>, the directories the next
    /// command may run in, and <see cref="Unless"/>, the directories it may be back in once the
    /// <c>&amp;&amp;</c> chain a cd began ends.
    /// </summary>
    private sealed record Level(IReadOnlyList<string> Bases, IReadOnlyList<string> Unless);

    /// <summary>The protected and allowed directories, resolved once per call.</summary>
    private sealed class Boundaries(ToolGuardRules rules, string work, string? conversation, bool writes)
    {
        private readonly string home = GuardPath.Resolve(string.Empty, rules.NodeHome);

        // Only a write's paths are judged against it; the root and the paths are resolved the same way.
        private readonly string? skills = writes && rules.SkillsRoot is { } root
            ? GuardPath.Resolve(string.Empty, root)
            : null;
        private readonly IReadOnlyList<string> configs = [.. rules.ProtectedConfigDirectories.Select(d => GuardPath.Resolve(string.Empty, d))];
        private readonly IReadOnlyList<string> inboxes = [.. (rules.InboxDirectories ?? []).Select(d => GuardPath.Resolve(string.Empty, d))];
        private readonly bool confined = rules.Confined;

        public string? Refusal(Named named)
        {
            // Everything a pattern may match lies under the highest directory it may reach, so every path
            // is judged there; a Bash word, a file tool's path, and a Glob's or Grep's path is also judged
            // as written, with every link in it resolved, and either reading refusing refuses it.
            foreach (string reading in Readings(named.Text, named.Literal))
            {
                foreach (string directory in named.Bases)
                {
                    string path = named.Collapsed
                        ? GuardPath.Collapsed(reading, directory)
                        : GuardPath.Resolve(reading, directory);
                    if (Refusal(path) is { } reason)
                    {
                        return reason;
                    }
                }
            }

            return null;
        }

        private string? Refusal(string path)
        {
            // Ahead of the work directory's allowance, since the skills root is inside the work directory.
            if (skills is not null && GuardPath.IsWithin(path, skills))
            {
                return $"coa refused this call: the path '{path}' is in this session's skills root ({skills}), which holds the skills it was given to read and follow, and a session may not change or add to them.";
            }

            if (GuardPath.IsWithin(path, work) || (conversation is not null && GuardPath.IsWithin(path, conversation)))
            {
                return null;
            }

            if (Reaches(path, home))
            {
                return $"coa refused this call: the path '{path}' is in the node home ({home}) or contains it, and a session may reach only its own work directory ({work}) there.";
            }

            if (configs.FirstOrDefault(config => Reaches(path, config)) is { } reached)
            {
                return $"coa refused this call: the path '{path}' is in a Claude Code config directory or file ({reached}) or contains it, and a session may reach only its own conversation's directory there.";
            }

            if (inboxes.FirstOrDefault(inbox => Reaches(path, inbox)) is { } bound)
            {
                return $"coa refused this call: the path '{path}' is in a directory Claude Code binds sessions' inboxes in ({bound}) or contains it, and a session may not reach another session's inbox.";
            }

            return confined
                ? $"coa refused this call: the path '{path}' is outside the work directory ({work}), and a confined session may reach only that directory and its own conversation's directory."
                : null;
        }

        private static bool Reaches(string path, string directory) =>
            GuardPath.IsWithin(path, directory) || GuardPath.IsWithin(directory, path);
    }
}
