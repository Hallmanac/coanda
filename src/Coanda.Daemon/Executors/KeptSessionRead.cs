namespace Coanda.Daemon.Executors;

/// <summary>
/// What a session source read for one spawn (<see cref="KeptSessionFiles.ReadAsync"/>): one of the
/// states the context states for the source as a whole, or the latest answered visit of the named step
/// with what was found of its prompt and its transcript, each judged on its own.
/// </summary>
public abstract record KeptSessionRead
{
    private KeptSessionRead()
    {
    }

    /// <summary>The named fields, in the source's order, that are unset or hold no text.</summary>
    public sealed record FieldsUnset(IReadOnlyList<string> Fields) : KeptSessionRead;

    /// <summary>The flow run field's text is not the id of a flow run of the step's project in this node's record.</summary>
    public sealed record NoFlowRun(string Text) : KeptSessionRead;

    /// <summary>
    /// The named step is a sibling of the reading member in <paramref name="Group"/> on the member's own flow run,
    /// whose kept session a member's source never gives.
    /// </summary>
    public sealed record Sibling(Guid FlowRunId, string Step, string Group) : KeptSessionRead;

    /// <summary>The named step has no visit on the flow run that recorded an agent answer.</summary>
    public sealed record NoAnswer(Guid FlowRunId, string Step) : KeptSessionRead;

    /// <summary>
    /// The latest visit of <paramref name="Step"/> on the flow run that recorded an agent answer, its
    /// number among the step's visits counting from 1, and what was found of each of its files.
    /// </summary>
    public sealed record Answered(Guid FlowRunId, string Step, int Visit, KeptFile Prompt, KeptFile Transcript) : KeptSessionRead;
}

/// <summary>What was found of one file a session kept: its state, the hash its answer recorded, and its uncompressed content only when given.</summary>
/// <param name="State">What was found.</param>
/// <param name="Hash">The hash the answer recorded for the file, or null when it recorded none.</param>
/// <param name="Content">The file's uncompressed content when <paramref name="State"/> is <see cref="KeptFileState.Given"/>; null otherwise.</param>
public sealed record KeptFile(KeptFileState State, string? Hash, ReadOnlyMemory<byte>? Content = null);

/// <summary>What was found of a file a session kept.</summary>
public enum KeptFileState
{
    /// <summary>The answer recorded no hash for the file.</summary>
    NoHash,

    /// <summary>Neither the file nor its compressed copy is on this node.</summary>
    NotOnNode,

    /// <summary>The file is on this node but could not be read whole.</summary>
    Unreadable,

    /// <summary>The file was read whole, and its uncompressed content does not match the recorded hash.</summary>
    Mismatch,

    /// <summary>The file's uncompressed content matches the recorded hash, so it is given.</summary>
    Given,
}
