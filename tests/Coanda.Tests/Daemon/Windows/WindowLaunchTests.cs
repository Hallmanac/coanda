using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.Definitions.Events;
using Coanda.Core.Registry;
using Coanda.Daemon;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Executors.ClaudeCode;
using Coanda.Daemon.Store;
using Coanda.Daemon.Windows;
using Coanda.Modules.Software;
using Fisher;

namespace Coanda.Tests.Daemon.Windows;

/// <summary>
/// The window's launch from its stored recipe, with no daemon and no claude process: which agent a project
/// resolves as its recipe and the refusals when it resolves none, the recipes the line cannot start, the
/// persona file, the tools, and the words of the line.
/// </summary>
public sealed class WindowLaunchTests : IAsyncLifetime
{
    private const string Alpha = "alpha";
    private const string Beta = "beta";
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly TemporaryHome temp = new();
    private IDocumentStore store = null!;
    private WindowService windows = null!;
    private DefinitionService definitions = null!;

    /// <summary>A recipe named <see cref="WindowLaunch.AgentName"/> holding only the read and search tools.</summary>
    public static AgentDefinition Recipe { get; } = SoftwareAgents.Fix with
    {
        Name = WindowLaunch.AgentName,
        Persona = SoftwareAgents.Fix.Persona with { Role = "The operator's window onto the project." },
        Model = new ModelSpec(ClaudeCodeInvocation.Vendor, "opus[1m]", "high"),
        Tools = [ToolCatalog.Read, ToolCatalog.Search],
        Skills = [],
        Confined = false,
    };

    public async Task InitializeAsync()
    {
        store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        await RegisteredProjects.AddAsync(store, Alpha, None);
        await RegisteredProjects.AddAsync(store, Beta, None);
        windows = new WindowService(store, TimeProvider.System);
        definitions = new DefinitionService(store, TimeProvider.System, systemSteps: ShippedSystemSteps.Names);
    }

    public async Task DisposeAsync()
    {
        await store.DisposeAsync();
        temp.Dispose();
    }

    /// <summary>Drafts <paramref name="agent"/> in <paramref name="scope"/>, publishing it unless <paramref name="publish"/> is false.</summary>
    public static async Task<Definition> RecordAsync(
        DefinitionService definitions, AgentDefinition agent, DefinitionScope scope, string? project, bool publish, CancellationToken cancellationToken)
    {
        Definition draft = await definitions.DraftAsync(
            Principal.LocalOwner, DefinitionKind.Agent, scope, project, agent.Name, AgentDefinition.CanonicalJson(agent), agent.Hash, null, cancellationToken);
        return publish
            ? await definitions.PublishAsync(Principal.LocalOwner, project, draft.Id, cancellationToken)
            : draft;
    }

    [Fact]
    public async Task A_project_resolves_its_own_recipe_ahead_of_the_owners_and_the_owners_ahead_of_a_modules()
    {
        AgentDefinition fromModule = Recipe with { Persona = Recipe.Persona with { Role = "The module's window." } };
        await using (IDocumentSession session = store.LightweightSession(Tenants.Node))
        {
            Guid id = Ids.New();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            session.Events.StartStream<Definition>(
                id,
                new DefinitionDrafted(id, DefinitionKind.Agent, fromModule.Name, DefinitionScope.Module, null, 1,
                    AgentDefinition.CanonicalJson(fromModule), fromModule.Hash, null, "software", now, SoftwareSteps.Module, "1.0.0"),
                new DefinitionPublished(id, "software", now));
            await session.SaveChangesAsync(None);
        }

        WindowRecipe module = await windows.RecipeAsync(Principal.LocalOwner, Alpha, definitions, None);
        Assert.Equal((Alpha, DefinitionScope.Module, SoftwareSteps.Module, fromModule.Hash), (module.Project, module.Agent.Scope, module.Agent.Module, module.Agent.ContentHash));

        AgentDefinition fromOwner = Recipe with { Persona = Recipe.Persona with { Role = "The owner's window." } };
        await RecordAsync(definitions, fromOwner, DefinitionScope.Owner, null, publish: true, None);
        WindowRecipe owner = await windows.RecipeAsync(Principal.LocalOwner, Alpha, definitions, None);
        Assert.Equal((DefinitionScope.Owner, fromOwner.Hash), (owner.Agent.Scope, owner.Agent.ContentHash));

        await RecordAsync(definitions, Recipe, DefinitionScope.Project, Alpha, publish: true, None);
        WindowRecipe own = await windows.RecipeAsync(Principal.LocalOwner, Alpha, definitions, None);
        Assert.Equal((DefinitionScope.Project, Recipe.Hash, 1), (own.Agent.Scope, own.Agent.ContentHash, own.Agent.VersionNumber));
        Assert.Equal(fromOwner.Hash, (await windows.RecipeAsync(Principal.LocalOwner, Beta, definitions, None)).Agent.ContentHash);
    }

