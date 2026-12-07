using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.FlowRuns;

namespace Coanda.Daemon.Executors.ClaudeCode;

/// <summary>
/// Runs each agent step as a headless Claude Code session: a <c>claude</c> process in print mode with
/// stream-json output, started in the flow run's work directory, given its prompt on standard input and
/// nothing after it. A resume starts another process on the same session id with the same
/// arguments, working directory, and environment. Every process writes its stream output straight
/// into the session's transcript in the flow run's transcript directory, and its error output into a
/// file of the session's own; nothing a session prints passes through the daemon. Collecting waits
/// for the process to end and reads its result from the transcript. Every process carries the
/// session's tool guard in its settings document, so its tools cannot reach the node home or a
/// Claude Code config directory outside the session's own work and conversation directories.
/// Collecting first reads the transcript every <see cref="SettingsCheckInterval"/> until it shows
/// whether the CLI applied that document (<see cref="SettingsEvidence"/>): a process whose init
/// event came without the evidence, or that ended printing neither, has no answer collected from it,
/// and one still running is stopped there and then.
/// </summary>
/// <remarks>
/// Each process carries a spend cap, <c>--max-budget-usd</c>: the spawn's cost ceiling for the
/// spawn, and that ceiling less the cost already collected for the session for a resume, because
/// the CLI does not count an earlier process's spend against a resumed process's cap. The CLI
/// checks its cap between turns, so a single turn can overshoot it. The adapter sets no time limit;
/// the daemon's wall-clock limit is authoritative. Stopping a session kills its process tree; the
/// adapter never kills one when the daemon stops or the executor is dropped. Each process is started
/// detached (<see cref="DetachedProcess"/>), so it outlives the daemon, and each session keeps a
/// record under the node home's <see cref="NodeHome.SessionsPath"/>, rewritten as it changes: what
/// its processes are started with, what its collects have taken, and its latest process's id, start
/// time, and where its output begins in the transcript. A new daemon's executor, holding nothing in
/// memory, finds a session again from its record: one whose process still runs, or exited after
/// printing its result, is held, and one whose process exited without a result is not, and its
/// record is let go. A recorded process id that now names another process means the recorded
/// process has exited, and the process holding the id is never signalled. A stopped session's
/// record is removed and only its id is kept, so a second stop of it still succeeds.
/// Beside the transcript, each session keeps its prompt (<see cref="NodeHome.SessionPromptPathOf"/>): what every one
/// of its processes was given on standard input, appended in the order sent. A collect returns the
/// <see cref="FileHash"/> of both files as they stand once its process has ended, and once the
/// executor has stopped a session or let it go, both are kept gzip-compressed and owner-only at
/// <see cref="NodeHome.KeptPathOf"/>, the uncompressed files removed.
/// The executor sends only to an inbox handle (<see cref="SessionHandle.ForInbox"/>), which names the
/// inbox of a live Claude Code session it did not start, such as a window a person opened, and posts
/// the message there through <see cref="ClaudeInbox"/>. It never collects from, resumes, stops, or
/// reattaches such a session, never lists one, and sends nothing into a session it spawned, whose
/// settings document refuses every message another local session posts into its inbox.
/// </remarks>
public sealed class ClaudeCodeExecutor : IAgentExecutor
{
    /// <summary>The executable started when the node configuration names none: <c>claude</c>, looked up on the PATH.</summary>
    public const string DefaultExecutable = "claude";

    /// <summary>The executor's name in the reasons it gives.</summary>
    private const string Name = ClaudeCodeInvocation.Vendor;

    /// <summary>How much of the process's error output, and of an error result's text, a failure quotes.</summary>
    public const int QuotedLength = 500;

    /// <summary>How often a collect reads the transcript while it waits to see whether the CLI applied the session's settings document.</summary>
    public static readonly TimeSpan SettingsCheckInterval = TimeSpan.FromMilliseconds(50);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions RecordFormat = new(JsonSerializerDefaults.Web);

    private readonly NodeHome home;
    private readonly IReadOnlyDictionary<string, string> environment;
    private readonly string? coaDirectory;
    private readonly string coaExecutable;
    private readonly IReadOnlyList<string> profileDirectories;
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, Session> sessions = [];
    private readonly HashSet<Guid> stopped = [];

    // What the attempts before a retry returned, for each session let go on that retry, until a reattach takes it.
    private readonly Dictionary<Guid, Measurement> lost = [];

    /// <param name="executable">The configured path of the claude executable, or a bare name looked up on the PATH.</param>
    /// <param name="home">The node home, which says where each flow run's transcripts go and where sessions are recorded.</param>
    /// <param name="environment">The environment a session's processes start from, before the adapter removes and sets what it does.</param>
    /// <param name="coaDirectory">
    /// The directory that holds the <c>coa</c> executable, placed first on every session process's
    /// PATH so a session can run <c>coa</c> by name; null leaves the PATH as inherited. The <c>coa</c>
    /// executable in it is also the session's tool guard; when it is null, the guard is the <c>coa</c>
    /// beside this assembly.
    /// </param>
    /// <param name="profiles">
    /// The credential profiles the node's configuration holds, whose config directories every
    /// session's tool guard protects, whichever profile the session itself runs under.
    /// </param>
    public ClaudeCodeExecutor(
        string executable,
        NodeHome home,
        IReadOnlyDictionary<string, string> environment,
        string? coaDirectory = null,
        IReadOnlyList<CredentialProfile>? profiles = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(environment);
        Executable = executable;
        this.home = home;
        this.environment = environment;
        this.coaDirectory = string.IsNullOrWhiteSpace(coaDirectory) ? null : coaDirectory;
        coaExecutable = CoaExecutable(this.coaDirectory ?? AppContext.BaseDirectory);
        profileDirectories = [.. (profiles ?? []).Select(p => p.ConfigDirectory).OfType<string>()];
    }

