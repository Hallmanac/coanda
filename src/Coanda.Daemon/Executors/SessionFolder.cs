using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Coanda.Daemon.Executors;

/// <summary>
/// The folder under a flow run's work directory that holds one agent step session's files (<see cref="SessionFiles"/>):
/// <c>.coanda/</c> itself (<see cref="Root"/>) for an agent step that is no group's member, and for a member of a group
/// visit a folder of its own, <c>.coanda/members/&lt;visit&gt;/&lt;member&gt;-&lt;slug&gt;</c> (<see cref="OfMember"/>).
/// The visit is the group visit's place among the flow run's visits that are no group's member, and the member is the
/// member's place in its group's list, both counted from 1, so two members of one visit never share a folder and a
/// member's folder never coincides with one of another visit, whatever their step names are. The slug is only for a
/// person reading the folder: the step name lowercased, with every character but an ASCII letter, digit, hyphen, or
/// underscore made a hyphen, and cut to <see cref="SlugLength"/> characters. Since the folder's name begins with a
/// number and a hyphen, no step name makes it a Windows device name such as <c>CON</c> or <c>NUL</c>, gives it a
/// character a path cannot hold, or makes it differ from a sibling's only by case; and since it sits under
/// <c>members/</c>, no step name such as <c>skills</c> or <c>sessions</c> lands it on a file or folder the daemon or a
/// module writes directly under <c>.coanda/</c>.
/// </summary>
public sealed partial record SessionFolder
{
    /// <summary>The folder under <c>.coanda/</c> that holds every group visit's member folders, and nothing else.</summary>
    public const string MembersFolder = "members";

    /// <summary>The most characters of a step name a member folder's name carries.</summary>
    public const int SlugLength = 32;

    private SessionFolder(string relativePath, int? visit)
    {
        RelativePath = relativePath;
        Visit = visit;
    }

    /// <summary>The folder of an agent step that is no group's member: <c>.coanda/</c> itself.</summary>
    public static SessionFolder Root { get; } = new(SessionFiles.DirectoryName, visit: null);

    /// <summary>The folder's path relative to the work directory, in forward slashes, which every platform reads.</summary>
    public string RelativePath { get; }

    /// <summary>The group visit a member's folder belongs to, or null for <see cref="Root"/>.</summary>
    public int? Visit { get; }

    /// <summary>Whether this is <see cref="Root"/>, the folder of an agent step that is no group's member.</summary>
    public bool IsRoot => Visit is null;

    /// <summary>The parcel record, relative to the work directory.</summary>
    public string ParcelFile => $"{RelativePath}/parcel.md";

    /// <summary>The context the spawn carries, relative to the work directory.</summary>
    public string PromptFile => $"{RelativePath}/prompt.md";

    /// <summary>The agent's persona, relative to the work directory.</summary>
    public string PersonaFile => $"{RelativePath}/persona.md";

    /// <summary>The session's skills root, relative to the work directory: one folder per skill the session is given, and nothing else.</summary>
    public string SkillsRoot => $"{RelativePath}/skills";

    /// <summary>The folder holding the files the step's session sources give, relative to the work directory, and nothing else.</summary>
    public string SessionSourcesRoot => $"{RelativePath}/sessions";

    /// <summary>The <c>SKILL.md</c> of the skill named <paramref name="name"/>, relative to the work directory.</summary>
    public string SkillFileOf(string name) => $"{SkillsRoot}/{name}/SKILL.md";

    /// <summary>The copy of the kept prompt the session source at <paramref name="position"/> gives, relative to the work directory.</summary>
    public string SessionPromptFileOf(int position) => $"{SessionSourcesRoot}/source-{position}.prompt";

    /// <summary>The copy of the kept transcript the session source at <paramref name="position"/> gives, relative to the work directory.</summary>
    public string SessionTranscriptFileOf(int position) => $"{SessionSourcesRoot}/source-{position}.jsonl";

    /// <summary>The absolute path of this folder in <paramref name="workingDirectory"/>.</summary>
    public string PathIn(string workingDirectory) =>
        Path.Combine([Path.GetFullPath(workingDirectory), .. RelativePath.Split('/')]);

    /// <summary>The absolute path of <see cref="SkillsRoot"/> in <paramref name="workingDirectory"/>.</summary>
    public string SkillsRootIn(string workingDirectory) => Path.Combine(PathIn(workingDirectory), "skills");

    /// <summary>The absolute path of <see cref="SessionSourcesRoot"/> in <paramref name="workingDirectory"/>.</summary>
    public string SessionSourcesRootIn(string workingDirectory) => Path.Combine(PathIn(workingDirectory), "sessions");

    /// <summary>The absolute path of the folder holding every group visit's member folders in <paramref name="workingDirectory"/>.</summary>
    public static string MembersRootIn(string workingDirectory) =>
        Path.Combine(Path.GetFullPath(workingDirectory), SessionFiles.DirectoryName, MembersFolder);

    /// <summary>The name of the folder under <see cref="MembersFolder"/> that holds the member folders of group visit <paramref name="visit"/>.</summary>
    public static string VisitFolderName(int visit) => visit.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The folder of member <paramref name="step"/>, at <paramref name="member"/> in its group's list counting from 1,
    /// on the group visit at <paramref name="visit"/> among the flow run's visits that are no group's member.
    /// </summary>
    public static SessionFolder OfMember(int visit, int member, string step)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(visit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(member);
        ArgumentNullException.ThrowIfNull(step);
        var slug = new StringBuilder();
        foreach (char c in step.Take(SlugLength))
        {
            slug.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? char.ToLowerInvariant(c) : '-');
        }

        return new SessionFolder(
            string.Create(CultureInfo.InvariantCulture, $"{SessionFiles.DirectoryName}/{MembersFolder}/{visit}/{member}-{slug}"),
            visit);
    }

    /// <summary>
    /// The folder a session's record names by its <see cref="RelativePath"/>: <see cref="Root"/> for a record that names
    /// none, as one written before member folders were kept does, and null for a path no folder of this kind has.
    /// </summary>
    public static SessionFolder? FromRecord(string? relativePath)
    {
        if (relativePath is null || relativePath == Root.RelativePath)
        {
            return Root;
        }

        Match member = MemberPath().Match(relativePath);
        return member.Success
            && int.TryParse(member.Groups["visit"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int visit)
            && visit > 0
                ? new SessionFolder(relativePath, visit)
                : null;
    }

    [GeneratedRegex(@"\A\.coanda/members/(?<visit>[1-9][0-9]{0,9})/[1-9][0-9]{0,9}-[a-z0-9_-]{0,32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex MemberPath();
}
