using System.Text;
using Coanda.Core.Parcels;
using Coanda.Core.Types;

namespace Coanda.Daemon.Executors;

/// <summary>
/// The files an agent step's session reads, written into its session folder (<see cref="SessionFolder"/>) under
/// <c>.coanda/</c> at the root of the flow run's work directory: <c>.coanda/</c> itself for an agent step that is no
/// group's member, and a folder of the member's own under <c>.coanda/members/</c> for a member of a group visit, so
/// members running at the same time in one work directory neither overwrite nor remove each other's files.
/// In that folder are <c>parcel.md</c>, the parcel record, and <c>prompt.md</c>, the context the spawn carries,
/// which the runner writes before every spawn, and <c>persona.md</c>, which an adapter that hands its
/// vendor the persona as a file writes at its spawn and again before every resume, since the resumed
/// process reads it too. Each is written fresh, owner-only, and never read back by the daemon, so a
/// session that rewrites one changes nothing the next spawn sees, nor, for the persona, its resume.
/// A session whose agent names skills also has each skill's whole folder written into the folder's
/// <c>skills/</c> (<see cref="SessionFolder.SkillsRoot"/>), a folder that holds the session's skills and
/// nothing else, written fresh before each of the session's processes as the persona is.
/// A spawn whose step declares a session source also has, in the folder's <c>sessions/</c>
/// (<see cref="SessionFolder.SessionSourcesRoot"/>), a copy of each kept prompt and transcript that source gives,
/// a folder that holds those copies and nothing else. The runner removes that folder before every
/// spawn, without following any link placed at or inside it, and writes it fresh and owner-only when
/// the step's sources give a file. Before the spawn of an agent step that is no member it also removes
/// <c>.coanda/members/</c> whole, and before a group visit launches any member it removes <c>.coanda/sessions/</c>
/// and the member folders of every other group visit (<see cref="ClearForGroupVisit"/>), so no copy an earlier
/// visit's spawn left reaches a later spawn, and only the copies of members of the same group visit remain beside
/// a member's own. A resume does not rewrite it.
/// The daemon writes nothing else into the work directory; a module may write its own files there,
/// as the software module's review diff step writes <c>.coanda/review.diff</c> for the reviewers, which every
/// member of a group reads at that one path.
/// </summary>
public static class SessionFiles
{
    public const string DirectoryName = ".coanda";

    /// <summary>The parcel record of an agent step that is no group's member, relative to the work directory; every platform reads the forward slash.</summary>
    public const string ParcelFile = DirectoryName + "/parcel.md";

    /// <summary>The context the spawn carries, relative to the work directory.</summary>
    public const string PromptFile = DirectoryName + "/prompt.md";

    /// <summary>The agent's persona, relative to the work directory.</summary>
    public const string PersonaFile = DirectoryName + "/persona.md";

    /// <summary>The session's skills root, relative to the work directory: one folder per skill the session is given, and nothing else.</summary>
    public const string SkillsRoot = DirectoryName + "/skills";

    /// <summary>The folder holding the files a step's session sources give, relative to the work directory, and nothing else.</summary>
    public const string SessionSourcesRoot = DirectoryName + "/sessions";

    /// <summary>The copy of the kept prompt the session source at <paramref name="position"/> gives, in <see cref="SessionFolder.Root"/>.</summary>
    public static string SessionPromptFileOf(int position) => SessionFolder.Root.SessionPromptFileOf(position);

    /// <summary>The copy of the kept transcript the session source at <paramref name="position"/> gives, in <see cref="SessionFolder.Root"/>.</summary>
    public static string SessionTranscriptFileOf(int position) => SessionFolder.Root.SessionTranscriptFileOf(position);

    /// <summary>The absolute path of <see cref="SessionSourcesRoot"/> in <paramref name="workingDirectory"/>.</summary>
    public static string SessionSourcesRootIn(string workingDirectory) => SessionFolder.Root.SessionSourcesRootIn(workingDirectory);

    /// <summary>The <c>SKILL.md</c> of the skill named <paramref name="name"/>, in <see cref="SessionFolder.Root"/>.</summary>
    public static string SkillFileOf(string name) => SessionFolder.Root.SkillFileOf(name);