    public string Executable { get; }

    /// <summary>
    /// The script every session's processes are started with <see cref="ClaudeCodeInvocation.EnvironmentFileVariable"/>
    /// naming, which removes the CLI's inbox variables before each Bash command: in the node home's
    /// sessions directory, which the session's tool guard keeps out of its reach.
    /// </summary>
    public string InboxVariablesScriptPath => Path.Combine(home.SessionsPath, ClaudeCodeInvocation.InboxVariablesScriptName);

    /// <summary>The absolute path of the <c>coa</c> executable in <paramref name="directory"/>, which runs the tool guard.</summary>
    public static string CoaExecutable(string directory) =>
        Path.Combine(Path.GetFullPath(directory), OperatingSystem.IsWindows() ? "coa.exe" : "coa");

    /// <summary>The environment of the daemon's own process, read once, as the base a session's processes start from.</summary>
    public static IReadOnlyDictionary<string, string> CurrentEnvironment()
    {
        var variables = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
        {
            if (entry is { Key: string name, Value: string value })
            {
                variables[name] = value;
            }
        }

        return variables;
    }

    /// <summary>A spawn given no skills.</summary>
    public ValueTask<SessionHandle> SpawnAsync(
        AgentDefinition agent,
        string context,
        string workingDirectory,
        SpawnCaps caps,
        AnswerSchema answerSchema,
        CredentialProfile? credentialProfile,
        SessionAccess? access,
        CancellationToken cancellationToken) =>
        SpawnAsync(agent, context, workingDirectory, caps, answerSchema, credentialProfile, access, [], cancellationToken);

    /// <summary>A spawn whose session files are in <see cref="SessionFolder.Root"/>, the folder of an agent step that is no group's member.</summary>
    public ValueTask<SessionHandle> SpawnAsync(
        AgentDefinition agent,
        string context,
        string workingDirectory,
        SpawnCaps caps,
        AnswerSchema answerSchema,
        CredentialProfile? credentialProfile,
        SessionAccess? access,
        IReadOnlyList<SessionSkill> skills,
        CancellationToken cancellationToken) =>
        SpawnAsync(agent, context, workingDirectory, caps, answerSchema, credentialProfile, access, skills, SessionFolder.Root, cancellationToken);

    /// <summary>
    /// Starts the session's first process. A session given <paramref name="skills"/> has each one's
    /// whole folder written into its skills root before the process starts, its persona file naming
    /// each, and its tool guard refusing an Edit or Write there; a skill that cannot be written starts
    /// no process. The persona file and the skills root are in <paramref name="folder"/>, which the prompt, the
    /// persona, and the arguments of every process of the session name, and which the session's record keeps so a
    /// resume after a daemon restart writes them there again.
    /// </summary>
    public ValueTask<SessionHandle> SpawnAsync(
        AgentDefinition agent,
        string context,
        string workingDirectory,
        SpawnCaps caps,
        AnswerSchema answerSchema,
        CredentialProfile? credentialProfile,
        SessionAccess? access,
        IReadOnlyList<SessionSkill> skills,
        SessionFolder folder,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(caps);
        ArgumentNullException.ThrowIfNull(skills);
        ArgumentNullException.ThrowIfNull(folder);
        cancellationToken.ThrowIfCancellationRequested();
        ClaudeCodeInvocation.Require(agent);
        string prompt = ClaudeCodeInvocation.Prompt(context, answerSchema, folder);
        IReadOnlyDictionary<string, string> processEnvironment = ClaudeCodeInvocation.Environment(environment, credentialProfile, access, coaDirectory, agent.Confined, InboxVariablesScriptPath);
        string executable = ClaudeExecutable.Resolve(Executable, processEnvironment);
        if (caps.CostCeilingUsd <= 0m)
        {
            throw new InvalidOperationException(
                $"The spawn's cost ceiling of {Dollars(caps.CostCeilingUsd)} leaves nothing to spend, so no claude process was started.");
        }

        string persona = ClaudeCodeInvocation.Persona(agent.Persona, skills, folder);
        SessionFiles.Write(workingDirectory, folder.PersonaFile, persona);
        WriteSkills(workingDirectory, folder, skills);
        var handle = new SessionHandle(Ids.New(), agent.Name);
        var session = new Session(
            handle,
            executable,
            workingDirectory,
            folder,
            persona,
            ClaudeCodeInvocation.SessionArguments(
                agent,
                credentialProfile,
                ClaudeCodeInvocation.Guard(home, workingDirectory, credentialProfile, environment, profileDirectories, agent.Confined, skills: skills.Count > 0, folder),
                coaExecutable,
                folder),
            credentialProfile,
            agent.Confined,
            skills,
            processEnvironment,
            caps.CostCeilingUsd,
            Path.Combine(home.TranscriptDirectoryOf(workingDirectory), NodeHome.SessionTranscriptName(handle.Id)));

        cancellationToken.ThrowIfCancellationRequested();
        Attempt first;
        try
        {
            first = Start(session, 1, ClaudeCodeInvocation.SpawnArguments(handle.Id, session.Arguments, caps.CostCeilingUsd), prompt);
        }
        catch
        {
            Forget(handle.Id, session.TranscriptPath);
            throw;
        }

        session.Current = first;
        try
        {
            Save(session);
        }
        catch
        {
            // A process no record names could never be found again, so it does not outlive the failure.
            first.Process.KillTree();
            first.Process.Dispose();
            Forget(handle.Id, session.TranscriptPath);
            throw;
        }

        lock (gate)
        {
            sessions.Add(handle.Id, session);
        }

        return ValueTask.FromResult(handle);
    }

