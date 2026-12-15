using System.Text.Json;
using Coanda.Core.Modules.Events;
using Coanda.Core.Modules;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Parcels;
using Coanda.Core.Projects.Events;
using Coanda.Core.Projects;
using Coanda.Core.Registry;
using Coanda.Core;
using Coanda.Daemon;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Modules;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Projects;
using Coanda.Daemon.Store;
using Coanda.Modules.Software;
using Coanda.Sdk.Commands;
using Coanda.Sdk.Contract;
using Coanda.Tests.Daemon.Commands;
using Fisher;
using JasperFx.Events.Documents;
using JasperFx.Events;
using Microsoft.Extensions.Logging.Abstractions;

namespace Coanda.Tests.Daemon;

public sealed class ProjectServiceTests
{
    private const string Remote = "git@github.com:you/coanda.git";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly Principal Owner = Principal.LocalOwner;

    [Fact]
    public async Task An_added_project_shows_and_lists_with_its_repo_and_survives_reopening_the_store()
    {
        using var temp = new TemporaryHome();
        await using (IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath))
        {
            Project added = await ProjectServices.Software(store, TimeProvider.System).AddAsync(Owner, " coanda ", [Remote], [], None);
            Assert.Equal("coanda", added.Name);
            Assert.Equal(Owner.Id, added.RegisteredBy);
        }

        await using IDocumentStore reopened = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var projects = ProjectServices.Software(reopened, TimeProvider.System);

        Project? shown = await projects.ShowAsync(Owner, "coanda", None);
        Assert.NotNull(shown);
        Assert.Equal("coanda", shown.Name);
        Assert.Equal([new ProjectRepo("coanda", Remote)], shown.Repos);

        // names are compared after trimming
        Assert.NotNull(await projects.ShowAsync(Owner, "  coanda", None));
        // no case folding is applied
        Assert.Null(await projects.ShowAsync(Owner, "Coanda", None));
        Assert.Null(await projects.ShowAsync(Owner, "other", None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_project_added_with_no_remote_is_recorded_with_no_repos_and_the_default_modules_and_no_clone_is_made(bool emptyList)
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var runner = new ScriptedCommandRunner();
        var projects = new ProjectService(
            store,
            TimeProvider.System,
            new CredentialProfiles([]),
            ModuleSettingsSchemas.None,
            ProjectServices.Defaults,
            new RepoClones(store, temp.Home, runner, NullLogger<RepoClones>.Instance));

        Project added = await projects.AddAsync(Owner, "coanda", emptyList ? [] : null, [], None);

        Assert.Empty(added.Repos);
        Assert.Equal(ProjectServices.Defaults.Names, added.Modules);
        Project shown = await projects.ShowAsync(Owner, "coanda", None) ?? throw new InvalidOperationException("The project was not recorded.");
        Assert.Empty(shown.Repos);
        Assert.Equal(ProjectServices.Defaults.Names, shown.Modules);
        Assert.Empty(runner.Commands);
        Assert.False(Directory.Exists(Path.GetDirectoryName(temp.Home.RepoClonePath("coanda", "coanda"))));

        DomainException again = await Assert.ThrowsAsync<DomainException>(() => projects.AddAsync(Owner, "coanda", [Remote], [], None));
        Assert.Equal("Project 'coanda' is already registered, with no repos.", again.Message);
    }

    [Fact]
    public async Task A_project_added_with_two_repos_records_both_and_has_a_bare_clone_of_each_before_the_add_returns()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        ProjectService projects = Cloning(store, temp.Home, new ProcessCommandRunner());
        string[] remotes = ["git@github.com:you/site.git", "https://example.invalid/team/API.git"];

        Project added = await projects.AddAsync(Owner, "coanda", remotes, [], None);

        Assert.Equal([new ProjectRepo("site", remotes[0]), new ProjectRepo("api", remotes[1])], added.Repos);
        Project shown = await projects.ShowAsync(Owner, "coanda", None) ?? throw new InvalidOperationException("The project was not recorded.");
        Assert.Equal(added.Repos, shown.Repos);
        foreach (ProjectRepo repo in added.Repos)
        {
            string clone = temp.Home.RepoClonePath("coanda", repo.Name);
            Assert.Equal("true", (await Transport.LedgerNode.GitAsync(clone, "rev-parse", "--is-bare-repository")).Trim());
            Assert.Equal(repo.Remote, (await Transport.LedgerNode.GitAsync(clone, "remote", "get-url", "origin")).Trim());
        }
    }

