using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.FlowRuns;

namespace Coanda.Daemon.Executors;

/// <summary>
/// An executor that answers from a script of canned entries keyed by agent name, so flow runs and
/// agent steps run without a vendor or a network. The nth answer collected for an agent, counting
/// answers collected after a resume, is that agent's nth entry; collecting a session again before
/// it is resumed returns the same answer without advancing the count. It records every spawn,
/// resume, send, and stop for a test to read back, and enforces no caps. A collect answers at once, unless the test
/// holds an agent's collects (<see cref="Hold"/>): each collect of that agent then waits, until the hold is released
/// or the collect's token is cancelled, so a test can keep several sessions running at the same time. It takes the same send-only
/// handle (<see cref="SessionHandle.ForInbox"/>) as any executor, recording each send to it without
/// any session behind it, and refuses that handle for everything but a send.
/// </summary>
public sealed class ScriptedExecutor(IReadOnlyDictionary<string, IReadOnlyList<ScriptEntry>> script) : IAgentExecutor
{
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, Session> sessions = [];
    private readonly Dictionary<string, int> collected = new(StringComparer.Ordinal);
    private readonly List<ScriptedSpawn> spawns = [];
    private readonly List<ScriptedMessage> resumes = [];
    private readonly List<ScriptedMessage> sends = [];
    private readonly List<SessionHandle> stops = [];
    private readonly List<ScriptedReattach> reattaches = [];
    private readonly Dictionary<Guid, Measurement> lost = [];
    private readonly Dictionary<string, ScriptedHold> holds = new(StringComparer.Ordinal);

    public IReadOnlyList<ScriptedSpawn> Spawns => Snapshot(spawns);

    public IReadOnlyList<ScriptedMessage> Resumes => Snapshot(resumes);

    public IReadOnlyList<ScriptedMessage> Sends => Snapshot(sends);

    public IReadOnlyList<SessionHandle> Stops => Snapshot(stops);

    /// <summary>Every reattach of a session the executor held, with the access it was given.</summary>
    public IReadOnlyList<ScriptedReattach> Reattaches => Snapshot(reattaches);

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

    /// <summary>A spawn whose session files are in <see cref="SessionFolder.Root"/>.</summary>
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
        ArgumentNullException.ThrowIfNull(skills);
        ArgumentNullException.ThrowIfNull(folder);
        cancellationToken.ThrowIfCancellationRequested();

        var handle = new SessionHandle(Ids.New(), agent.Name);
        lock (gate)
        {
            sessions.Add(handle.Id, new Session(handle) { Skills = skills.Count == 0 ? [] : [.. skills] });
            spawns.Add(new ScriptedSpawn(handle, agent.Name, context, workingDirectory, caps, answerSchema.Name, credentialProfile, access)
            {
                // Left as the shared empty list when none was given, so a spawn of no skill equals one built without them.
                Skills = skills.Count == 0 ? [] : [.. skills.Select(s => s.Name)],
                Folder = folder,
                Model = agent.Model,
            });
        }