    [Fact]
    public async Task A_project_with_no_published_window_agent_is_refused_with_how_one_comes_to_govern_it()
    {
        DomainException none = await Assert.ThrowsAsync<DomainException>(() => windows.RecipeAsync(Principal.LocalOwner, Alpha, definitions, None));
        Assert.Equal(WindowLaunch.NoRecipe(Alpha), none.Message);
        Assert.Contains("No published agent named 'window' governs project 'alpha'", none.Message, StringComparison.Ordinal);
        Assert.Contains("coa definition publish", none.Message, StringComparison.Ordinal);
        Assert.Contains("a module that ships one is switched on", none.Message, StringComparison.Ordinal);

        Definition draft = await RecordAsync(definitions, Recipe, DefinitionScope.Project, Alpha, publish: false, None);
        DomainException drafted = await Assert.ThrowsAsync<DomainException>(() => windows.RecipeAsync(Principal.LocalOwner, Alpha, definitions, None));
        Assert.Equal(WindowLaunch.NoRecipe(Alpha), drafted.Message);

        await definitions.PublishAsync(Principal.LocalOwner, Alpha, draft.Id, None);
        Assert.Equal(Recipe.Hash, (await windows.RecipeAsync(Principal.LocalOwner, Alpha, definitions, None)).Agent.ContentHash);

        await definitions.RetireAsync(Principal.LocalOwner, Alpha, draft.Id, None);
        DomainException retired = await Assert.ThrowsAsync<DomainException>(() => windows.RecipeAsync(Principal.LocalOwner, Alpha, definitions, None));
        Assert.Equal(WindowLaunch.NoRecipe(Alpha), retired.Message);
    }