    public static TheoryData<string[], string> RefusedRemotes => new()
    {
        { ["git@github.com:one/site.git", "git@gitlab.example.com:two/site.git"], "which both name the repo 'site'" },
        { ["git@github.com:you/site.git", "git@github.com:you/site.git"], "twice" },
        { ["git@github.com:you/site.git", " "], "a blank remote" },
        { ["git@github.com:you/site.git", "https://you:s3cr3t@github.com/you/api.git"], "the second remote it was given breaks the credentials rule" },
    };

    [Theory]
    [MemberData(nameof(RefusedRemotes))]
    public async Task A_refused_registration_leaves_no_record_module_setting_or_clone_and_the_name_registers_afterwards(string[] remotes, string rule)
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var runner = new ScriptedCommandRunner();
        ProjectService projects = Cloning(store, temp.Home, runner);
        IReadOnlyList<ModuleSettingValue> settings = [RegisteredProjects.Setting(SoftwareSettings.Build, "make")];

        DomainException refused = await Assert.ThrowsAsync<DomainException>(() => projects.AddAsync(Owner, "coanda", remotes, settings, None));

        Assert.Contains(rule, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t", refused.Message, StringComparison.Ordinal);
        Assert.Empty(await projects.ListAsync(Owner, None));
        await using (IQuerySession session = store.QuerySession("coanda"))
        {
            Assert.Empty(await session.Events.QueryEventsAsync(e => e.Sequence > 0, None));
            Assert.Empty(await session.Query<ModuleSettings>().ToListAsync(None));
        }

        Assert.Empty(runner.Commands);
        Assert.False(Directory.Exists(Path.Combine(temp.Home.Path, "projects", "coanda")));

        Project added = await projects.AddAsync(Owner, "coanda", ["git@github.com:you/site.git", "git@github.com:you/api.git"], settings, None);
        Assert.Equal(["site", "api"], added.Repos.Select(r => r.Name));
        Assert.True(Directory.Exists(temp.Home.RepoClonePath("coanda", "site")));
        Assert.True(Directory.Exists(temp.Home.RepoClonePath("coanda", "api")));
    }

