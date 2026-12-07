using System.IO.Compression;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;

namespace Coanda.Daemon.Executors;

/// <summary>
/// Reads what a session source gives: the prompt and the transcript that the latest answered visit of
/// a step, on a flow run the parcel's fields name, kept on this node. A file is given only when its
/// uncompressed content, read whole from the kept compressed copy or the uncompressed file, matches the
/// hash the answer recorded; anything else is a state the context states. Every path is built from the
/// step's project, the flow run's parsed id, and the visit's recorded session id, never from a field's
/// text, and the flow run is looked up only in the step's own project. A group member's source that names its own
/// flow run and a sibling member gives nothing, since a member reads no sibling's work.
/// </summary>
public static class KeptSessionFiles
{
    /// <summary>
    /// What <paramref name="source"/> reads for <paramref name="parcel"/>, a flow run of
    /// <paramref name="project"/>; <paramref name="show"/> returns the flow run of that project with an
    /// id, or null when the project's record holds none. <paramref name="member"/>, given when the reading step
    /// is a group's member, names the siblings whose kept sessions on its flow run the source never gives.
    /// </summary>
    public static async Task<KeptSessionRead> ReadAsync(
        SessionSource source,
        Parcel parcel,
        string project,
        NodeHome home,
        Func<Guid, CancellationToken, Task<FlowRun?>> show,
        MemberSiblings? member,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(parcel);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(show);

        string runField = source.FlowRunField ?? string.Empty;
        string stepField = source.StepField ?? string.Empty;
        string? runText = TextOf(parcel, runField);
        string? stepText = TextOf(parcel, stepField);
        if (runText is null || stepText is null)
        {
            (string Field, string? Text)[] named = [(runField, runText), (stepField, stepText)];
            return new KeptSessionRead.FieldsUnset([.. named.Where(field => field.Text is null).Select(field => field.Field)]);
        }

        FlowRun? run = Guid.TryParse(runText, out Guid id)
            ? await show(id, cancellationToken)
            : null;
        if (run is null || run.Id != id)
        {
            return new KeptSessionRead.NoFlowRun(runText);
        }

        if (member is not null && member.Names(run.Id, stepText))
        {
            return new KeptSessionRead.Sibling(run.Id, stepText, member.Group);
        }

        FlowRunStepEntry[] ofStep = [.. run.Steps.Where(entry => string.Equals(entry.Step, stepText, StringComparison.Ordinal))];
        int latest = Array.FindLastIndex(ofStep, entry => entry is { Kind: StepKind.AgentStep, IsRecorded: true, Answer: not null });
        if (latest < 0)
        {
            return new KeptSessionRead.NoAnswer(run.Id, stepText);
        }

        FlowRunStepEntry visit = ofStep[latest];
        string? transcript = visit.SessionId is { } session
            ? home.SessionTranscriptPath(project, run.Id, session)
            : null;
        return new KeptSessionRead.Answered(
            run.Id,
            stepText,
            latest + 1,
            await FindAsync(visit.PromptHash, transcript is null ? null : NodeHome.SessionPromptPathOf(transcript), cancellationToken),
            await FindAsync(visit.TranscriptHash, transcript, cancellationToken));
    }

    /// <summary>The text <paramref name="parcel"/> holds in <paramref name="field"/>, or null when it holds no text there.</summary>
    private static string? TextOf(Parcel parcel, string field) =>
        parcel.ValueOf(field) is { Text: { Length: > 0 } text }
            ? text
            : null;

    /// <summary>
    /// What is found of the file the visit's session kept at <paramref name="path"/>, judged against
    /// <paramref name="hash"/>: the compressed copy is tried first and then the uncompressed file, since
    /// a compression that failed leaves the uncompressed file in place, and the first whose content
    /// matches is given. A file that cannot be read whole is never a failure, only a state.
    /// </summary>
    private static async Task<KeptFile> FindAsync(string? hash, string? path, CancellationToken cancellationToken)
    {
        if (hash is null)
        {
            return new KeptFile(KeptFileState.NoHash, null);
        }

        (string Path, bool Compressed)[] candidates = path is null
            ? []
            : [(NodeHome.KeptPathOf(path), true), (path, false)];
        (string Path, bool Compressed)[] present = [.. candidates.Where(candidate => File.Exists(candidate.Path))];
        if (present.Length == 0)
        {
            return new KeptFile(KeptFileState.NotOnNode, hash);
        }

        bool readWhole = false;
        foreach ((string candidate, bool compressed) in present)
        {
            byte[] content;
            try
            {
                content = await ReadAsync(candidate, compressed, cancellationToken);
            }
            catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                continue;
            }

            if (string.Equals(FileHash.Of(content), hash, StringComparison.Ordinal))
            {
                return new KeptFile(KeptFileState.Given, hash, content);
            }

            readWhole = true;
        }

        return new KeptFile(readWhole ? KeptFileState.Mismatch : KeptFileState.Unreadable, hash);
    }

    /// <summary>The whole uncompressed content of the file at <paramref name="path"/>, which a process may still hold open.</summary>
    private static async Task<byte[]> ReadAsync(string path, bool compressed, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await using Stream content = compressed
            ? new GZipStream(file, CompressionMode.Decompress)
            : file;
        using var whole = new MemoryStream();
        await content.CopyToAsync(whole, cancellationToken);
        return whole.ToArray();
    }
}