    [Fact]
    public async Task The_recipe_is_refused_by_the_role_check_for_anyone_but_a_person_and_for_an_unregistered_project()
    {
        await RecordAsync(definitions, Recipe, DefinitionScope.Project, Alpha, publish: true, None);
        Principal[] notPeople =
        [
            Principal.ForSession(new SessionBinding(Alpha, Ids.New(), Ids.New())),
            Principal.ForModule(SoftwareSteps.Module),
            new Principal("deliver-to-window", Role.Agent),
        ];
        foreach (Principal principal in notPeople)
        {
            DomainException refused = await Assert.ThrowsAsync<DomainException>(() => windows.RecipeAsync(principal, Alpha, definitions, None));
            Assert.Equal($"'window.launch' is not open to the {principal.Role} role.", refused.Message);
        }

        Assert.Equal(Recipe.Hash, (await windows.RecipeAsync(new Principal("member", Role.Member), Alpha, definitions, None)).Agent.ContentHash);
        DomainException unregistered = await Assert.ThrowsAsync<DomainException>(() => windows.RecipeAsync(Principal.LocalOwner, "gamma", definitions, None));
        Assert.Contains("'gamma' is not registered", unregistered.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_recipe_of_another_vendor_a_model_or_effort_that_is_not_a_plain_token_or_a_confined_one_is_refused_with_its_reason()
    {
        WindowLaunch.Require(Recipe, 1);

        DomainException vendor = Assert.Throws<DomainException>(() => WindowLaunch.Require(Recipe with { Model = Recipe.Model with { Vendor = "other" } }, 2));
        Assert.Equal(
            "Agent 'window' version 2 names the vendor 'other', and a window is launched only from a recipe of the vendor 'claude-code', so no launch line was printed.",
            vendor.Message);

        DomainException model = Assert.Throws<DomainException>(() => WindowLaunch.Require(Recipe with { Model = Recipe.Model with { Model = "opus --dangerously" } }, 1));
        Assert.Contains("names the model 'opus --dangerously', which is not a plain token", model.Message, StringComparison.Ordinal);
        Assert.EndsWith("so no launch line was printed.", model.Message, StringComparison.Ordinal);

        DomainException effort = Assert.Throws<DomainException>(() => WindowLaunch.Require(Recipe with { Model = Recipe.Model with { Effort = "-high" } }, 1));
        Assert.Contains("names the effort '-high', which is not a plain token", effort.Message, StringComparison.Ordinal);

        DomainException confined = Assert.Throws<DomainException>(() => WindowLaunch.Require(Recipe with { Confined = true }, 3));
        Assert.Equal(
            "Agent 'window' version 3 declares itself confined, and the guard that makes confinement hold is installed only for an agent step's headless session, never for a window, so no launch line was printed.",
            confined.Message);
    }

    [Fact]
    public void The_persona_file_holds_exactly_what_an_agent_steps_session_is_given_for_the_persona_with_no_skills_even_when_the_recipe_names_skills()
    {
        AgentDefinition withSkills = Recipe with { Skills = ["walk"] };
        Assert.Equal(ClaudeCodeInvocation.Persona(Recipe.Persona, []), WindowLaunch.Persona(withSkills));
        Assert.Equal(ClaudeCodeInvocation.Persona(Recipe.Persona), WindowLaunch.Persona(withSkills));
        Assert.Equal("The recipe names the skills 'walk', and the window is not given them.", WindowLaunch.SkillsNotGiven(withSkills.Skills));
    }

    [Fact]
    public void The_persona_file_is_written_owner_only_per_project_and_rewritten_on_every_launch()
    {
        string alpha = WindowLaunch.WritePersona(temp.Home, Alpha, Recipe);
        string beta = WindowLaunch.WritePersona(temp.Home, Beta, Recipe with { Persona = Recipe.Persona with { Role = "Beta's window." } });

        Assert.Equal(Path.Combine(temp.Home.Path, "windows", Alpha, "persona.md"), alpha);
        Assert.Equal(Path.Combine(temp.Home.Path, "windows", Beta, "persona.md"), beta);
        Assert.Equal(WindowLaunch.Persona(Recipe), File.ReadAllText(alpha));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(OwnerOnly.UnixMode, File.GetUnixFileMode(alpha));
            Assert.Equal(OwnerOnly.UnixDirectoryMode, File.GetUnixFileMode(Path.GetDirectoryName(alpha)!));
        }

        AgentDefinition newer = Recipe with { Persona = Recipe.Persona with { Role = "A newer window." } };
        Assert.Equal(alpha, WindowLaunch.WritePersona(temp.Home, Alpha, newer));
        Assert.Equal(WindowLaunch.Persona(newer), File.ReadAllText(alpha));
        Assert.Contains("Beta's window.", File.ReadAllText(beta), StringComparison.Ordinal);

        Assert.Throws<DomainException>(() => WindowLaunch.WritePersona(temp.Home, "../escape", Recipe));
    }

    [Fact]
    public void The_line_limits_the_session_to_the_tools_an_agent_step_gets_so_no_shell_without_the_shell_tool_and_never_a_sub_agent_tool()
    {
        string line = WindowLaunch.Line("claude", Recipe, "/home/p.md", "/home", Alpha);
        Assert.Contains("--tools 'Read,Glob,Grep'", line, StringComparison.Ordinal);
        Assert.Equal(["Read", "Glob", "Grep"], ClaudeCodeInvocation.ToolsOf(Recipe));
        Assert.DoesNotContain("Bash", line, StringComparison.Ordinal);

        AgentDefinition everything = Recipe with { Tools = [.. ToolCatalog.Names] };
        string all = WindowLaunch.Line("claude", everything, "/home/p.md", "/home", Alpha);
        Assert.Contains($"--tools '{string.Join(',', ClaudeCodeInvocation.ToolsOf(everything))}'", all, StringComparison.Ordinal);
        Assert.Contains("Bash", all, StringComparison.Ordinal);
        Assert.DoesNotContain("Agent", all, StringComparison.Ordinal);
        Assert.DoesNotContain("Task", all, StringComparison.Ordinal);
    }

    [Fact]
    public void The_line_binds_the_project_and_home_starts_an_interactive_session_and_quotes_every_value()
    {
        string line = WindowLaunch.Line("/opt/it's here/claude", Recipe, "/h o'me/windows/alpha/persona.md", "/h o'me", Alpha);

        Assert.Equal(
            "( unset COANDA_SESSION_TOKEN COANDA_SESSION_HOME CLAUDE_ENV_FILE CLAUDECODE CLAUDE_CODE_ENTRYPOINT CLAUDE_CODE_SESSION_ID "
            + "CLAUDE_CODE_MESSAGING_SOCKET CLAUDE_CODE_MESSAGING_TOKEN CLAUDE_EFFORT CLAUDE_CODE_CHILD_SESSION CLAUDE_CODE_SESSION_ATTENDED "
            + "CLAUDE_CODE_EXECPATH CLAUDE_PID AI_AGENT CLAUDE_CODE_SAFE_MODE CLAUDE_CODE_SIMPLE; "
            + "COANDA_PROJECT='alpha' COANDA_HOME='/h o'\\''me' '/opt/it'\\''s here/claude' --append-system-prompt-file '/h o'\\''me/windows/alpha/persona.md' "
            + "--model 'opus[1m]' --effort 'high' --tools 'Read,Glob,Grep' )",
            line);
        Assert.DoesNotContain(" -p", line, StringComparison.Ordinal);
        Assert.DoesNotContain("--print", line, StringComparison.Ordinal);
        Assert.DoesNotContain("--settings", line, StringComparison.Ordinal);
        Assert.DoesNotContain("--permission-mode", line, StringComparison.Ordinal);
        Assert.DoesNotContain("--setting-sources", line, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', line);
    }

    [Fact]
    public void The_line_clears_the_hook_skipping_variables_and_leaves_the_config_directory_and_the_credential_variables()
    {
        Assert.All(ClaudeCodeInvocation.HookSkippingVariables, variable => Assert.Contains(variable, WindowLaunch.ClearedVariables));
        Assert.DoesNotContain(ClaudeCodeInvocation.ConfigDirectoryVariable, WindowLaunch.ClearedVariables);
        Assert.All(ClaudeCodeInvocation.CredentialVariables, variable => Assert.DoesNotContain(variable, WindowLaunch.ClearedVariables));
    }

    [Fact]
    public void The_scope_a_recipe_resolved_from_is_named_with_the_module_when_it_is_a_modules()
    {
        Assert.Equal(
            "Launching the window of project 'alpha' from agent 'window' version 2, content hash sha256:ab, resolved from the project's own scope.",
            WindowLaunch.Provenance(Alpha, 2, "sha256:ab", DefinitionScope.Project, null));
        Assert.EndsWith("resolved from the owner's scope.", WindowLaunch.Provenance(Alpha, 1, "h", DefinitionScope.Owner, null), StringComparison.Ordinal);
        Assert.EndsWith("resolved from the module 'software'.", WindowLaunch.Provenance(Alpha, 1, "h", DefinitionScope.Module, "software"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_executable_is_the_claude_code_executors_or_claude_when_the_node_runs_another_executor()
    {
        Assert.Equal(ClaudeCodeExecutor.DefaultExecutable, WindowLaunch.ExecutableOf(new ScriptedExecutor(new Dictionary<string, IReadOnlyList<ScriptEntry>>())));
        Assert.Equal("claude", ClaudeCodeExecutor.DefaultExecutable);
    }
}