        return ValueTask.FromResult(handle);
    }

    /// <summary>
    /// Holds every collect of <paramref name="agent"/>'s sessions from now on, until the hold returned is released;
    /// a collect already returned is not held back. Holding an agent already held returns the same hold.
    /// </summary>
    public ScriptedHold Hold(string agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        lock (gate)
        {
            if (!holds.TryGetValue(agent, out ScriptedHold? hold) || hold.Released)
            {
                hold = new ScriptedHold(agent);
                holds[agent] = hold;
            }

            return hold;
        }
    }

    /// <summary>
    /// Collects the session's answer: at once, or once the hold on its agent is released when a test holds it; a
    /// held collect whose token is cancelled first throws, collecting nothing.
    /// </summary>
    public async ValueTask<CollectedAnswer> CollectAsync(SessionHandle handle, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireSpawned(handle, "collect from");
        ScriptedHold? hold;
        lock (gate)
        {
            hold = holds.GetValueOrDefault(RequireLive(handle).Handle.Agent);
        }

        if (hold is not null)
        {
            await hold.WaitAsync(handle.Id, cancellationToken);
        }

        return Collect(handle);
    }

    private CollectedAnswer Collect(SessionHandle handle)
    {
        lock (gate)
        {
            Session session = RequireLive(handle);
            string agent = session.Handle.Agent;
            if (session.Current is null)
            {
                int ordinal = collected.GetValueOrDefault(agent) + 1;
                IReadOnlyList<ScriptEntry> entries = script.GetValueOrDefault(agent) ?? [];
                if (ordinal > entries.Count)
                {
                    throw new InvalidOperationException(
                        $"The script holds no entry {ordinal} for agent '{agent}'; it holds {entries.Count}.");
                }

                ScriptEntry entry = entries[ordinal - 1];
                session.Current = new CollectedAnswer(entry.Answer, entry.TranscriptPath, entry.Usage, entry.Hashes);
                collected[agent] = ordinal;
            }

            return session.Current;
        }
    }

    public ValueTask ResumeAsync(SessionHandle handle, string message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireSpawned(handle, "resume");
        lock (gate)
        {
            Session session = RequireLive(handle);
            if (session.Current is { } answered)
            {
                session.Earlier = AgentStep.Sum(session.Earlier, answered.Usage);
            }

            session.Current = null;
            session.Attempt++;
            session.Finished = false;
            resumes.Add(new ScriptedMessage(session.Handle, message));
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Records the message, against the inbox an inbox handle names or the live session a spawned one names.</summary>
    public ValueTask SendAsync(SessionHandle handle, string message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            sends.Add(new ScriptedMessage(handle.Inbox is null ? RequireLive(handle).Handle : handle, message));
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Reports no usage: a scripted attempt costs nothing until its entry is collected.</summary>
    public ValueTask<StopReport?> StopAsync(SessionHandle handle, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireSpawned(handle, "stop");
        lock (gate)
        {
            Session session = RequireLive(handle);
            session.Stopped = true;
            stops.Add(session.Handle);
        }

        return ValueTask.FromResult<StopReport?>(null);
    }

    public ValueTask<IReadOnlyList<SessionHandle>> ListAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            IReadOnlyList<SessionHandle> live = [.. sessions.Values.Where(s => !s.Stopped).Select(s => s.Handle)];
            return ValueTask.FromResult(live);
        }
    }

    /// <summary>
    /// The session when it is held and not stopped; a session <see cref="Lose"/> let go on its retry
    /// is lost once, with what its first attempt's collect returned; null otherwise.
    /// </summary>
    public ValueTask<Reattachment?> ReattachAsync(SessionHandle handle, SessionAccess? access, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        cancellationToken.ThrowIfCancellationRequested();
        RequireSpawned(handle, "reattach");
        lock (gate)
        {
            if (lost.Remove(handle.Id, out Measurement? earlier))
            {
                return ValueTask.FromResult<Reattachment?>(new LostSession(handle, earlier));
            }

            ReattachedSession? held = sessions.TryGetValue(handle.Id, out Session? session) && !session.Stopped
                ? new ReattachedSession(session.Handle, session.Attempt, session.Earlier, session.Finished) { Skills = session.Skills }
                : null;
            if (held is not null)
            {
                reattaches.Add(new ScriptedReattach(held.Handle, access));
            }

            return ValueTask.FromResult<Reattachment?>(held);
        }
    }

    /// <summary>
    /// Marks the session's latest attempt as having ended with its answer while no daemon ran, so a
    /// reattach reports it finished; a resume starts an attempt that has not.
    /// </summary>
    public void Finish(SessionHandle handle)
    {
        lock (gate)
        {
            RequireLive(handle).Finished = true;
        }
    }

    /// <summary>
    /// Lets the session go as though its process ended without an answer while no daemon ran; a
    /// session on its retry is then reattached once as lost, with its earlier attempts' usage.
    /// </summary>
    public void Lose(SessionHandle handle)
    {
        lock (gate)
        {
            Session session = RequireLive(handle);
            sessions.Remove(session.Handle.Id);
            if (session.Attempt > 1)
            {
                lost[session.Handle.Id] = session.Earlier;
            }
        }
    }

    private static void RequireSpawned(SessionHandle handle, string action)
    {
        ArgumentNullException.ThrowIfNull(handle);
        handle.RequireSpawned("scripted", action);
    }

    private Session RequireLive(SessionHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (!sessions.TryGetValue(handle.Id, out Session? session))
        {
            throw new InvalidOperationException($"The scripted executor holds no session {handle.Id}.");
        }

        return session.Stopped
            ? throw new InvalidOperationException($"Session {handle.Id} has been stopped.")
            : session;
    }

    private IReadOnlyList<T> Snapshot<T>(List<T> records)
    {
        lock (gate)
        {
            return [.. records];
        }
    }

    private sealed class Session(SessionHandle handle)
    {
        public SessionHandle Handle { get; } = handle;

        /// <summary>The answer collected since the last spawn or resume, or null until one is.</summary>
        public CollectedAnswer? Current { get; set; }

        /// <summary>The place of the latest attempt in the session: one for the spawn, one more for every resume.</summary>
        public int Attempt { get; set; } = 1;

        /// <summary>The usage of every answer collected before the latest attempt.</summary>
        public Measurement Earlier { get; set; } = ReattachedSession.Nothing;

        /// <summary>Whether the latest attempt ended with its answer while no daemon ran, as <see cref="Finish"/> says.</summary>
        public bool Finished { get; set; }

        public bool Stopped { get; set; }

        /// <summary>The skills the session was spawned with, which a reattach hands back.</summary>
        public IReadOnlyList<SessionSkill> Skills { get; init; } = [];
    }
}