    public async ValueTask<CollectedAnswer> CollectAsync(SessionHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        handle.RequireSpawned(Name, "collect from");
        Session session = RequireLive(handle);
        Attempt attempt = session.Current ?? throw new InvalidOperationException($"Session {handle.Id} has no process to collect.");
        if (attempt.Collected is { } already)
        {
            return already;
        }

        await RequireSettingsAppliedAsync(session, attempt, cancellationToken);
        await attempt.Process.WaitForExitAsync(cancellationToken);
        ClaudeStream stream = ReadStream(session, attempt);

        // Read before the gate is taken, and only for a result that answers: the process has ended, so both files are whole.
        SessionFileHashes? hashes = stream.Result is { IsError: false } ? HashFiles(session) : null;
        CollectedAnswer answer;
        lock (gate)
        {
            if (attempt.Collected is { } collected)
            {
                return collected;
            }

            ClaudeResult result = stream.Result ?? throw new InvalidOperationException(NoResult(attempt));
            if (result.IsError)
            {
                // Not collected: the attempt stays in progress, so the stop the agent step makes after
                // this failure reports its usage.
                string subtype = result.Subtype is null or "success" ? string.Empty : $" ({result.Subtype})";
                throw new InvalidOperationException(
                    $"The claude CLI ended the session's process with an error result{subtype}: {Quoted(result.ErrorText)}");
            }

            Measurement usage = result.Usage(attempt.PreviousTotalCostUsd);
            if (!attempt.Counted)
            {
                // An attempt a daemon before this one collected already counted its cost.
                session.CollectedCostUsd += usage.CostUsd;
                session.ReportedTotalCostUsd = result.TotalCostUsd ?? attempt.PreviousTotalCostUsd + usage.CostUsd;
                attempt.Counted = true;
            }

            answer = new CollectedAnswer(ClaudeAnswer.Trailing(result.Text), NodeHome.KeptPathOf(session.TranscriptPath), usage, hashes);
            attempt.Collected = answer;
        }

        Save(session);
        return answer;
    }

    /// <summary>
    /// Reads the attempt's output as it is written, every <see cref="SettingsCheckInterval"/>, until it
    /// shows whether the CLI applied the session's settings document, and returns once it shows the
    /// evidence. An init event without it, or a process that ended printing neither, is a failure
    /// that collects no answer, and a process still running then is stopped before it is thrown; the
    /// attempt stays in progress, so the stop the agent step makes after the failure reports its usage.
    /// A session whose arguments register no evidence hook, which a daemon before the check spawned
    /// and this one reattached, is not checked: its process could never print the evidence.
    /// </summary>
    private static async ValueTask RequireSettingsAppliedAsync(Session session, Attempt attempt, CancellationToken cancellationToken)
    {
        if (attempt.SettingsApplied || !session.RegistersSettingsEvidence)
        {
            return;
        }

        if (attempt.SettingsRefusal is { } refused)
        {
            throw new InvalidOperationException(refused);
        }

        var tail = new TranscriptTail(session.TranscriptPath, attempt.TranscriptOffset);
        var stream = new ClaudeStream();
        while (true)
        {
            // Whether it had exited is read before the output, so an exited process's output is read whole.
            bool exited = attempt.Process.HasExited;
            tail.ReadInto(stream, toEnd: exited);
            switch (stream.SettingsApplied)
            {
                case true:
                    attempt.SettingsApplied = true;
                    return;
                case false:
                    throw Refuse(attempt, NotApplied(stream.CliVersion, running: !exited), running: !exited);
                case null when exited:
                    throw Refuse(attempt, NoInit(attempt), running: false);
            }

            await Task.Delay(SettingsCheckInterval, cancellationToken);
        }
    }

    /// <summary>Records why the attempt was refused, stopping its process first when it is still <paramref name="running"/>, and returns the failure to throw.</summary>
    private static InvalidOperationException Refuse(Attempt attempt, string reason, bool running)
    {
        if (running)
        {
            attempt.StoppedRunning = true;
            attempt.Process.KillTree();
        }

        attempt.SettingsRefusal = reason;
        return new InvalidOperationException(reason);
    }