    /// <summary>The absolute path of <see cref="SkillsRoot"/> in <paramref name="workingDirectory"/>.</summary>
    public static string SkillsRootIn(string workingDirectory) => SessionFolder.Root.SkillsRootIn(workingDirectory);

    /// <summary>Writes <c>parcel.md</c> and <c>prompt.md</c> into <see cref="SessionFolder.Root"/>, creating the work directory when it is absent.</summary>
    public static void WriteInputs(string workingDirectory, Parcel parcel, ParcelType type, string context) =>
        WriteInputs(workingDirectory, SessionFolder.Root, parcel, type, context);

    /// <summary>Writes <c>parcel.md</c> and <c>prompt.md</c> into <paramref name="folder"/>, creating the work directory when it is absent.</summary>
    public static void WriteInputs(string workingDirectory, SessionFolder folder, Parcel parcel, ParcelType type, string context)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(parcel);
        ArgumentNullException.ThrowIfNull(type);
        Write(workingDirectory, folder.ParcelFile, RenderParcel(parcel, type));
        Write(workingDirectory, folder.PromptFile, context);
    }

    /// <summary>
    /// Writes one file under <c>.coanda/</c>, replacing whatever the session left at its path. A file
    /// or link left there is removed rather than written through, and so is one left at any folder between
    /// <c>.coanda/</c> and the file, so a session that turned the path or a folder on it into a link to
    /// somewhere else never has the daemon write there.
    /// </summary>
    public static void Write(string workingDirectory, string relativePath, string content)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        EnsureDirectory(workingDirectory);
        string[] segments = relativePath.Split('/');
        EnsureFolders(workingDirectory, segments[..^1]);
        string path = Path.Combine([workingDirectory, .. segments]);
        File.Delete(path);
        using FileStream stream = OwnerOnly.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }

    /// <summary>
    /// Writes the session's skills root fresh: whatever is at <c>.coanda/skills/</c> is removed without
    /// following any link the session placed there, and each skill's whole folder is copied from its
    /// module's skills folder into a folder of the skill's name, owner-only, a file keeping whether its
    /// owner may run it. A link found in a skill's folder is not copied but refused. A failure throws an
    /// <see cref="IOException"/> naming the skill, or every skill when the root itself could not be
    /// replaced, so the process that would read them is not started.
    /// </summary>
    public static void WriteSkills(string workingDirectory, IReadOnlyList<SessionSkill> skills) =>
        WriteSkills(workingDirectory, SessionFolder.Root, skills);

    /// <summary>
    /// Writes the skills root of <paramref name="folder"/> fresh, as the overload for <see cref="SessionFolder.Root"/>
    /// does; nothing outside that folder's own <c>skills/</c> is removed.
    /// </summary>
    public static void WriteSkills(string workingDirectory, SessionFolder folder, IReadOnlyList<SessionSkill> skills)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(skills);
        string root = folder.SkillsRootIn(workingDirectory);
        try
        {
            EnsureFolder(workingDirectory, folder);
            FileEntries.Remove(root);
            OwnerOnly.EnsureDirectory(root);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            throw new IOException(
                $"The session's skills root {root} could not be replaced, so the skills {string.Join(", ", skills.Select(s => $"'{s.Name}'"))} could not be written: {failure.Message}",
                failure);
        }

        foreach (SessionSkill skill in skills)
        {
            try
            {
                Copy(new DirectoryInfo(skill.Source), Path.Combine(root, skill.Name));
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                throw new IOException(
                    $"The skill '{skill.Name}' of module '{skill.Module}' could not be written into {root}: {failure.Message}",
                    failure);
            }
        }
    }

    /// <summary>Replaces the session sources' folder of <see cref="SessionFolder.Root"/>, as the overload taking a folder does.</summary>
    public static void WriteSessionSources(string workingDirectory, IReadOnlyDictionary<int, KeptSessionRead> reads) =>
        WriteSessionSources(workingDirectory, SessionFolder.Root, reads);

    /// <summary>
    /// Replaces <see cref="SessionFolder.SessionSourcesRoot"/> of <paramref name="folder"/>: whatever is there is
    /// removed without following any link at or inside it, and when <paramref name="reads"/> give any file, the folder
    /// is created owner-only and each given file's content is written into it, owner-only, under the name its
    /// source's position gives it. For <see cref="SessionFolder.Root"/>, the folder of an agent step that is no group's
    /// member, <c>.coanda/members/</c> is removed whole first, so no member's copy is left beside it. Called before
    /// every spawn, so a step that declares no session source finds no copy an earlier step's spawn left; a member's
    /// spawn finds none because its group visit cleared them before any member launched (<see cref="ClearForGroupVisit"/>).
    /// </summary>
    public static void WriteSessionSources(string workingDirectory, SessionFolder folder, IReadOnlyDictionary<int, KeptSessionRead> reads)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(reads);
        string root = folder.SessionSourcesRootIn(workingDirectory);
        EnsureFolder(workingDirectory, folder);
        if (folder.IsRoot)
        {
            FileEntries.Remove(SessionFolder.MembersRootIn(workingDirectory));
        }

        FileEntries.Remove(root);

        (string Path, ReadOnlyMemory<byte> Content)[] given = [.. reads.OrderBy(read => read.Key).SelectMany(read => GivenBy(folder, read.Key, read.Value))];
        if (given.Length == 0)
        {
            return;
        }

        OwnerOnly.EnsurePrivateDirectory(root);
        foreach ((string relativePath, ReadOnlyMemory<byte> content) in given)
        {
            using FileStream stream = OwnerOnly.Open(Path.Combine([workingDirectory, .. relativePath.Split('/')]), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(content.Span);
        }
    }

    /// <summary>
    /// Clears what an earlier visit's spawns left of the session-source copies before group visit
    /// <paramref name="visit"/> launches any member: <c>.coanda/sessions/</c>, which an agent step that is no member
    /// wrote, and the folder of every other group visit under <c>.coanda/members/</c>, each removed without following
    /// any link. The folders of the members of this same visit are left as they are, since a member of it may still
    /// be running; each member's spawn replaces its own copies.
    /// </summary>
    public static void ClearForGroupVisit(string workingDirectory, int visit)
    {
        EnsureDirectory(workingDirectory);
        FileEntries.Remove(SessionFolder.Root.SessionSourcesRootIn(workingDirectory));
        string members = SessionFolder.MembersRootIn(workingDirectory);
        var root = new DirectoryInfo(members);
        if (FileEntries.IsLink(root) || File.Exists(members))
        {
            FileEntries.Remove(members);
            return;
        }

        if (!root.Exists)
        {
            return;
        }

        string kept = SessionFolder.VisitFolderName(visit);
        foreach (FileSystemInfo entry in root.EnumerateFileSystemInfos("*", FileEntries.Everything))
        {
            if (!string.Equals(entry.Name, kept, StringComparison.Ordinal) || FileEntries.IsLink(entry) || entry is not DirectoryInfo)
            {
                FileEntries.Remove(entry.FullName);
            }
        }
    }

    /// <summary>The files the session source at <paramref name="position"/> gives, each with the path its copy is written at in <paramref name="folder"/>.</summary>
    private static IEnumerable<(string Path, ReadOnlyMemory<byte> Content)> GivenBy(SessionFolder folder, int position, KeptSessionRead read) =>
        read is KeptSessionRead.Answered answered
            ? [.. Given(folder.SessionPromptFileOf(position), answered.Prompt), .. Given(folder.SessionTranscriptFileOf(position), answered.Transcript)]
            : [];

    private static IEnumerable<(string Path, ReadOnlyMemory<byte> Content)> Given(string path, KeptFile file) =>
        file is { State: KeptFileState.Given, Content: { } content }
            ? [(path, content)]
            : [];

    /// <summary>Creates <paramref name="folder"/> and each folder above it under <c>.coanda/</c>, as <see cref="Write"/> does for a file's folders.</summary>
    private static void EnsureFolder(string workingDirectory, SessionFolder folder)
    {
        EnsureDirectory(workingDirectory);
        EnsureFolders(workingDirectory, folder.RelativePath.Split('/'));
    }

    /// <summary>
    /// Creates each folder <paramref name="segments"/> names in turn below the work directory, the first being
    /// <c>.coanda</c>, which <see cref="EnsureDirectory"/> has already made, first removing a file or link the session
    /// left in a folder's place, so nothing written into the last one goes through a link.
    /// </summary>
    private static void EnsureFolders(string workingDirectory, IReadOnlyList<string> segments)
    {
        string path = Path.Combine(workingDirectory, DirectoryName);
        foreach (string segment in segments.Skip(1))
        {
            path = Path.Combine(path, segment);
            if (File.Exists(path) || FileEntries.IsLink(new DirectoryInfo(path)))
            {
                FileEntries.Remove(path);
            }

            OwnerOnly.EnsureDirectory(path);
        }
    }

    /// <summary>Creates <c>.coanda/</c> in the work directory, first removing a file or link the session left in its place.</summary>
    private static void EnsureDirectory(string workingDirectory)
    {
        string directory = Path.Combine(workingDirectory, DirectoryName);
        Directory.CreateDirectory(workingDirectory);
        if (File.Exists(directory) || Directory.Exists(directory) && new DirectoryInfo(directory).LinkTarget is not null)
        {
            File.Delete(directory);
        }

        OwnerOnly.EnsureDirectory(directory);
    }

    private static void Copy(DirectoryInfo source, string target)
    {
        if (FileEntries.IsLink(source))
        {
            throw new IOException($"'{source.FullName}' is a symbolic link or other reparse point, which is never copied.");
        }

        Directory.CreateDirectory(target);
        foreach (FileSystemInfo entry in source.EnumerateFileSystemInfos("*", FileEntries.Everything))
        {
            string to = Path.Combine(target, entry.Name);
            switch (entry)
            {
                case { } link when FileEntries.IsLink(link):
                    throw new IOException($"'{link.FullName}' is a symbolic link or other reparse point, which is never copied.");
                case DirectoryInfo folder:
                    Copy(folder, to);
                    break;
                case FileInfo file:
                    using (FileStream from = file.OpenRead())
                    using (FileStream written = OwnerOnly.Open(to, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        from.CopyTo(written);
                    }

                    if (!OperatingSystem.IsWindows() && file.UnixFileMode.HasFlag(UnixFileMode.UserExecute))
                    {
                        File.SetUnixFileMode(to, OwnerOnly.UnixMode | UnixFileMode.UserExecute);
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// The parcel's id, type, stage, and title, and the value of every field its type declares, or "not set",
    /// after <see cref="Fences.Framing"/>, which opens the file. The type name, the stage, and each field's name in its
    /// heading come from registration and definitions and are each folded onto one line and set in an inline fence,
    /// whatever their origin, and so is the title on both lines that carry it; every field value
    /// sits in fenced blocks that keep its line breaks, one block for a text, one per item of a list, and one each
    /// for a reference's id and URL. The words
    /// "not set" stay outside every fence, so an unset field and a text reading "not set" differ.
    /// </summary>
    public static string RenderParcel(Parcel parcel, ParcelType type)
    {
        ArgumentNullException.ThrowIfNull(parcel);
        ArgumentNullException.ThrowIfNull(type);
        string title = Fences.Inline(parcel.Title);
        var text = new StringBuilder();
        text.Append(Fences.Framing).Append("\n\n");
        text.Append("# ").Append(title).Append("\n\n");
        text.Append("- Parcel: ").Append(parcel.Id).Append('\n');
        text.Append("- Type: ").Append(Fences.Inline(parcel.TypeName)).Append('\n');
        text.Append("- Stage: ").Append(Fences.Inline(parcel.Stage)).Append('\n');
        text.Append("- Title: ").Append(title).Append('\n');
        foreach (FieldDeclaration field in type.Fields)
        {
            text.Append("\n## ").Append(Fences.Inline(field.Name)).Append("\n\n").Append(Value(parcel.ValueOf(field.Name))).Append('\n');
        }

        return text.ToString();
    }

    private static string Value(FieldValue? value) => value switch
    {
        { Text: { } held } => Fences.Block(held),
        { Items: { } items } => string.Join("\n\n", items.Select(Fences.Block)),
        { Reference: { Url: { } url } reference } => $"{Fences.Block(reference.Id)}\n\n{Fences.Block(url)}",
        { Reference: { } reference } => Fences.Block(reference.Id),
        _ => ContextAssembler.NotSet,
    };
}
