using System.Text.Json;
using Coanda.Tests.Sdk;

namespace Coanda.Tests.Vocabulary;

/// <summary>
/// The boundary rule's vocabulary test: Core, the daemon, the CLI, and the whole SDK name no domain noun, and
/// no module bundled under src by the name its module.json gives it, except where an entry of
/// <see cref="Allowed"/> allows it. Every entry names its file, the nouns or module names it allows there, and
/// its reason. A domain-sense entry is a recorded exception with the condition that
/// ends it; an other-sense entry names the one declared name or literal it allows, which renaming would
/// change a stored shape, a module API document, hashed definition content, or a name Coanda does not own.
/// </summary>
public sealed class EngineVocabularyTests
{
    /// <summary>The folders searched, from the repository's root.</summary>
    private static readonly string[] Searched = ["src/Coanda.Core", "src/Coanda.Daemon", "src/Coanda.Cli", "src/Coanda.Sdk"];

    /// <summary>The one file in which the host composes the modules, which plan section 2.3 lets name a module and which is not engine code.</summary>
    private const string CompositionFile = "src/Coanda.Cli/ModuleComposition.cs";

    private static readonly AllowedUse[] Allowed =
    [
        AllowedUse.DomainSense(
            "src/Coanda.Daemon/SystemSteps/UnprefixedSoftwareSteps.cs",
            ["worktree", "merge", "rebase", "pr", "software"],
            "It maps the software module's five earlier unprefixed step names (plan section 3.2 item 7, ruling 2), because a stored flow keeps its content and its hash.",
            "It ends when no stored flow version in a live node home names a software step without the module's prefix."),
        AllowedUse.DomainSense(
            "src/Coanda.Core/Agents/NameOnlyAnswerSchemas.cs",
            ["build", "review", "fix", "discovery"],
            "It keeps the four answer schemas agents named before an agent carried its answer schema as content (plan section 3.2 item 8, ruling 2).",
            "It ends when no stored agent version in a live node home names one of the four answer schemas without carrying its content."),
        AllowedUse.DomainSense(
            "src/Coanda.Daemon/Store/EarlierShapes.cs",
            ["branch", "build", "test", "checks"],
            "The members of a registration stored before repos, and the stored event type that set a merge's required checks before module settings, which the earlier-shape check names so a home holding one is refused with a rebuild.",
            "It ends when the daemon no longer recognizes a registration from before repos, or that event, as an earlier shape.",
            NounSite.Literal,
            ["primaryBranch", "buildCommand", "testCommand", "project_required_checks_set"]),
        AllowedUse.OtherSense(
            "src/Coanda.Daemon/Store/RecordExportFile.cs",
            ["build"],
            NounSite.DeclaredName,
            ["Build"],
            "The version of coa that wrote an export: a member of the record export file's format, which renaming would change."),
        AllowedUse.OtherSense(
            "src/Coanda.Sdk/Contract/ApprovalRecord.cs",
            ["review"],
            NounSite.DeclaredName,
            ["ReviewId"],
            "The member that carries reviewId in schemas/module/v1/approval.schema.json, a module API document."),
        AllowedUse.OtherSense(
            "src/Coanda.Daemon/Executors/ClaudeCode/ShellWords.cs",
            ["test"],
            NounSite.Literal,
            ["test"],
            "The shell builtin test, a name Coanda does not own."),
        AllowedUse.OtherSense(
            "src/Coanda.Sdk/Repositories/Git.cs",
            ["test"],
            NounSite.Literal,
            ["GIT_TEST_COMMIT_GRAPH"],
            "The environment variable git reads to force its commit-graph on, which every git command is given as 0: a name Coanda does not own."),
        AllowedUse.OtherSense(
            "src/Coanda.Daemon/Executors/ClaudeCode/ShellWords.cs",
            ["eval"],
            NounSite.Literal,
            ["eval"],
            "The shell builtin eval, a name Coanda does not own."),
        AllowedUse.OtherSense(
            "src/Coanda.Daemon/Executors/ClaudeCode/DetachedProcess.cs",
            ["thread"],
            NounSite.DeclaredName,
            ["InitializeProcThreadAttributeList", "UpdateProcThreadAttribute", "DeleteProcThreadAttributeList"],
            "Three kernel32 functions, declared under their Win32 names so the import binds to them by name: names Coanda does not own."),
        AllowedUse.OtherSense(
            "src/Coanda.Daemon/Executors/ClaudeCode/DetachedProcess.cs",
            ["thread"],
            NounSite.DeclaredName,
            ["hThread", "dwThreadId"],
            "Members of Win32's PROCESS_INFORMATION, kept under the names the documented structure gives them: names Coanda does not own."),
        AllowedUse.OtherSense(
            "src/Coanda.Daemon/Executors/ClaudeCode/ClaudeCodeInvocation.cs",
            ["pr"],
            NounSite.Literal,
            ["pr"],
            "The pr key of Claude Code's attribution setting, a name Coanda does not own."),
    ];