    [Fact]
    public async Task A_project_whose_name_differs_from_a_registered_one_only_in_letter_case_is_refused_and_not_recorded()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var projects = ProjectServices.Software(store, TimeProvider.System);
        await projects.AddAsync(Owner, "coanda", ["https://example.invalid/a.git"], [], None);

        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => projects.AddAsync(Owner, "Coanda", ["https://example.invalid/b.git"], [], None));
        Assert.StartsWith("Project 'Coanda' differs from the registered project 'coanda' only in letter case", exception.Message, StringComparison.Ordinal);

        Assert.Equal(["coanda"], (await projects.ListAsync(Owner, None)).Select(p => p.Name));
    }

    [Fact]
    public async Task The_list_holds_every_project_on_the_node_ordered_by_name_with_ordinal_comparison()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var projects = ProjectServices.Software(store, TimeProvider.System);
        await projects.AddAsync(Owner, "beta", ["https://example.invalid/beta.git"], [], None);
        await projects.AddAsync(Owner, "alpha", ["https://example.invalid/alpha.git"], [], None);
        await projects.AddAsync(Owner, "Gamma", ["https://example.invalid/gamma.git"], [], None);

        IReadOnlyList<Project> listed = await projects.ListAsync(Owner, None);

        Assert.Equal(["Gamma", "alpha", "beta"], listed.Select(p => p.Name));
        Assert.Single(listed, p => p.Name == "beta" && p.Repos.SequenceEqual([new ProjectRepo("beta", "https://example.invalid/beta.git")]));
    }

    [Fact]
    public async Task A_second_add_of_a_name_with_a_record_is_refused_even_when_it_differs_only_by_surrounding_space()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var projects = ProjectServices.Software(store, TimeProvider.System);
        await projects.AddAsync(Owner, "coanda", [Remote], [], None);

        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => projects.AddAsync(Owner, " coanda ", ["https://example.invalid/other.git"], [], None));
        Assert.StartsWith("Project 'coanda' is already registered", exception.Message, StringComparison.Ordinal);

        Assert.Equal(Remote, Assert.Single(Assert.Single(await projects.ListAsync(Owner, None)).Repos).Remote);
    }

    [Fact]
    public async Task Two_concurrent_adds_of_one_name_leave_one_record()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var projects = ProjectServices.Software(store, TimeProvider.System);

        Task<Project>[] adds =
        [
            projects.AddAsync(Owner, "coanda", ["https://example.invalid/a.git"], [], None),
            projects.AddAsync(Owner, "coanda", ["https://example.invalid/b.git"], [], None),
        ];
        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => Task.WhenAll(adds));
        Assert.Contains("already registered", exception.Message, StringComparison.Ordinal);

        Assert.Equal(1, adds.Count(a => a.IsCompletedSuccessfully));
        Assert.Single(await projects.ListAsync(Owner, None));
    }

    [Theory]
    [InlineData("", Remote, "A project name is required*")]
    [InlineData("_node", Remote, "*reserved for node-level records*")]
    [InlineData("_NODE", Remote, "*reserved for node-level records*")]
    public async Task A_blank_name_or_the_reserved_name_is_refused(string name, string remote, string rule)
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var projects = ProjectServices.Software(store, TimeProvider.System);

        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => projects.AddAsync(Owner, name, [remote], [], None));
        Assert.Matches(WildcardPattern.ToRegex(rule), exception.Message);
        Assert.Empty(await projects.ListAsync(Owner, None));
    }

    [Fact]
    public async Task A_registration_records_its_module_settings_in_the_same_save_as_the_project()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var projects = ProjectServices.Software(store, TimeProvider.System);

        Project added = await projects.AddAsync(
            Owner,
            "coanda",
            [Remote],
            [
                RegisteredProjects.Setting(SoftwareSettings.PrimaryBranch, new Dictionary<string, string> { ["coanda"] = "trunk" }),
                RegisteredProjects.Setting(SoftwareSettings.Build, "make"),
                RegisteredProjects.Setting(SoftwareSettings.Test, "make test"),
            ],
            None);

        await using IQuerySession session = store.QuerySession("coanda");
        ModuleSettings settings = Assert.Single(await session.Query<ModuleSettings>().ToListAsync(None));
        Assert.Equal(SoftwareSteps.Module, settings.Module);
        Assert.Equal(
            [(SoftwareSettings.Build, "\"make\""), (SoftwareSettings.PrimaryBranch, """{"coanda":"trunk"}"""), (SoftwareSettings.Test, "\"make test\"")],
            settings.Values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => (v.Key, v.Value)));

        // One save: the project's stream and the settings' stream are written together, at one sequence.
        IReadOnlyList<IEvent> projectEvents = await session.Events.FetchStreamAsync(added.Id, token: None);
        IReadOnlyList<IEvent> settingEvents = await session.Events.FetchStreamAsync(settings.Id, token: None);
        Assert.Equal([typeof(ProjectRegistered), typeof(ProjectModulesSet)], projectEvents.Select(e => e.Data.GetType()));
        Assert.Equal(3, settingEvents.Count);
        Assert.All(settingEvents, e => Assert.Equal(Owner.Id, ((ModuleSettingSet)e.Data).SetBy));
        Assert.Equal(projectEvents[^1].Sequence + 1, settingEvents[0].Sequence);
    }

    public static TheoryData<string, ModuleSettingValue[], string> RefusedSettings => new()
    {
        {
            "a blank build command",
            [RegisteredProjects.Setting(SoftwareSettings.PrimaryBranch, new Dictionary<string, string> { ["coanda"] = "main" }), RegisteredProjects.Setting(SoftwareSettings.Build, " ")],
            "The value given for setting 'build' of module 'software' does not meet the setting's schema: PatternMismatch at #/."
        },
        {
            "a blank test command",
            [RegisteredProjects.Setting(SoftwareSettings.Test, "")],
            "The value given for setting 'test' of module 'software' does not meet the setting's schema: PatternMismatch at #/."
        },
        {
            "a setting the module does not declare",
            [RegisteredProjects.Setting("colour", "red")],
            "Module 'software' declares no replicated setting named 'colour'; it declares 'primary-branch', 'build', 'test', 'required-checks', 'review-requesters'."
        },
        {
            "a module the registration does not switch on",
            [new ModuleSettingValue("mail", "channel", JsonSerializer.SerializeToElement("#builds"))],
            "Project 'coanda' was given a setting of module 'mail', which its registration does not switch on; a registration records the settings of the modules it switches on, 'software'."
        },
        {
            "a setting given twice",
            [RegisteredProjects.Setting(SoftwareSettings.Build, "make"), RegisteredProjects.Setting(SoftwareSettings.Build, "ninja")],
            "Project 'coanda' was given setting 'build' of module 'software' more than once; give each setting once."
        },
    };

    [Theory]
    [MemberData(nameof(RefusedSettings))]
    public async Task A_registration_whose_settings_are_refused_registers_nothing(string refused, ModuleSettingValue[] settings, string rule)
    {
        Assert.NotEmpty(refused);
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var projects = ProjectServices.Software(store, TimeProvider.System);

        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => projects.AddAsync(Owner, "coanda", [Remote], settings, None));

        Assert.Equal(rule, exception.Message);
        Assert.Empty(await projects.ListAsync(Owner, None));
        await using IQuerySession session = store.QuerySession("coanda");
        Assert.Empty(await session.Query<ModuleSettings>().ToListAsync(None));
    }

    [Fact]
    public async Task A_setting_given_to_a_registration_that_switches_on_no_module_is_refused_saying_so()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        ProjectService projects = ProjectServices.Software(store, TimeProvider.System, DefaultModules.None);

        DomainException exception = await Assert.ThrowsAsync<DomainException>(
            () => projects.AddAsync(Owner, "coanda", [Remote], RegisteredProjects.BranchOnly, None));

        Assert.Equal(
            "Project 'coanda' was given a setting of module 'software', which its registration does not switch on; a registration records the settings of the modules it switches on, and this one switches on no module.",
            exception.Message);
        Assert.Empty(await projects.ListAsync(Owner, None));

        Project added = await projects.AddAsync(Owner, "coanda", [Remote], [], None);
        Assert.Empty(added.Modules);
    }

    [Fact]
    public async Task Adding_a_project_is_refused_to_an_agent_and_showing_or_listing_is_open_to_one()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var projects = ProjectServices.Software(store, TimeProvider.System);
        var agent = new Principal("build-session", Role.Agent);
        var member = new Principal("teammate", Role.Member);

        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => projects.AddAsync(agent, "coanda", [Remote], [], None));
        Assert.Equal("'project.add' is not open to the Agent role.", exception.Message);
        DomainException exception2 = await Assert.ThrowsAsync<DomainException>(() => projects.AddAsync(member, "coanda", [Remote], [], None));
        Assert.Equal("'project.add' is not open to the Member role.", exception2.Message);

        await projects.AddAsync(Owner, "coanda", [Remote], [], None);
        Assert.NotNull(await projects.ShowAsync(agent, "coanda", None));
        Assert.Single(await projects.ListAsync(agent, None));
    }

    [Theory]
    [InlineData("task")]
    [InlineData("no-such-type")]
    public async Task A_parcel_in_a_project_with_no_record_is_refused_naming_the_project_and_coa_project_add(string type)
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var parcels = new ParcelService(store, TimeProvider.System);
        await RegisteredProjects.AddAsync(store, "alpha", None);

        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => parcels.AddAsync(Owner, " beta ", type, "Nowhere to go", null, None));
        Assert.Equal("Project 'beta' is not registered; register it with coa project add beta [--repo <url>].", exception.Message);
        Assert.Empty(await parcels.ListAsync(Owner, "beta", None));

        Assert.Equal("alpha", (await parcels.AddAsync(Owner, "alpha", "task", "Somewhere to go", null, None)).Project);
    }

    [Fact]
    public async Task A_blank_or_reserved_project_name_keeps_its_own_refusal_on_a_parcel_add()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var parcels = new ParcelService(store, TimeProvider.System);

        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => parcels.AddAsync(Owner, " ", "task", "x", null, None));
        Assert.StartsWith("A project name is required", exception.Message, StringComparison.Ordinal);
        DomainException exception2 = await Assert.ThrowsAsync<DomainException>(() => parcels.AddAsync(Owner, Tenants.Node, "task", "x", null, None));
        Assert.Contains("reserved for node-level records", exception2.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_parcel_an_unregistered_project_already_holds_still_moves_and_closes()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var parcels = new ParcelService(store, TimeProvider.System);

        // Written straight to the store, as a parcel created before projects had records was.
        ParcelCreated created = ParcelDecider.Create(SoftwareTypes.Task, GateSet.Shipped, "legacy", "From before records", null, Owner.Id, DateTimeOffset.UtcNow);
        await using (IDocumentSession session = store.LightweightSession("legacy"))
        {
            session.Events.StartStream<Parcel>(created.ParcelId, created);
            await session.SaveChangesAsync(None);
        }

        await parcels.BriefAsync(Owner, "legacy", created.ParcelId, cancellationToken: None);
        Assert.Equal("build", (await parcels.MoveAsync(Owner, "legacy", created.ParcelId, "build", None)).Stage);
        Assert.Equal("abandoned", (await parcels.CloseAsync(Owner, "legacy", created.ParcelId, "abandoned", "Never registered.", None)).Resolution);
    }

    [Theory]
    [InlineData(" bob")]
    [InlineData("bob\t")]
    [InlineData("bob\u00A0")]
    public async Task Registering_as_an_owner_with_no_record_whose_id_is_edged_with_whitespace_is_refused_and_records_nothing(string ownerId)
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        NodeOwner owner = NodeOwner.Of(temp.Home, ownerId);
        ProjectService projects = Owned(store, owner);

        DomainException refused = await Assert.ThrowsAsync<DomainException>(
            () => projects.AddAsync(new Principal(ownerId, Role.Owner), "coanda", [Remote], [], None));

        Assert.Equal($"Project 'coanda' was not registered: {NodeOwnerTests.EdgedRefusal(ownerId)}", refused.Message);
        Assert.Empty(await projects.ListAsync(Owner, None));
        Assert.Null(await ProjectService.FindAsync(store, "coanda", None));
        Assert.Equal((ownerId, false), (owner.Id, owner.Recorded));
        Assert.Null(NodeOwnerRecord.Read(temp.Home));
    }

    [Fact]
    public async Task Registering_as_an_owner_with_no_home_whose_id_is_edged_with_whitespace_is_refused()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        var owner = new NodeOwner(" bob");
        ProjectService projects = Owned(store, owner);

        await Assert.ThrowsAsync<DomainException>(() => projects.AddAsync(owner.Principal, "coanda", [Remote], [], None));

        Assert.Empty(await projects.ListAsync(Owner, None));
        Assert.False(owner.Recorded);
    }

    [Theory]
    [InlineData(" bob")]
    [InlineData("bob\t")]
    [InlineData("bob\u00A0")]
    public async Task Registering_on_a_node_whose_record_already_holds_an_id_edged_with_whitespace_is_not_refused(string ownerId)
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        NodeOwnerRecord.Write(temp.Home, ownerId);
        string written = File.ReadAllText(temp.Home.NodeOwnerPath);
        NodeOwner owner = NodeOwner.Of(temp.Home);

        Project added = await Owned(store, owner).AddAsync(owner.Principal, "coanda", [Remote], [], None);

        Assert.Equal(ownerId, added.RegisteredBy);
        Assert.Equal((ownerId, true), (owner.Id, owner.Recorded));
        Assert.Equal(written, File.ReadAllText(temp.Home.NodeOwnerPath));
    }

    [Fact]
    public async Task Registering_as_an_owner_whose_id_has_whitespace_only_inside_it_records_that_id()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        NodeOwner owner = NodeOwner.Of(temp.Home, "a b");

        Project added = await Owned(store, owner).AddAsync(owner.Principal, "coanda", [Remote], [], None);

        Assert.Equal("a b", added.RegisteredBy);
        Assert.Equal(("a b", true), (owner.Id, owner.Recorded));
        Assert.Equal("a b", NodeOwnerRecord.Read(temp.Home));
    }

    [Theory]
    [InlineData(" bob")]
    [InlineData("bob\t")]
    [InlineData("bob\u00A0")]
    public async Task The_starts_back_fill_records_nothing_for_an_owner_whose_id_is_edged_with_whitespace_and_does_not_throw(string ownerId)
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        // Registered by a service with no owner, as a node that registered before the record existed did.
        await ProjectServices.Software(store, TimeProvider.System).AddAsync(new Principal(ownerId, Role.Owner), "coanda", [Remote], [], None);
        NodeOwner owner = NodeOwner.Of(temp.Home, ownerId);

        await Owned(store, owner).RecordOwnerAsync(None);

        Assert.Equal((ownerId, false), (owner.Id, owner.Recorded));
        Assert.Null(NodeOwnerRecord.Read(temp.Home));
    }

    [Fact]
    public async Task The_starts_back_fill_records_an_owner_id_with_whitespace_only_inside_it()
    {
        using var temp = new TemporaryHome();
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        await ProjectServices.Software(store, TimeProvider.System).AddAsync(Owner, "coanda", [Remote], [], None);
        NodeOwner owner = NodeOwner.Of(temp.Home, "a b");

        await Owned(store, owner).RecordOwnerAsync(None);

        Assert.Equal(("a b", true), (owner.Id, owner.Recorded));
        Assert.Equal("a b", NodeOwnerRecord.Read(temp.Home));
    }

    /// <summary>A project service with the software module's settings schema that makes each clone of a registration on <paramref name="runner"/>.</summary>
    private static ProjectService Cloning(IDocumentStore store, NodeHome home, ICommandRunner runner) =>
        new(
            store,
            TimeProvider.System,
            new CredentialProfiles([]),
            new ModuleSettingsSchemas(new Dictionary<string, SettingsSchema> { [SoftwareSteps.Module] = SoftwareDescribe.Settings }),
            ProjectServices.Defaults,
            new RepoClones(store, home, runner, NullLogger<RepoClones>.Instance));

    /// <summary>A project service that records <paramref name="owner"/>'s id as it registers, and makes no clone.</summary>
    private static ProjectService Owned(IDocumentStore store, NodeOwner owner) =>
        new(
            store,
            TimeProvider.System,
            new CredentialProfiles([]),
            new ModuleSettingsSchemas(new Dictionary<string, SettingsSchema> { [SoftwareSteps.Module] = SoftwareDescribe.Settings }),
            ProjectServices.Defaults,
            null,
            owner);
}