    public ValueTask ResumeAsync(SessionHandle handle, string message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        cancellationToken.ThrowIfCancellationRequested();
        handle.RequireSpawned(Name, "resume");
        Session session = RequireLive(handle);
        decimal remaining;
        Attempt previous;
        Measurement previousUsage;
        lock (gate)
        {
            if (session.Current is not { Collected: { } previousAnswer } collected)
            {
                throw new InvalidOperationException($"Session {handle.Id} still has a process whose answer was not collected, so it cannot be resumed.");
            }

            previous = collected;
            previousUsage = previousAnswer.Usage;
            remaining = session.CeilingUsd - session.CollectedCostUsd;
        }

        if (remaining <= 0m)
        {
            throw new InvalidOperationException(
                $"Session {handle.Id} has already cost {Dollars(session.CollectedCostUsd)} of its cost ceiling of {Dollars(session.CeilingUsd)}, so no claude process was started to resume it.");
        }

        // The resumed process reads the persona file again, so it is written fresh rather than left
        // as the session's earlier process may have rewritten it, and its skills with it.
        SessionFiles.Write(session.WorkingDirectory, session.Folder.PersonaFile, session.Persona);
        WriteSkills(session.WorkingDirectory, session.Folder, session.Skills);
        Attempt next = Start(session, previous.Ordinal + 1, ClaudeCodeInvocation.ResumeArguments(handle.Id, session.Arguments, remaining), message);
        bool live;
        lock (gate)
        {
            live = sessions.ContainsKey(handle.Id);
            if (live)
            {
                // What the previous attempt's collect returned is now an earlier attempt's usage.
                session.EarlierUsage = AgentStep.Sum(session.EarlierUsage, previousUsage);
                session.Current = next;
            }
        }

        if (live)
        {
            try
            {
                Save(session);
                previous.Process.Dispose();
                return ValueTask.CompletedTask;
            }
            catch
            {
                next.Process.KillTree();
                throw;
            }
        }

        // The session was stopped while this process started; nothing would hold it after the stop.
        next.Process.KillTree();
        next.Process.Dispose();
        throw new InvalidOperationException($"Session {handle.Id} has been stopped.");
    }

    /// <summary>
    /// Posts the message into the inbox an inbox handle (<see cref="SessionHandle.ForInbox"/>) names,
    /// through <see cref="ClaudeInbox"/>, and returns once it is written whole, waiting for no report of
    /// delivery. It needs nothing this executor recorded, so any instance delivers to the same handle.
    /// A handle of a session this executor spawned is refused, and nothing reaches its process.
    /// </summary>
    public async ValueTask SendAsync(SessionHandle handle, string message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(message);
        if (handle.Inbox is not { } inbox)
        {
            throw new NotSupportedException(
                $"The claude-code executor sends only to an inbox handle, which names the inbox of a live session it did not start; session {handle.Id} is not one, so nothing was sent to it.");
        }

        await ClaudeInbox.SendAsync(inbox, message, cancellationToken);
    }