    /// <summary>
    /// The one bundled module whose name the search does not look for, with its reason: a recorded exception,
    /// since the module's name is ruled and the word was the engine's own before the module existed.
    /// </summary>
    private static readonly (string Name, string Reason) SkippedModuleName =
        ("record", "The record module (src/Coanda.Modules.Record) is named record, and record is the engine's own word: the node's record, coa record export and rebuild, and the identifiers and messages that name them.");

    /// <summary>The name of every module whose module.json lies under src, read once, less <see cref="SkippedModuleName"/>.</summary>
    private static readonly Lazy<string[]> ModuleNames = new(ReadModuleNames);

    [Fact]
    public void The_engine_names_no_domain_noun_that_no_entry_allows()
    {
        string[] unallowed = [.. EngineHits().Where(hit => !Allowed.Any(entry => entry.Allows(hit))).Select(hit => hit.ToString())];

        Assert.True(unallowed.Length == 0, $"The engine names a domain noun no entry allows:\n{string.Join("\n", unallowed)}");
    }

    [Fact]
    public void Every_entry_allows_only_what_the_search_still_finds_in_its_file()
    {
        NounHit[] hits = [.. EngineHits()];
        List<string> stale = [];
        foreach (AllowedUse entry in Allowed)
        {
            NounHit[] allowed = [.. hits.Where(entry.Allows)];
            stale.AddRange(entry.Nouns.Where(noun => !allowed.Any(hit => hit.Noun == noun)).Select(noun => $"{entry.File} allows '{noun}', which the search no longer finds there."));
            stale.AddRange((entry.Texts ?? []).Where(text => !allowed.Any(hit => hit.Text == text)).Select(text => $"{entry.File} names \"{text}\", which the search no longer finds there."));
        }

        Assert.True(stale.Count == 0, string.Join("\n", stale));
    }

    [Fact]
    public void Exactly_three_entries_allow_a_domain_noun_in_its_domains_sense_and_each_says_when_it_ends()
    {
        AllowedUse[] domain = [.. Allowed.Where(entry => entry.Ends is not null)];

        Assert.Equal(
            ["src/Coanda.Core/Agents/NameOnlyAnswerSchemas.cs", "src/Coanda.Daemon/Store/EarlierShapes.cs", "src/Coanda.Daemon/SystemSteps/UnprefixedSoftwareSteps.cs"],
            domain.Select(entry => entry.File).Order(StringComparer.Ordinal));
        Assert.All(domain, entry => Assert.StartsWith("It ends when ", entry.Ends, StringComparison.Ordinal));
    }

    [Fact]
    public void Every_other_entry_names_the_declared_name_or_literal_it_allows()
    {
        Assert.All(
            Allowed.Where(entry => entry.Ends is null),
            entry => Assert.True(entry.Texts is { Count: > 0 }, $"{entry.File} allows a noun in another sense without naming the name or literal it allows."));
    }

    [Fact]
    public void An_entry_that_names_its_texts_allows_them_at_its_site_alone()
    {
        Assert.All(Allowed.Where(entry => entry.Texts is not null), entry =>
        {
            NounSite site = Assert.IsType<NounSite>(entry.Site);
            NounSite other = site == NounSite.Literal
                ? NounSite.DeclaredName
                : NounSite.Literal;
            Assert.All(entry.Texts ?? [], text => Assert.All(entry.Nouns, noun =>
            {
                Assert.True(entry.Allows(new NounHit(entry.File, 1, noun, site, text)), $"{entry.File} does not allow '{noun}' in \"{text}\" at its own site.");
                Assert.False(entry.Allows(new NounHit(entry.File, 1, noun, other, text)), $"{entry.File} allows '{noun}' in \"{text}\" at a site it does not name.");
            }));
        });
    }

    [Fact]
    public void A_literal_naming_a_module_read_from_its_module_json_is_reported()
    {
        Assert.All(ModuleNames.Value, name =>
        {
            string source = $"static class C\n{{\n    const string Said = \"switch on {name} first\";\n}}\n";

            NounHit hit = Assert.Single(DomainNounMatcher.Find("src/Sample.cs", source, ModuleNames.Value), hit => hit.Noun == name);
            Assert.Equal(new NounHit("src/Sample.cs", 3, name, NounSite.Literal, $"switch on {name} first"), hit);
        });
    }

