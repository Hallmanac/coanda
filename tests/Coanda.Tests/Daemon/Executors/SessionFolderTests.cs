using System.Text;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Types;
using Coanda.Daemon;
using Coanda.Daemon.Executors;

namespace Coanda.Tests.Daemon.Executors;

/// <summary>
/// The session folder each member of a group visit writes its session files into: one no step name can make unusable,
/// share with a sibling, or land on a file or folder the daemon or a module writes under <c>.coanda/</c>, and one that
/// a sibling's writes never overwrite or remove, while an earlier visit's session-source copies are cleared.
/// </summary>
public sealed class SessionFolderTests : IDisposable
{
    private static readonly byte[] Kept = Encoding.UTF8.GetBytes("{\"type\":\"user\"}\n");
    private static readonly string[] DeviceNames = ["CON", "PRN", "AUX", "NUL", "COM1", "COM9", "LPT1", "LPT9", "CONIN$", "CONOUT$"];

    private readonly string root = Path.Combine(Path.GetTempPath(), "coanda-session-folders", Guid.NewGuid().ToString("N"));
    private readonly Parcel parcel = Parcel.Create(new ParcelCreated(
        Guid.Parse("019a4b2c-0000-7000-8000-00000000abcd"), "alpha", "task", "0123456789abcdef", "backlog", "Review a change", "brian", DateTimeOffset.UnixEpoch));

    private string Work => Path.Combine(root, "work");

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Members_whose_names_differ_only_by_case_get_folders_that_differ_without_regard_to_case_and_hold_their_files_apart()
    {
        SessionFolder upper = SessionFolder.OfMember(3, 1, "Review");
        SessionFolder lower = SessionFolder.OfMember(3, 2, "review");

        Assert.NotEqual(upper.RelativePath, lower.RelativePath, StringComparer.OrdinalIgnoreCase);
        SessionFiles.WriteInputs(Work, upper, parcel, SoftwareTypes.Task, "the upper context");
        SessionFiles.WriteInputs(Work, lower, parcel, SoftwareTypes.Task, "the lower context");

        Assert.Equal("the upper context", File.ReadAllText(Path.Combine(upper.PathIn(Work), "prompt.md")));
        Assert.Equal("the lower context", File.ReadAllText(Path.Combine(lower.PathIn(Work), "prompt.md")));
    }

    [Fact]
    public void A_member_named_for_a_windows_device_gets_a_folder_whose_name_is_no_device_name_and_that_holds_its_files()
    {
        foreach ((string name, int position) in DeviceNames.SelectMany(n => new[] { n, n.ToLowerInvariant(), $"{n}.txt" }).Select((n, i) => (n, i + 1)))
        {
            SessionFolder folder = SessionFolder.OfMember(1, position, name);
            string own = folder.RelativePath.Split('/')[^1];

            // a device name is the whole name before its first dot, in any case; the folder's begins with its position
            Assert.DoesNotContain(own.Split('.')[0], DeviceNames, StringComparer.OrdinalIgnoreCase);
            Assert.StartsWith($"{position}-", own, StringComparison.Ordinal);
            SessionFiles.WriteInputs(Work, folder, parcel, SoftwareTypes.Task, name);
            Assert.Equal(name, File.ReadAllText(Path.Combine(folder.PathIn(Work), "prompt.md")));
        }
    }