    /// <summary>
    /// Whether the message, framed for the inbox an inbox handle names, fits in the line the inbox reads
    /// (<see cref="ClaudeInbox.LongestLine"/>). A handle of a session this executor spawned is refused by a
    /// send whatever its length, so no length is checked for it.
    /// </summary>
    public bool Accepts(SessionHandle handle, string message)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(message);
        return handle.Inbox is not { } inbox || ClaudeInbox.Accepts(inbox, message);
    }

    /// <summary>
    /// Kills the session's process together with every process it started, removes its record, and
    /// reports its attempt in progress: the result's usage when the process printed one that no
    /// collect returned (an error result), otherwise the tokens and count of the assistant messages
    /// it printed, with no cost, and its duration up to the stop. A process killed while it ran
    /// reports that much even when it had printed no assistant message, since its turn in progress
    /// may already have been billed; one that had already ended with nothing printed reports
    /// nothing. Stopping a session whose process has already ended, or one already stopped, succeeds.
    /// A session this executor has not met yet is found from its record first.
    /// </summary>
    public async ValueTask<StopReport?> StopAsync(SessionHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        handle.RequireSpawned(Name, "stop");
        lock (gate)
        {
            if (stopped.Contains(handle.Id))
            {
                return null;
            }
        }

        Session session = Find(handle.Id) ?? throw new InvalidOperationException($"The claude-code executor holds no session {handle.Id}.");
        Attempt? attempt;
        lock (gate)
        {
            if (stopped.Contains(handle.Id))
            {
                return null;
            }

            if (!sessions.Remove(handle.Id))
            {
                throw new InvalidOperationException($"The claude-code executor holds no session {handle.Id}.");
            }

            stopped.Add(handle.Id);
            attempt = session.Current;
        }

        try
        {
            if (attempt is null || attempt.Collected is not null || attempt.Counted)
            {
                return null;
            }

            // A process still running when it is killed may have been billed for a turn it had not printed yet.
            bool killedRunning = !attempt.Process.HasExited || attempt.StoppedRunning;
            attempt.Process.KillTree();
            await attempt.Process.WaitForExitAsync(cancellationToken);
            ClaudeStream stream = ReadStream(session, attempt);
            if (stream.Result is { } result)
            {
                return new StopReport(result.Usage(attempt.PreviousTotalCostUsd));
            }

            return stream.MessageCount == 0 && !killedRunning
                ? null
                : new StopReport(stream.MessageCounts.Measure(0m, stream.MessageCount, attempt.Elapsed), CostReported: false);
        }
        finally
        {
            attempt?.Process.Dispose();
            Forget(handle.Id, session.TranscriptPath);
        }
    }

    /// <summary>
    /// The sessions this executor holds that have not been stopped: those it started or found, and
    /// every other session recorded under the node home that it finds held.
    /// </summary>
    public ValueTask<IReadOnlyList<SessionHandle>> ListAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Directory.Exists(home.SessionsPath))
        {
            foreach (string record in Directory.EnumerateFiles(home.SessionsPath, "*.json"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Guid.TryParse(Path.GetFileNameWithoutExtension(record), out Guid id))
                {
                    _ = Find(id);
                }
            }
        }

        lock (gate)
        {
            IReadOnlyList<SessionHandle> live = [.. sessions.Values.Select(s => s.Handle)];
            return ValueTask.FromResult(live);
        }
    }

    /// <summary>
    /// Returns a session this executor holds and has not stopped, with the attempt its latest
    /// process is and the usage its earlier attempts' collects returned, finding it from its record
    /// when this executor has not met it, as after a daemon restart. A session its record showed on
    /// a retry, let go because that retry cannot answer, is lost with the usage the record held for
    /// the attempts before it; null for any other session that is not held.
    /// </summary>
    public ValueTask<Reattachment?> ReattachAsync(SessionHandle handle, SessionAccess? access, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        cancellationToken.ThrowIfCancellationRequested();
        handle.RequireSpawned(Name, "reattach");
        if (Find(handle.Id) is not { } session)
        {
            lock (gate)
            {
                return lost.Remove(handle.Id, out Measurement? earlier)
                    ? ValueTask.FromResult<Reattachment?>(new LostSession(handle, earlier))
                    : ValueTask.FromResult<Reattachment?>(null);
            }
        }

        lock (gate)
        {
            if (access is not null)
            {
                session.Environment = ClaudeCodeInvocation.Environment(environment, session.Profile, access, coaDirectory, session.Confined, InboxVariablesScriptPath);
            }

            return session.Current is { } attempt
                ? ValueTask.FromResult<Reattachment?>(new ReattachedSession(session.Handle, attempt.Ordinal, session.EarlierUsage, attempt.Process.HasExited)
                {
                    Skills = session.Skills.Count == 0 ? [] : session.Skills,
                })
                : ValueTask.FromResult<Reattachment?>(null);
        }
    }

    /// <summary>
    /// The live session with the id: the one in memory, or the one its record names when its process
    /// still runs, or exited after printing its result. A record whose process id now names another
    /// process is treated as one whose process has exited, and that other process is never signalled.
    /// A record whose process exited without a result, or that cannot be read, is let go. Null for a
    /// stopped session or one that is not held.
    /// </summary>
    private Session? Find(Guid id)
    {
        lock (gate)
        {
            if (sessions.TryGetValue(id, out Session? held))
            {
                return held;
            }

            if (stopped.Contains(id))
            {
                return null;
            }
        }

        Session? found = Load(id);
        lock (gate)
        {
            if (sessions.TryGetValue(id, out Session? raced))
            {
                found?.Current?.Process.Dispose();
                return raced;
            }

            if (found is null || stopped.Contains(id))
            {
                return null;
            }

            sessions.Add(id, found);
            return found;
        }
    }

    private Session? Load(Guid id)
    {
        string path = home.SessionRecordPath(id);
        SessionRecord? record;
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            record = JsonSerializer.Deserialize<SessionRecord>(file, RecordFormat);
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }

        // A record naming a session folder no spawn gives is read as no record at all.
        if (record is not { Attempt: { } recorded } || record.Id != id || string.IsNullOrEmpty(recorded.Identity)
            || SessionFolder.FromRecord(record.SessionFolder) is not { } folder)
        {
            // Whether a process still writes the transcript this record names is not known, so it is left as it is.
            Forget(id, transcriptPath: null);
            return null;
        }

        DetachedProcess? process = DetachedProcess.Find(recorded.ProcessId, recorded.Identity) switch
        {
            DetachedProcess.Found.Running running => running.Process,
            // An id now naming another process says the recorded one exited too; that other process is never touched.
            DetachedProcess.Found.Gone or DetachedProcess.Found.Replaced => DetachedProcess.Exited(recorded.ProcessId, recorded.Identity),
            _ => null,
        };
        var session = new Session(
            new SessionHandle(record.Id, record.Agent),
            record.Executable,
            record.WorkingDirectory,
            folder,
            record.Persona,
            record.Arguments,
            record.Profile,
            record.Confined,
            record.Skills ?? [],
            ClaudeCodeInvocation.Environment(environment, record.Profile, access: null, coaDirectory, record.Confined, InboxVariablesScriptPath),
            record.CeilingUsd,
            record.TranscriptPath)
        {
            CollectedCostUsd = record.CollectedCostUsd,
            ReportedTotalCostUsd = record.ReportedTotalCostUsd,
            EarlierUsage = record.EarlierUsage ?? ReattachedSession.Nothing,
        };

        if (process is not null)
        {
            session.Current = new Attempt(recorded.Ordinal, process, recorded.TranscriptOffset, recorded.ErrorPath, recorded.StartedAt, recorded.PreviousTotalCostUsd)
            {
                Counted = recorded.Collected,
            };
        }

        // A process that exited printed all it will; without a result there is nothing to collect.
        if (session.Current is not { } attempt || attempt.Process.HasExited && ReadStream(session, attempt).Result is null)
        {
            session.Current?.Process.Dispose();

            // A retry's earlier attempts were collected, and nothing recorded their usage at the daemon stop.
            if (recorded.Ordinal > 1)
            {
                lock (gate)
                {
                    lost[id] = session.EarlierUsage;
                }
            }

            Forget(id, record.TranscriptPath);
            return null;
        }

        return session;
    }

    /// <summary>
    /// Starts one claude process for the session: its prompt written to a file it reads as its
    /// standard input and appended to the session's kept prompt, its output appended to the session's
    /// transcript, and its error output to a file of the attempt's own. A process that could not be
    /// started leaves the kept prompt as it was before, since nothing was given that prompt.
    /// </summary>
    private Attempt Start(Session session, int ordinal, IReadOnlyList<string> arguments, string prompt)
    {
        OwnerOnly.EnsureDirectory(home.SessionsPath);
        WriteInboxVariablesScript();
        string stem = Path.Combine(home.SessionsPath, $"{session.Handle.Id}.{ordinal.ToString(CultureInfo.InvariantCulture)}");
        string inputPath = stem + ".in";
        string errorPath = stem + ".err";
        byte[] bytes = Utf8.GetBytes(prompt);
        using (FileStream written = OwnerOnly.Open(inputPath, FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            written.Write(bytes);
        }

        string? directory = Path.GetDirectoryName(session.TranscriptPath);
        if (directory is not null)
        {
            OwnerOnly.EnsureDirectory(directory);
        }

        string promptPath = NodeHome.SessionPromptPathOf(session.TranscriptPath);
        long promptLength;
        using (FileStream kept = OwnerOnly.Open(promptPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            promptLength = kept.Length;
            kept.Write(bytes);
        }

        try
        {
            return StartProcess(session, ordinal, arguments, inputPath, errorPath);
        }
        catch
        {
            Truncate(promptPath, promptLength);
            throw;
        }
    }

    /// <summary>
    /// Writes <see cref="ClaudeCodeInvocation.InboxVariablesScript"/> to <see cref="InboxVariablesScriptPath"/>
    /// unless the file already holds exactly it: owner-only, and whole before it takes that name, so a
    /// process of another session never reads it partly written.
    /// </summary>
    private void WriteInboxVariablesScript()
    {
        byte[] script = Utf8.GetBytes(ClaudeCodeInvocation.InboxVariablesScript);
        string path = InboxVariablesScriptPath;
        try
        {
            if (File.ReadAllBytes(path).AsSpan().SequenceEqual(script))
            {
                return;
            }
        }
        catch (Exception absent) when (absent is FileNotFoundException or DirectoryNotFoundException)
        {
        }

        string written = $"{path}.{Ids.New()}.tmp";
        try
        {
            using (FileStream file = OwnerOnly.Open(written, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(script);
            }

            File.Move(written, path, overwrite: true);
        }
        finally
        {
            File.Delete(written);
        }
    }

    /// <summary>Starts the attempt's process on the input file already written, with its output and error files opened for it.</summary>
    private static Attempt StartProcess(Session session, int ordinal, IReadOnlyList<string> arguments, string inputPath, string errorPath)
    {
        using FileStream transcript = OwnerOnly.Open(session.TranscriptPath, FileMode.Append, FileAccess.Write, Inherited(FileShare.ReadWrite | FileShare.Delete));
        using var input = new FileStream(inputPath, FileMode.Open, FileAccess.Read, Inherited(FileShare.Read | FileShare.Delete));
        using FileStream errors = OwnerOnly.Open(errorPath, FileMode.Create, FileAccess.Write, Inherited(FileShare.ReadWrite | FileShare.Delete));
        long offset = transcript.Length;
        DetachedProcess process;
        try
        {
            process = DetachedProcess.Start(
                session.Executable, arguments, session.Environment, session.WorkingDirectory, input.SafeFileHandle, transcript.SafeFileHandle, errors.SafeFileHandle);
        }
        catch (Exception failure) when (failure is Win32Exception or IOException or InvalidOperationException)
        {
            throw new InvalidOperationException($"The claude executable '{session.Executable}' could not be started: {failure.Message}", failure);
        }

        return new Attempt(ordinal, process, offset, errorPath, DateTimeOffset.UtcNow, session.ReportedTotalCostUsd);
    }

    /// <summary>Cuts the file at <paramref name="path"/> back to <paramref name="length"/> bytes, leaving it as it is when that fails.</summary>
    private static void Truncate(string path, long length)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            file.SetLength(length);
        }
        catch (Exception kept) when (kept is IOException or UnauthorizedAccessException)
        {
            // The failure to start is what the caller reports; a prompt left longer only says more than was sent.
        }
    }

    /// <summary>
    /// The hashes of the session's kept prompt and its transcript as they stand, or null when either
    /// is missing or cannot be read, as for a session a daemon before kept prompts spawned.
    /// </summary>
    private static SessionFileHashes? HashFiles(Session session)
    {
        try
        {
            return new SessionFileHashes(HashOf(NodeHome.SessionPromptPathOf(session.TranscriptPath)), HashOf(session.TranscriptPath));
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string HashOf(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return FileHash.Of(file);
    }

    /// <summary>A handle a process is started with must be inheritable on Windows; elsewhere the spawn hands it over itself.</summary>
    private static FileShare Inherited(FileShare share) => OperatingSystem.IsWindows() ? share | FileShare.Inheritable : share;

    /// <summary>What the attempt's process printed to the transcript, from where its output began.</summary>
    private static ClaudeStream ReadStream(Session session, Attempt attempt)
    {
        var stream = new ClaudeStream();
        try
        {
            using var file = new FileStream(session.TranscriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            file.Seek(Math.Min(attempt.TranscriptOffset, file.Length), SeekOrigin.Begin);
            using var reader = new StreamReader(file, Utf8);
            while (reader.ReadLine() is { } line)
            {
                stream.Read(line);
            }
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }

        return stream;
    }

    /// <summary>Saves the session's record, replacing the one before it whole.</summary>
    private void Save(Session session)
    {
        SessionRecord record;
        lock (gate)
        {
            record = session.ToRecord();
        }

        string path = home.SessionRecordPath(session.Handle.Id);
        string written = path + ".tmp";
        using (FileStream file = OwnerOnly.Open(written, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, record, RecordFormat);
        }

        File.Move(written, path, overwrite: true);
    }

    /// <summary>
    /// Removes the session's record and the input and error files of its processes, and keeps its
    /// prompt and its transcript, when <paramref name="transcriptPath"/> names it, compressed in
    /// their place. A transcript whose path is not known is left where it is.
    /// </summary>
    private void Forget(Guid id, string? transcriptPath)
    {
        if (transcriptPath is not null)
        {
            Compress(NodeHome.SessionPromptPathOf(transcriptPath));
            Compress(transcriptPath);
        }

        if (!Directory.Exists(home.SessionsPath))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(home.SessionsPath, $"{id}.*"))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception kept) when (kept is IOException or UnauthorizedAccessException)
            {
                // A file a process still holds open on Windows; it is only left behind.
            }
        }
    }

    /// <summary>
    /// Replaces the file at <paramref name="path"/> with its gzip-compressed copy at
    /// <see cref="NodeHome.KeptPathOf"/>, owner-only, written whole before it takes that name. A file that is
    /// absent, as one already compressed is, is left alone; one that cannot be read or removed, as a
    /// file a process still holds open on Windows cannot, is left uncompressed beside whatever was written.
    /// </summary>
    private static void Compress(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        string kept = NodeHome.KeptPathOf(path);
        string written = kept + ".tmp";
        try
        {
            using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (FileStream target = OwnerOnly.Open(written, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var gzip = new GZipStream(target, CompressionLevel.Optimal))
            {
                source.CopyTo(gzip);
            }

            File.Move(written, kept, overwrite: true);
            File.Delete(path);
        }
        catch (Exception left) when (left is IOException or UnauthorizedAccessException)
        {
            // The uncompressed file stays as it was; only a partly written copy is cleared.
            try
            {
                File.Delete(written);
            }
            catch (Exception stuck) when (stuck is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private Session RequireLive(SessionHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (Find(handle.Id) is { } session)
        {
            return session;
        }

        lock (gate)
        {
            throw stopped.Contains(handle.Id)
                ? new InvalidOperationException($"Session {handle.Id} has been stopped.")
                : new InvalidOperationException($"The claude-code executor holds no session {handle.Id}.");
        }
    }

    private static string NoResult(Attempt attempt)
    {
        string exit = attempt.Process.ExitCode is { } code ? $"with code {code}" : "with no exit code";
        return attempt.LastErrorLine() is { } line
            ? $"The claude process exited {exit} without a result; the last line of its error output was: {Quoted(line)}"
            : $"The claude process exited {exit} without a result and printed no error output.";
    }

    private static string NotApplied(string? version, bool running)
    {
        string cli = version is null ? "the claude CLI, whose init event names no version," : $"claude CLI {version}";
        string outcome = running ? "so its process was stopped and no answer was collected from it" : "so no answer was collected from its process";
        return $"The session's settings document, and with it its tool guard, was not applied by {cli}: its init event came without the evidence the document's {SettingsEvidence.HookEvent} hook prints, {outcome}. A managed settings policy that turns hooks off suppresses that evidence too, and is refused the same way.";
    }

    private static string NoInit(Attempt attempt)
    {
        string exit = attempt.Process.ExitCode is { } code ? $"with code {code}" : "with no exit code";
        string preface = $"The session's settings document, and with it its tool guard, was not applied: the claude process exited {exit} without printing its init event or the evidence the document's {SettingsEvidence.HookEvent} hook prints";
        return attempt.LastErrorLine() is { } line
            ? $"{preface}; the last line of its error output was: {Quoted(line)}"
            : $"{preface}, and printed no error output.";
    }

    private static string Quoted(string text) => text.Length <= QuotedLength ? text : text[..QuotedLength];

    private static string Dollars(decimal amount) => string.Create(CultureInfo.InvariantCulture, $"${amount:0.00##}");

    /// <summary>One session: what every one of its processes is started with, and what its collects have taken so far.</summary>
    private sealed class Session(
        SessionHandle handle,
        string executable,
        string workingDirectory,
        SessionFolder folder,
        string persona,
        IReadOnlyList<string> arguments,
        CredentialProfile? profile,
        bool confined,
        IReadOnlyList<SessionSkill> skills,
        IReadOnlyDictionary<string, string> environment,
        decimal ceilingUsd,
        string transcriptPath)
    {
        public SessionHandle Handle { get; } = handle;

        public string Executable { get; } = executable;

        public string WorkingDirectory { get; } = workingDirectory;

        /// <summary>The folder under the work directory its persona file and skills are written into, before every process.</summary>
        public SessionFolder Folder { get; } = folder;

        /// <summary>The persona file's content, written at the spawn and again before every resume.</summary>
        public string Persona { get; } = persona;

        public IReadOnlyList<string> Arguments { get; } = arguments;

        /// <summary>
        /// Whether the settings document in <see cref="Arguments"/> registers the
        /// <see cref="SettingsEvidence"/> hook. Every session this daemon spawns does; one a daemon
        /// before the check spawned, reattached from its record, does not.
        /// </summary>
        public bool RegistersSettingsEvidence { get; } = SettingsEvidence.RegisteredIn(arguments);

        /// <summary>The credential profile of the spawn, which a later daemon rebuilds the environment from.</summary>
        public CredentialProfile? Profile { get; } = profile;

        /// <summary>Whether the spawn's agent declared itself confined, which a later daemon rebuilds the environment by too.</summary>
        public bool Confined { get; } = confined;

        /// <summary>The skills the session was given, written fresh before each of its processes; a later daemon rewrites them from the record.</summary>
        public IReadOnlyList<SessionSkill> Skills { get; } = skills;

        /// <summary>
        /// The environment the session's next process starts with. A session found from its record
        /// has none of the access its spawn carried until a reattach hands it fresh access.
        /// </summary>
        public IReadOnlyDictionary<string, string> Environment { get; set; } = environment;

        public decimal CeilingUsd { get; } = ceilingUsd;

        public string TranscriptPath { get; } = transcriptPath;

        /// <summary>The cost of every attempt a collect returned.</summary>
        public decimal CollectedCostUsd { get; set; }

        /// <summary>The session's total cost as the last collected result reported it.</summary>
        public decimal ReportedTotalCostUsd { get; set; }

        /// <summary>The usage the collects of every attempt before the latest returned.</summary>
        public Measurement EarlierUsage { get; set; } = ReattachedSession.Nothing;

        /// <summary>The latest process, collected or not.</summary>
        public Attempt? Current { get; set; }

        public SessionRecord ToRecord() => new(
            Handle.Id,
            Handle.Agent,
            Executable,
            WorkingDirectory,
            Persona,
            Arguments,
            Profile,
            CeilingUsd,
            TranscriptPath,
            CollectedCostUsd,
            ReportedTotalCostUsd,
            EarlierUsage,
            Current is { } attempt
                ? new AttemptRecord(
                    attempt.Ordinal,
                    attempt.Process.Id,
                    attempt.Process.Identity,
                    attempt.TranscriptOffset,
                    attempt.ErrorPath,
                    attempt.StartedAt,
                    attempt.PreviousTotalCostUsd,
                    attempt.Counted)
                : null,
            Confined,
            Skills.Count == 0 ? null : Skills,
            Folder.IsRoot ? null : Folder.RelativePath);
    }

    /// <summary>
    /// Writes the skills root of the session's folder fresh when it is given any; a session given none has nothing
    /// written, and a root an earlier agent step of the flow run left is left as it is.
    /// </summary>
    private static void WriteSkills(string workingDirectory, SessionFolder folder, IReadOnlyList<SessionSkill> skills)
    {
        if (skills.Count > 0)
        {
            SessionFiles.WriteSkills(workingDirectory, folder, skills);
        }
    }

    /// <summary>One claude process of a session: where its output begins in the transcript, and whether a collect has taken it.</summary>
    private sealed class Attempt(int ordinal, DetachedProcess process, long transcriptOffset, string errorPath, DateTimeOffset startedAt, decimal previousTotalCostUsd)
    {
        private DateTimeOffset? endedAt;

        /// <summary>The attempt's place in the session, from one for the spawn.</summary>
        public int Ordinal { get; } = ordinal;

        public DetachedProcess Process { get; } = process;

        public long TranscriptOffset { get; } = transcriptOffset;

        public string ErrorPath { get; } = errorPath;

        public DateTimeOffset StartedAt { get; } = startedAt;

        /// <summary>The session's reported total cost when this attempt started, which its own cost is measured from.</summary>
        public decimal PreviousTotalCostUsd { get; } = previousTotalCostUsd;

        /// <summary>What a collect in this daemon returned, or null until one has.</summary>
        public CollectedAnswer? Collected { get; set; }

        /// <summary>Whether a collect, in this daemon or one before it, has counted the attempt's cost against the session.</summary>
        public bool Counted { get; set; }

        /// <summary>Whether a collect in this daemon has seen the evidence that the CLI applied the session's settings document.</summary>
        public bool SettingsApplied { get; set; }

        /// <summary>Why a collect in this daemon refused the attempt for not applying the settings document, or null.</summary>
        public string? SettingsRefusal { get; set; }

        /// <summary>Whether this daemon stopped the process while it was still running, before any stop of the session.</summary>
        public bool StoppedRunning { get; set; }

        /// <summary>How long the process ran, up to when its exit was first seen, or up to now while it runs.</summary>
        public TimeSpan Elapsed
        {
            get
            {
                if (endedAt is null && Process.HasExited)
                {
                    endedAt = DateTimeOffset.UtcNow;
                }

                return (endedAt ?? DateTimeOffset.UtcNow) - StartedAt;
            }
        }

        /// <summary>The last line of the process's error output that is not blank, trimmed, or null when there is none.</summary>
        public string? LastErrorLine()
        {
            try
            {
                using var file = new FileStream(ErrorPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(file, Utf8);
                string? last = null;
                while (reader.ReadLine() is { } line)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        last = line.Trim();
                    }
                }

                return last;
            }
            catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// A session's record under the node home: everything a later daemon needs to collect, resume, or
    /// stop it. A record written before <see cref="Confined"/> was kept reads back without it, as an
    /// unconfined session's, which every session before it was, and one written before
    /// <see cref="Skills"/> was kept, or for a session given none, reads back as given no skill. One written before
    /// <see cref="SessionFolder"/> was kept, or for a session that is no group member's, reads back as
    /// <see cref="Executors.SessionFolder.Root"/>, where every session before it kept its files.
    /// </summary>
    private sealed record SessionRecord(
        Guid Id,
        string Agent,
        string Executable,
        string WorkingDirectory,
        string Persona,
        IReadOnlyList<string> Arguments,
        CredentialProfile? Profile,
        decimal CeilingUsd,
        string TranscriptPath,
        decimal CollectedCostUsd,
        decimal ReportedTotalCostUsd,
        Measurement? EarlierUsage,
        AttemptRecord? Attempt,
        bool Confined = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SessionSkill>? Skills = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SessionFolder = null);

    /// <summary>The record of a session's latest process.</summary>
    private sealed record AttemptRecord(
        int Ordinal,
        int ProcessId,
        string Identity,
        long TranscriptOffset,
        string ErrorPath,
        DateTimeOffset StartedAt,
        decimal PreviousTotalCostUsd,
        bool Collected);
}
