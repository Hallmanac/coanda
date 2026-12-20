using Coanda.Core;
using Coanda.Core.Projects;
using Coanda.Core.Projects.Events;

namespace Coanda.Tests.Core;

public sealed class ProjectDeciderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Registering_records_the_trimmed_name_and_one_repo_at_the_remote_exactly_as_given()
    {
        ProjectRegistered registered = ProjectDecider.Register(" coanda ", ["git@github.com:you/Coanda.git "], null, "brian", Now);

        Assert.Equal("coanda", registered.Name);
        Assert.Equal([new ProjectRepo("coanda", "git@github.com:you/Coanda.git ")], registered.Repos);
        Assert.Equal("brian", registered.RegisteredBy);
        Assert.Equal(Now, registered.RegisteredAt);

        Project project = Project.Create(registered);
        Assert.Equal(registered.ProjectId, project.Id);
        Assert.Equal("coanda", project.Name);
        Assert.Equal(registered.Repos, project.Repos);
    }

    [Fact]
    public void Registering_with_several_remotes_records_a_repo_at_each_in_the_order_given_each_exactly_as_given()
    {
        string[] remotes = ["git@github.com:you/Site.git", "https://example.invalid/team/api", "ssh://git@example.invalid/team/docs.git/"];

        ProjectRegistered registered = ProjectDecider.Register("coanda", remotes, null, "brian", Now);

        Assert.Equal(
            [new ProjectRepo("site", remotes[0]), new ProjectRepo("api", remotes[1]), new ProjectRepo("docs", remotes[2])],
            registered.Repos);
        Assert.Equal(remotes.Select(ProjectRepo.NameOf), (registered.Repos ?? []).Select(r => r.Name));
        Assert.Equal(registered.Repos, Project.Create(registered).Repos);
    }

    public static TheoryData<string, string, string> SameName => new()
    {
        // two repositories that differ only in host
        { "git@github.com:team/site.git", "git@gitlab.example.com:team/site.git", "site" },
        // two repositories that differ only in owner
        { "https://example.invalid/one/site.git", "https://example.invalid/two/site.git", "site" },
        // one repository in two spellings: with and without a trailing .git
        { "https://example.invalid/team/site.git", "https://example.invalid/team/site", "site" },
        // one repository in two spellings: differing only in letter case
        { "git@example.invalid:team/Site.git", "git@example.invalid:team/site.git", "site" },
    };

    [Theory]
    [MemberData(nameof(SameName))]
    public void Two_remotes_naming_the_same_repo_are_refused_naming_both_remotes_and_the_name(string first, string second, string name)
    {
        DomainException exception = Assert.Throws<DomainException>(
            () => ProjectDecider.Register("coanda", ["git@example.invalid:team/other.git", first, second], null, "brian", Now));

        Assert.Equal(
            $"Project 'coanda' was given the remotes '{first}' and '{second}', which both name the repo '{name}'; a repo's clone and its settings are keyed by its name, so give each repository once, by one remote.",
            exception.Message);
    }

    [Fact]
    public void One_remote_given_twice_is_refused_naming_it_and_its_name()
    {
        DomainException exception = Assert.Throws<DomainException>(
            () => ProjectDecider.Register("coanda", ["git@example.invalid:team/site.git", "git@example.invalid:team/site.git"], null, "brian", Now));

        Assert.Equal(
            "Project 'coanda' was given the remote 'git@example.invalid:team/site.git' twice, both naming the repo 'site'; a repo's clone and its settings are keyed by its name, so give each repository once, by one remote.",
            exception.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_remote_among_several_is_refused_rather_than_dropped(string? blank)
    {
        // A request read from the wire can carry a null remote, whatever the annotations say.
        DomainException alone = Assert.Throws<DomainException>(() => ProjectDecider.Register("coanda", [blank!], null, "brian", Now));
        DomainException among = Assert.Throws<DomainException>(
            () => ProjectDecider.Register("coanda", ["https://example.invalid/a.git", blank!, "https://example.invalid/b.git"], null, "brian", Now));

        const string Rule = "Project 'coanda' was given a blank remote among its repos; name each repo's remote, or give none to register the project with no repos.";
        Assert.Equal(Rule, alone.Message);
        Assert.Equal(Rule, among.Message);
    }

    private static string CredentialsRule(string position) =>
        $"Project 'coanda' cannot be registered: the {position} remote it was given breaks the credentials rule, which refuses any remote whose text holds http:// or https://, in any letter case, anywhere in it, with an @ anywhere after that occurrence, and a URL of another scheme whose user information holds a password. A project's remotes are recorded exactly as given and replicated to every repo's remote, so give that remote without credentials and let git's credential helper supply them.";

    [Theory]
    [InlineData("https://someone:s3cr3t@github.com/team/site.git")]
    [InlineData("https://ghp_t0ken@github.com/team/site.git")]
    [InlineData("HTTP://x-access-token@example.invalid/team/site")]
    [InlineData("ssh://deploy:pa55word@example.invalid/team/site.git")]
    [InlineData("git+ssh://deploy:pa55word@example.invalid/team/site.git")]
    [InlineData("https://x-access-token:p@ss@example.invalid/team/site.git")]
    [InlineData(" https://ghp_t0ken@github.com/team/site.git")]
    [InlineData("\thttps://someone:s3cr3t@github.com/team/site.git ")]
    [InlineData("foo::https://ghp_t0ken@example.invalid/team/site.git")]
    [InlineData(" ext::ssh://deploy:pa55word@example.invalid/team/site.git")]
    [InlineData("https://someone:ab/cd@example.invalid/team/site.git")]
    [InlineData("ssh://deploy:ab/cd@example.invalid/team/site.git")]
    [InlineData("https://someone:ab#cd@example.invalid/team/site.git")]
    [InlineData("https://someone:ab?cd@example.invalid/team/site.git")]
    [InlineData("https://:ab/cd@example.invalid/team/site.git")]
    [InlineData("https://someone:ab/c@d@example.invalid/team/site@v2.git")]
    [InlineData("ssh://user:1a/cd@example.invalid/team/site.git")]
    // An http or https remote holding an @ anywhere after its :// is refused, user information or not.
    [InlineData("https://someone:12/cd@example.invalid/team/site.git")]
    [InlineData("https://someone:12/cd@example.invalid:8443/team/site.git")]
    [InlineData("https://example.invalid/team/site@v2.git")]
    [InlineData("HTTP://example.invalid/team/site.git?ref=a@b")]
    [InlineData("https://example.invalid:8443/team/site@v2.git")]
    [InlineData("https://[::1]/team/site@v2.git")]
    [InlineData("https://example.invalid:8443/team@x/site.git")]
    [InlineData("https://example.invalid:8443/team/site.git?ref=a@b.c/d")]
    [InlineData("http://localhost:3000/jane@example.com/site.git")]
    [InlineData("https://example.invalid:8443/@acme.dev/site.git")]
    [InlineData("hTTpS://example.invalid/team/site.git#a@b")]
    [InlineData(" foo::https://example.invalid/team/site@v2.git ")]
    // The text holding http:// or https:// with an @ after it is refused whatever precedes it, even when that keeps it from reading as a URL.
    [InlineData("'https://tok@host/x.git'")]
    [InlineData("\"https://user:pw@host/x.git\"")]
    [InlineData("<https://user:pw@host/x.git>")]
    [InlineData("url=https://user:pw@host/x.git")]
    [InlineData("url=HTTPS://tok@host/x.git")]
    [InlineData("\uFEFFhttps://user:pw@host/x.git")]
    [InlineData("\u200Bhttps://user:pw@host/x.git")]
    [InlineData("9p::https://tok@host/x")]
    public void A_remote_breaking_the_credentials_rule_is_refused_alone_or_among_several_naming_only_its_position(string remote)
    {
        DomainException alone = Assert.Throws<DomainException>(() => ProjectDecider.Register("coanda", [remote], null, "brian", Now));
        DomainException among = Assert.Throws<DomainException>(
            () => ProjectDecider.Register("coanda", ["git@example.invalid:team/api.git", remote], null, "brian", Now));

        Assert.Equal(CredentialsRule("first"), alone.Message);
        Assert.Equal(CredentialsRule("second"), among.Message);
        Assert.True(RemoteCredentials.Carries(remote));
    }

    [Fact]
    public void A_refusal_for_credentials_names_the_remote_s_position_and_quotes_nothing_from_any_remote()
    {
        DomainException exception = Assert.Throws<DomainException>(
            () => ProjectDecider.Register("coanda", ["git@example.invalid:team/api.git", "https://u5er:p4@ss/w0rd@example.invalid/te4m/s1te.git"], null, "brian", Now));

        Assert.Equal(CredentialsRule("second"), exception.Message);
        foreach (string part in new[] { "u5er", "p4@ss", "w0rd", "example.invalid", "te4m", "s1te", "api" })
        {
            Assert.DoesNotContain(part, exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_refusal_for_credentials_counts_the_position_among_every_remote_given_and_names_the_first_that_breaks_the_rule()
    {
        string[] remotes =
        [
            "git@example.invalid:team/a.git", "git@example.invalid:team/b.git", "git@example.invalid:team/c.git",
            "git@example.invalid:team/d.git", "git@example.invalid:team/e.git", "git@example.invalid:team/f.git",
            "git@example.invalid:team/g.git", "git@example.invalid:team/h.git", "git@example.invalid:team/i.git",
            "git@example.invalid:team/j.git", "git@example.invalid:team/k.git",
            "https://ghp_t0ken@example.invalid/team/l.git", "https://someone:s3cr3t@example.invalid/team/m.git",
        ];

        DomainException exception = Assert.Throws<DomainException>(() => ProjectDecider.Register("coanda", remotes, null, "brian", Now));

        Assert.Equal(CredentialsRule("12th"), exception.Message);
    }

    [Fact]
    public void Two_remotes_naming_the_same_repo_one_breaking_the_credentials_rule_are_refused_for_the_credentials_without_repeating_them()
    {
        DomainException exception = Assert.Throws<DomainException>(
            () => ProjectDecider.Register("coanda", ["https://example.invalid/team/site.git", "https://someone:s3cr3t@example.invalid/team/site.git"], null, "brian", Now));

        Assert.Equal(CredentialsRule("second"), exception.Message);
        Assert.DoesNotContain("s3cr3t", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("someone", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ssh://git@github.com/team/site.git")]
    [InlineData("ssh://deploy@example.invalid:2222/team/site.git")]
    [InlineData("git@github.com:team/site.git")]
    [InlineData("deploy@example.invalid:team/site.git")]
    [InlineData("https://github.com/team/site.git")]
    [InlineData(" ssh://git@github.com/team/site.git")]
    [InlineData("foo::ssh://git@example.invalid/team/site.git")]
    [InlineData("foo::https://example.invalid/team/site.git")]
    [InlineData("file:///srv/git/site.git")]
    [InlineData("file://C:/work/@team/site.git")]
    [InlineData("ssh://[2001:db8::1]/team/site@v2.git")]
    [InlineData("ssh://example.invalid:2222/jane@example.com/site.git")]
    [InlineData("/srv/git/site.git")]
    // The stated limit: another scheme's password that is all digits up to an unescaped /, ?, or # reads as a port.
    [InlineData("ssh://user:12/cd@example.invalid/team/site.git")]
    // Stated limits: another scheme's URL behind a character the rule does not read past, and a user name holding a /.
    [InlineData("'ssh://deploy:pa55word@example.invalid/team/site.git'")]
    [InlineData("ssh://us/er:pw@example.invalid/team/site.git")]
    public void A_remote_keeping_the_credentials_rule_is_registered_exactly_as_given(string remote)
    {
        ProjectRegistered registered = ProjectDecider.Register("coanda", [remote], null, "brian", Now);

        Assert.Equal(remote, Assert.Single(registered.Repos ?? []).Remote);
        Assert.False(RemoteCredentials.Carries(remote));
    }

    [Fact]
    public void A_name_that_already_has_a_record_is_refused_naming_its_repos()
    {
        Project existing = Project.Create(ProjectDecider.Register("coanda", ["https://example.invalid/a.git"], null, "brian", Now));

        DomainException exception = Assert.Throws<DomainException>(() => ProjectDecider.Register("coanda", ["https://example.invalid/b.git"], existing, "brian", Now));
        Assert.Equal("Project 'coanda' is already registered, with the repos a (https://example.invalid/a.git).", exception.Message);
    }

    [Fact]
    public void A_name_differing_from_a_registered_one_only_in_letter_case_is_refused_naming_it()
    {
        DomainException exception = Assert.Throws<DomainException>(() => ProjectDecider.Register(" Coanda ", ["https://example.invalid/b.git"], null, "brian", Now, registeredNames: ["alpha", "coanda"]));
        Assert.StartsWith("Project 'Coanda' differs from the registered project 'coanda' only in letter case", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_no_registered_one_matches_even_ignoring_case_is_registered()
    {
        Assert.Equal("coanda-two", ProjectDecider.Register("coanda-two", ["https://example.invalid/b.git"], null, "brian", Now, registeredNames: ["coanda", "Alpha"])
            .Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Registering_with_no_remote_records_the_project_with_no_repos_in_the_same_members(bool emptyList)
    {
        ProjectRegistered registered = ProjectDecider.Register(" coanda ", emptyList ? [] : null, null, "brian", Now);

        Assert.Equal("coanda", registered.Name);
        Assert.Equal([], registered.Repos ?? throw new InvalidOperationException("The registration recorded no repo list."));
        Assert.Empty(Project.Create(registered).Repos);

        using var written = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(registered, System.Text.Json.JsonSerializerOptions.Web));
        Assert.Equal(
            ["projectId", "name", "repos", "registeredBy", "registeredAt"],
            [.. written.RootElement.EnumerateObject().Select(p => p.Name)]);
        Assert.Equal(0, written.RootElement.GetProperty("repos").GetArrayLength());
    }

    [Fact]
    public void A_name_that_already_has_a_record_with_no_repos_is_refused_saying_it_has_none()
    {
        Project existing = Project.Create(ProjectDecider.Register("coanda", null, null, "brian", Now));

        DomainException exception = Assert.Throws<DomainException>(() => ProjectDecider.Register("coanda", ["https://example.invalid/b.git"], existing, "brian", Now));
        Assert.Equal("Project 'coanda' is already registered, with no repos.", exception.Message);
    }

    [Fact]
    public void The_rule_for_an_unregistered_project_shows_the_add_command_with_its_repo_optional()
    {
        Assert.Equal(
            "Project 'beta' is not registered; register it with coa project add beta [--repo <url>].",
            ProjectDecider.Unregistered("beta"));
    }

    [Theory]
    [InlineData("my project")]
    [InlineData("a;b")]
    [InlineData("-x")]
    public void The_rule_for_an_unregistered_project_whose_name_is_not_plain_gives_no_add_command(string project)
    {
        string rule = ProjectDecider.Unregistered(project);

        Assert.Equal(
            $"Project '{project}' is not registered; register it first. No coa project add command is given, because a name it would carry is not a plain name (letters, digits, hyphens, and underscores, not starting with a hyphen).",
            rule);
        Assert.DoesNotContain($"add {project}", rule, StringComparison.Ordinal);
        Assert.DoesNotContain("--repo", rule, StringComparison.Ordinal);
    }

    [Fact]
    public void A_registration_this_build_writes_names_no_remote_of_its_own()
    {
        ProjectRegistered registered = ProjectDecider.Register("coanda", ["https://example.invalid/a.git"], null, "brian", Now);

        string written = System.Text.Json.JsonSerializer.Serialize(registered, System.Text.Json.JsonSerializerOptions.Web);

        Assert.DoesNotContain("\"remote\":null", written, StringComparison.Ordinal);
        Assert.Contains("\"repos\":[{\"name\":\"a\",\"remote\":\"https://example.invalid/a.git\"}]", written, StringComparison.Ordinal);
    }

    [Fact]
    public void A_blank_name_is_refused()
    {
        DomainException exception = Assert.Throws<DomainException>(() => ProjectDecider.Register(" ", ["https://example.invalid/a.git"], null, "brian", Now));
        Assert.StartsWith("A project name is required", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Switching_modules_on_records_each_once_in_ordinal_order_and_replaces_the_set()
    {
        Project project = Project.Create(ProjectDecider.Register("coanda", ["https://example.invalid/a.git"], null, "brian", Now));

        ProjectModulesSet set = ProjectDecider.SetModules("coanda", project, ["software", "mail", "software"], "brian", Now);
        project.Apply(set);

        Assert.Equal(project.Id, set.ProjectId);
        Assert.Equal("coanda", set.Project);
        Assert.Equal(["mail", "software"], set.Modules);
        Assert.Equal("brian", set.SetBy);
        Assert.Equal(Now, set.SetAt);
        Assert.Equal(["mail", "software"], project.Modules);
        Assert.True(project.IsSwitchedOn("software"));
        Assert.False(project.IsSwitchedOn("Software"));

        project.Apply(ProjectDecider.SetModules("coanda", project, [], "brian", Now));
        Assert.Empty(project.Modules);
        Assert.False(project.IsSwitchedOn("software"));
    }

    [Fact]
    public void Switching_on_a_module_that_is_not_a_module_name_or_in_an_unregistered_project_is_refused()
    {
        Project project = Project.Create(ProjectDecider.Register("coanda", ["https://example.invalid/a.git"], null, "brian", Now));

        DomainException notPlain = Assert.Throws<DomainException>(() => ProjectDecider.SetModules("coanda", project, ["software/build"], "brian", Now));
        DomainException unregistered = Assert.Throws<DomainException>(() => ProjectDecider.SetModules("other", null, ["software"], "brian", Now));

        Assert.Equal(
            "Project 'coanda' was given 'software/build' as a module to switch on; a module's name is lowercase letters and digits in runs joined by single hyphens.",
            notPlain.Message);
        Assert.Equal(ProjectDecider.Unregistered("other"), unregistered.Message);
    }
}