    [Theory]
    [InlineData("a/b\\c:d*e?f\"g<h>i|j")]
    [InlineData("..")]
    [InlineData("../../escape")]
    [InlineData(" trailing. ")]
    [InlineData("")]
    [InlineData("tab\there\nnewline\0null")]
    [InlineData("résumé-ünïcödé")]
    public void A_member_named_with_characters_a_path_cannot_hold_gets_a_usable_folder_inside_the_members_folder(string name)
    {
        SessionFolder folder = SessionFolder.OfMember(2, 4, name);

        string[] segments = folder.RelativePath.Split('/');
        Assert.Equal([".coanda", "members", "2"], segments[..3]);
        Assert.Equal(4, segments.Length);
        Assert.Matches("^4-[a-z0-9_-]*$", segments[3]);
        Assert.Equal(folder, SessionFolder.FromRecord(folder.RelativePath));
        SessionFiles.WriteInputs(Work, folder, parcel, SoftwareTypes.Task, "context");
        Assert.True(File.Exists(Path.Combine(Work, ".coanda", "members", "2", segments[3], "prompt.md")));
        Assert.StartsWith(SessionFolder.MembersRootIn(Work) + Path.DirectorySeparatorChar, folder.PathIn(Work), StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_longer_than_a_folder_name_may_be_is_cut_and_still_usable()
    {
        SessionFolder folder = SessionFolder.OfMember(1, 1, new string('x', 400));

        Assert.Equal($"1-{new string('x', SessionFolder.SlugLength)}", folder.RelativePath.Split('/')[^1]);
        SessionFiles.WriteInputs(Work, folder, parcel, SoftwareTypes.Task, "context");
        Assert.True(File.Exists(Path.Combine(folder.PathIn(Work), "parcel.md")));
    }

    [Theory]
    [InlineData("skills")]
    [InlineData("sessions")]
    [InlineData("members")]
    [InlineData("review.diff")]
    [InlineData("parcel.md")]
    [InlineData("persona.md")]
    public void A_member_named_like_a_file_or_folder_written_under_coanda_lands_in_a_folder_of_its_own(string name)
    {
        SessionFolder folder = SessionFolder.OfMember(1, 1, name);
        string reviewDiff = Path.Combine(Work, ".coanda", "review.diff");
        SessionFiles.Write(Work, SessionFiles.ParcelFile, "the lone step's record");
        SessionFiles.WriteSkills(Work, [new SessionSkill("greet", "docs", WriteSkill("greet"))]);
        File.WriteAllText(reviewDiff, "the module's diff");

        SessionFiles.WriteInputs(Work, folder, parcel, SoftwareTypes.Task, "the member's context");
        SessionFiles.WriteSkills(Work, folder, [new SessionSkill("check", "lint", WriteSkill("check"))]);
        SessionFiles.WriteSessionSources(Work, folder, Given());

        Assert.StartsWith(".coanda/members/1/", folder.RelativePath, StringComparison.Ordinal);
        Assert.DoesNotContain(folder.RelativePath, new[] { ".coanda", $".coanda/{name}", ".coanda/skills", ".coanda/sessions", ".coanda/members" });
        Assert.Equal("the lone step's record", File.ReadAllText(Path.Combine(Work, SessionFiles.ParcelFile)));
        Assert.Equal("the module's diff", File.ReadAllText(reviewDiff));
        Assert.Equal(["greet"], Directory.EnumerateDirectories(SessionFiles.SkillsRootIn(Work)).Select(Path.GetFileName));
        Assert.Equal(["check"], Directory.EnumerateDirectories(folder.SkillsRootIn(Work)).Select(Path.GetFileName));
    }

    [Fact]
    public void Writing_one_members_files_and_replacing_its_skills_and_copies_neither_overwrites_nor_removes_a_siblings()
    {
        SessionFolder first = SessionFolder.OfMember(2, 1, "adversarial-review");
        SessionFolder second = SessionFolder.OfMember(2, 2, "conformance-review");
        foreach (SessionFolder folder in new[] { first, second })
        {
            SessionFiles.WriteInputs(Work, folder, parcel, SoftwareTypes.Task, folder.RelativePath);
            SessionFiles.Write(Work, folder.PersonaFile, folder.RelativePath);
            SessionFiles.WriteSkills(Work, folder, [new SessionSkill("greet", "docs", WriteSkill("greet"))]);
            SessionFiles.WriteSessionSources(Work, folder, Given());
        }

        string[] before = Snapshot(second);

        // the first member writes everything again, with other skills and no copy at all
        SessionFiles.WriteInputs(Work, first, parcel, SoftwareTypes.Task, "again");
        SessionFiles.Write(Work, first.PersonaFile, "again");
        SessionFiles.WriteSkills(Work, first, [new SessionSkill("check", "lint", WriteSkill("check"))]);
        SessionFiles.WriteSessionSources(Work, first, new Dictionary<int, KeptSessionRead>());

        Assert.Equal(before, Snapshot(second));
        Assert.Equal(["check"], Directory.EnumerateDirectories(first.SkillsRootIn(Work)).Select(Path.GetFileName));
        Assert.False(Directory.Exists(first.SessionSourcesRootIn(Work)));
        Assert.Equal("again", File.ReadAllText(Path.Combine(first.PathIn(Work), "prompt.md")));
    }

    [Fact]
    public void A_group_visit_clears_the_copies_of_every_earlier_visit_and_of_a_lone_step_and_keeps_its_own_members()
    {
        SessionFolder earlier = SessionFolder.OfMember(2, 1, "adversarial-review");
        SessionFolder sibling = SessionFolder.OfMember(5, 2, "conformance-review");
        SessionFiles.WriteSessionSources(Work, SessionFolder.Root, Given());
        SessionFiles.WriteSessionSources(Work, earlier, Given());
        SessionFiles.WriteSessionSources(Work, sibling, Given());
        File.WriteAllText(Path.Combine(SessionFolder.MembersRootIn(Work), "stray"), "left by a session");

        SessionFiles.ClearForGroupVisit(Work, visit: 5);

        Assert.False(Directory.Exists(SessionFolder.Root.SessionSourcesRootIn(Work)));
        Assert.False(Directory.Exists(earlier.PathIn(Work)));
        Assert.Equal(["5"], Directory.EnumerateFileSystemEntries(SessionFolder.MembersRootIn(Work)).Select(Path.GetFileName));
        Assert.Equal(Kept, File.ReadAllBytes(Path.Combine(Work, sibling.SessionPromptFileOf(1))));
    }

    [Fact]
    public void A_lone_steps_spawn_leaves_no_members_copy_anywhere_under_coanda()
    {
        SessionFolder member = SessionFolder.OfMember(2, 1, "adversarial-review");
        SessionFiles.WriteSessionSources(Work, member, Given());

        SessionFiles.WriteSessionSources(Work, SessionFolder.Root, new Dictionary<int, KeptSessionRead>());

        Assert.False(Directory.Exists(SessionFolder.MembersRootIn(Work)));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(Work, ".coanda"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_link_a_session_left_in_place_of_a_folder_on_a_members_path_is_replaced_never_written_through()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Creating a link there needs a privilege the test runner may not hold.
        }

        string outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(Path.Combine(Work, ".coanda"));
        Directory.CreateSymbolicLink(SessionFolder.MembersRootIn(Work), outside);
        SessionFolder member = SessionFolder.OfMember(1, 1, "adversarial-review");

        SessionFiles.WriteInputs(Work, member, parcel, SoftwareTypes.Task, "context");

        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        Assert.Null(new DirectoryInfo(SessionFolder.MembersRootIn(Work)).LinkTarget);
        Assert.Equal("context", File.ReadAllText(Path.Combine(member.PathIn(Work), "prompt.md")));
    }

    [Theory]
    [InlineData(null, ".coanda")]
    [InlineData(".coanda", ".coanda")]
    [InlineData(".coanda/members/12/3-conformance-review", ".coanda/members/12/3-conformance-review")]
    [InlineData("../outside", null)]
    [InlineData(".coanda/members/1/../../../outside", null)]
    [InlineData("/etc", null)]
    [InlineData(".coanda/members/0/1-x", null)]
    [InlineData(".coanda/members/1/1-X", null)]
    [InlineData(".coanda/skills", null)]
    public void A_sessions_record_names_its_folder_by_its_path_and_one_no_spawn_gives_reads_as_none(string? recorded, string? folder) =>
        Assert.Equal(folder, SessionFolder.FromRecord(recorded)?.RelativePath);

    [Fact]
    public void A_session_source_line_names_the_copy_in_the_members_own_folder()
    {
        SessionFolder member = SessionFolder.OfMember(2, 1, "adversarial-review");
        FlowStep step = new() { Name = "read", Agent = "reader", Sources = [new FlowSource { Session = new SessionSource { FlowRunField = "flow-run", StepField = "step" } }] };
        SourceReads reads = SourceReads.None with { Sessions = Given(), Folder = member };

        string context = ContextAssembler.Assemble(parcel, step, [], reads);

        Assert.Contains($"is given at {member.SessionPromptFileOf(1)}", context, StringComparison.Ordinal);
        Assert.Contains(".coanda/members/2/1-adversarial-review/sessions/source-1.prompt", context, StringComparison.Ordinal);
    }

    private static Dictionary<int, KeptSessionRead> Given() => new()
    {
        [1] = new KeptSessionRead.Answered(Guid.Empty, "act", 1, new KeptFile(KeptFileState.Given, "h", Kept), new KeptFile(KeptFileState.NoHash, null)),
    };

    private string WriteSkill(string name)
    {
        string folder = Path.Combine(root, "modules", Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SKILL.md"), $"The {name} skill.");
        return folder;
    }

    private string[] Snapshot(SessionFolder folder) => Snapshot(folder.PathIn(Work));

    /// <summary>Every file under <paramref name="path"/>, by its path under it, with its content.</summary>
    private static string[] Snapshot(string path) =>
        Directory.Exists(path)
            ? [.. Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(file => $"{Path.GetRelativePath(path, file)}={File.ReadAllText(file)}")]
            : [];
}