    [Fact]
    public void Every_entry_names_a_listed_noun_and_a_reason()
    {
        string[] listed = [.. DomainNounMatcher.NounList, .. ModuleNames.Value];
        Assert.All(Allowed, entry =>
        {
            Assert.NotEmpty(entry.Nouns);
            Assert.All(entry.Nouns, noun => Assert.Contains(noun, listed));
            Assert.False(string.IsNullOrWhiteSpace(entry.Reason));
        });
    }

    /// <summary>Every hit in every searched file, failing on the first file that parses with an error.</summary>
    private static IEnumerable<NounHit> EngineHits()
    {
        foreach (string file in SearchedFiles())
        {
            foreach (NounHit hit in DomainNounMatcher.Find(file, File.ReadAllText(RepositoryFiles.PathOf(file)), ModuleNames.Value))
            {
                yield return hit;
            }
        }
    }

    /// <summary>The searched files, each as its path from the repository's root with forward slashes.</summary>
    private static string[] SearchedFiles()
    {
        string[] files =
        [
            .. Searched.SelectMany(folder =>
            {
                string root = RepositoryFiles.PathOf(folder);
                return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).Where(file => !IsBuildOutput(root, file));
            })
            .Select(file => Path.GetRelativePath(RepositoryFiles.Root, file).Replace('\\', '/'))
            .Where(file => file != CompositionFile)
            .Order(StringComparer.Ordinal),
        ];

        Assert.NotEmpty(files);
        return files;
    }

    private static bool IsBuildOutput(string folder, string file)
    {
        string first = Path.GetRelativePath(folder, file).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return first is "bin" or "obj";
    }

    /// <summary>
    /// The name of every module whose module.json lies under src outside a project's build output, but for
    /// <see cref="SkippedModuleName"/>, failing when there is none, since a search for no module's name would
    /// pass whatever the engine names, and failing when no module.json names the skipped module any longer,
    /// since the exception would then skip nothing.
    /// </summary>
    private static string[] ReadModuleNames()
    {
        string src = RepositoryFiles.PathOf("src");
        string[] read =
        [
            .. Directory.EnumerateFiles(src, "module.json", SearchOption.AllDirectories)
                .Where(file => !Path.GetRelativePath(src, file).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj"))
                .Select(NameOf)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];

        Assert.True(
            read.Contains(SkippedModuleName.Name, StringComparer.Ordinal),
            $"No module.json under src names the module '{SkippedModuleName.Name}', so its exception skips nothing and should go.");
        string[] names = [.. read.Where(name => name != SkippedModuleName.Name)];
        Assert.True(names.Length > 0, "No module.json under src names a module, so the search for a module's name would find nothing.");
        return names;
    }

    private static string NameOf(string moduleJson)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(moduleJson));
        return document.RootElement.TryGetProperty("name", out JsonElement name) && name.GetString() is { Length: > 0 } text
            ? text
            : throw new InvalidOperationException($"{moduleJson} names no module.");
    }

    /// <summary>
    /// One entry of the list. <see cref="Texts"/>, when it is set, is the declared names or literal texts the
    /// entry allows its nouns in, and <see cref="Site"/> says which of the two they are, so a declared name and a
    /// literal spelled alike are not both allowed; when <see cref="Texts"/> is null the entry allows its nouns
    /// anywhere in its file, which only a domain-sense entry may do. <see cref="Ends"/> is set on a domain-sense
    /// entry alone.
    /// </summary>
    private sealed record AllowedUse(string File, IReadOnlyList<string> Nouns, NounSite? Site, IReadOnlyList<string>? Texts, string Reason, string? Ends)
    {
        public static AllowedUse DomainSense(string file, string[] nouns, string reason, string ends) =>
            new(file, nouns, Site: null, Texts: null, reason, ends);

        public static AllowedUse DomainSense(string file, string[] nouns, string reason, string ends, NounSite site, string[] texts) =>
            new(file, nouns, site, texts, reason, ends);

        public static AllowedUse OtherSense(string file, string[] nouns, NounSite site, string[] texts, string reason) =>
            new(file, nouns, site, texts, reason, Ends: null);

        public bool Allows(NounHit hit) =>
            hit.File == File
                && Nouns.Contains(hit.Noun, StringComparer.Ordinal)
                && (Texts is null || (hit.Site == Site && Texts.Contains(hit.Text, StringComparer.Ordinal)));
    }
}
