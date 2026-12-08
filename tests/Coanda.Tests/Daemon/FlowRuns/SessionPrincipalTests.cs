using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Flows;
using Coanda.Core.FlowRuns;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Store;
using Fisher;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.FlowRuns;

/// <summary>
/// An agent step's session reaches the daemon with a token of its own, which resolves to an Agent-role
/// principal bound to its flow run and launch: it may record on that flow run alone while that launch runs,
/// and stops resolving, for good, once the launch ends.
/// </summary>
public sealed class SessionPrincipalTests
{
    private const string Project = "alpha";
    private const string Other = "beta";
    private const string Single = "one-agent-step";
    private const string NoValidToken = "The call carried no valid daemon token.";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Patience = TestPatience.Bound;

    [Fact]
    public async Task A_launch_gets_a_token_that_resolves_to_its_flow_run_and_launch_and_a_session_pausing_its_own_flow_run_ends_it()
    {
        using var temp = new TemporaryHome();
        var executor = new GatedExecutor(BuildScript(Scripts.Answer("done", 1)));
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await PublishSingleAsync(daemon, Project);
        using var owner = new DaemonClient(temp.Home, sessionToken: null);
        FlowRunView flowRun = await StartSingleAsync(owner, Project, "Talks back");
        await executor.Collecting.WaitAsync(Patience);

        SessionAccess access = AccessOf(executor, flowRun.Id);
        Assert.Equal(temp.Home.Path, access.NodeHome);
        Assert.Equal(Project, access.Project);
        Guid launch = await LaunchOfAsync(daemon, Project, flowRun.Id);
        Principal? resolved = await daemon.Services.GetRequiredService<SessionTokens>().ResolveAsync(access.Token, None);
        Assert.Equal(new Principal($"session:{launch}", Role.Agent, new SessionBinding(Project, flowRun.Id, launch)), resolved);

        // A query is open to the session; its pause of its own running flow run passes and is recorded as
        // the session's, whatever principal header the client sent.
        using var session = new DaemonClient(temp.Home, access.Token);
        Assert.Equal("running", (await FlowRunDriver.ShowAsync(session, Project, flowRun.Id)).Status);
        FlowRunView paused = await FlowRunDriver.PauseAsync(session, Project, flowRun.Id, "The session asks for a person.");
        Assert.Equal("paused", paused.Status);
        Assert.Equal($"session:{launch}", Assert.Single((await EventsAsync(daemon, Project, flowRun.Id)).OfType<FlowRunPaused>()).PausedBy);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(daemon, access.Token, HttpMethod.Get, $"/flow-runs?project={Project}", null));
        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => FlowRunDriver.ShowAsync(session, Project, flowRun.Id));
        Assert.Equal(NoValidToken, exception.Message);

        // The daemon token still acts as the owner: stop is closed to the Agent role.
        await FlowRunDriver.UntilAsync(() => executor.Inner.Stops.Count == 1, "the paused agent step's session is stopped");
        await FlowRunDriver.StopAsync(owner, Project, flowRun.Id, "Taking it by hand.");
        Assert.Equal(Environment.UserName, Assert.Single((await EventsAsync(daemon, Project, flowRun.Id)).OfType<FlowRunStopped>()).StoppedBy);

        // The token is in neither the flow run's view nor any event recorded on the flow run.
        using HttpClient http = Http(daemon);
        using var show = new HttpRequestMessage(HttpMethod.Get, $"/flow-runs/{flowRun.Id}?project={Project}");
        show.Headers.Add(DaemonHost.TokenHeader, daemon.Info.Token);
        using HttpResponseMessage shown = await http.SendAsync(show, None);
        Assert.DoesNotContain(access.Token, await shown.Content.ReadAsStringAsync(None), StringComparison.Ordinal);
        foreach (object recorded in await EventsAsync(daemon, Project, flowRun.Id))
        {
            Assert.DoesNotContain(access.Token, JsonSerializer.Serialize(recorded, recorded.GetType()), StringComparison.Ordinal);
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_session_is_refused_with_its_flow_runs_rule_on_another_flow_run_another_project_and_any_start_and_nothing_is_recorded()
    {
        using var temp = new TemporaryHome();
        var executor = new GatedExecutor(BuildScript());
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await RegisteredProjects.AddAsync(daemon, Other, None);
        await PublishSingleAsync(daemon, Project);
        await PublishSingleAsync(daemon, Other);
        using var owner = new DaemonClient(temp.Home, sessionToken: null);
        FlowRunView own = await StartSingleAsync(owner, Project, "Its own");
        FlowRunView sibling = await StartSingleAsync(owner, Project, "A sibling");
        FlowRunView elsewhere = await StartSingleAsync(owner, Other, "Elsewhere");
        await FlowRunDriver.UntilAsync(() => executor.Inner.Spawns.Count == 3, "every flow run has launched its agent step");

        SessionAccess access = AccessOf(executor, own.Id);
        using var session = new DaemonClient(temp.Home, access.Token);
        string rule = $"A session's principal records only on flow run {Ids.Short(own.Id)} in project '{Project}'";

        // A spawn returning is not the end of a launch's writes: the runner records the session after
        // it, then holds at the closed gate. Count each other flow run's events only once it has settled.
        await SettledAsync(daemon, Project, sibling.Id);
        await SettledAsync(daemon, Other, elsewhere.Id);
        int siblingEvents = (await EventsAsync(daemon, Project, sibling.Id)).Count;
        int elsewhereEvents = (await EventsAsync(daemon, Other, elsewhere.Id)).Count;

        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => FlowRunDriver.PauseAsync(session, Project, sibling.Id, "Not mine."));
        Assert.StartsWith(rule, exception.Message, StringComparison.Ordinal);
        DomainException exception2 = await Assert.ThrowsAsync<DomainException>(() => FlowRunDriver.PauseAsync(session, Other, elsewhere.Id, "Not mine either."));
        Assert.StartsWith(rule, exception2.Message, StringComparison.Ordinal);
        ParcelView spare = await owner.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Never started", null), None);
        DomainException exception3 = await Assert.ThrowsAsync<DomainException>(() => FlowRunDriver.StartAsync(session, Project, spare.Id, Single));
        Assert.Matches(WildcardPattern.ToRegex(rule + "*a flow run it starts is never its own*"), exception3.Message);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await StatusAsync(daemon, access.Token, HttpMethod.Post, $"/flow-runs/{sibling.Id}/pause", new FlowRunPauseRequest(Project, "Not mine.")));

        // Every flow run recording entry a session may write refuses another flow run in the service, beside the
        // registry check; the entries a session may never write refuse it whatever flow run they name.
        FlowRunService flowRuns = daemon.Services.GetRequiredService<FlowRunService>();
        Guid launch = await LaunchOfAsync(daemon, Project, own.Id);
        Principal principal = Principal.ForSession(new SessionBinding(Project, own.Id, launch));
        JsonElement value = JsonDocument.Parse("""{"verdict":"done","summary":"no"}""").RootElement.Clone();
        string notThatFlowRun = $"*; flow run {Ids.Short(sibling.Id)} in project '{Project}' is not that flow run.";
        string notThatProject = $"*; flow run {Ids.Short(own.Id)} in project '{Other}' is not that flow run.";
        (Func<Task> Write, string Refusal)[] writes =
        [
            (() => flowRuns.RespawnAsync(principal, Project, sibling.Id, "build", None), notThatFlowRun),
            (() => flowRuns.SpawnedAsync(principal, Project, sibling.Id, "build", SoftwareAgents.Build.Hash, SoftwareAgents.Build.Model, [], None), notThatFlowRun),
            (() => flowRuns.SessionOpenedAsync(principal, Project, sibling.Id, "build", Ids.New(), None), notThatFlowRun),
            (() => flowRuns.RecordAnswerAsync(principal, Project, sibling.Id, "build", "build", Ids.New(), SoftwareAgents.Build.Hash, SoftwareAgents.Build.Model, value, Scripts.Usage(1), null, null, None), notThatFlowRun),
            (() => flowRuns.RecordUsageAsync(principal, Project, sibling.Id, "build", "build", Ids.New(), Scripts.Usage(1), None), notThatFlowRun),
            (() => flowRuns.PauseAsync(principal, Project, sibling.Id, "Not mine.", FlowRunLevers.PerformAgain("build"), None), notThatFlowRun),
            (() => flowRuns.PauseAsync(principal, Other, own.Id, "Not here.", FlowRunLevers.PerformAgain("build"), None), notThatProject),
            (() => flowRuns.FollowAsync(principal, Project, own.Id, Single, None), "*; a flow run it starts is never its own, so it starts none."),
        ];
        foreach ((Func<Task> write, string refusal) in writes)
        {
            DomainException refused = await Assert.ThrowsAsync<DomainException>(write);
            Assert.StartsWith(rule, refused.Message, StringComparison.Ordinal);
            Assert.Matches(WildcardPattern.ToRegex(refusal), refused.Message);
        }

        string bound = SessionScope.BoundRule(new SessionBinding(Project, own.Id, launch));
        (Func<Task> Write, string Refusal)[] daemonsOwn =
        [
            (() => flowRuns.StartStepAsync(principal, Project, own.Id, "build", None), "it moves its flow run to no step."),
            (() => flowRuns.StartStepAsync(principal, Project, sibling.Id, "build", None), "it moves its flow run to no step."),
            (() => flowRuns.EndAsync(principal, Project, own.Id, "built", null, None), "it ends no flow run, its own included."),
            (() => flowRuns.EndAsync(principal, Other, own.Id, "built", null, None), "it ends no flow run, its own included."),
            (() => flowRuns.RecordResultAsync(principal, Project, own.Id, "build", "open-pr", value, None),
                "it records no system step's result, since a session is an agent step's."),
            (() => flowRuns.DispatchedAsync(principal, Project, own.Id, "build", None),
                "it records no system step's dispatch, since a session is an agent step's."),
            (() => flowRuns.EnterMembersAsync(principal, Project, own.Id, None), "it enters no group's members."),
            (() => flowRuns.JoinAsync(principal, Project, own.Id, None), "it joins no group's answers."),
            (() => flowRuns.UnansweredAsync(principal, Project, own.Id, "build", "build", "Not answered.", null, null, null, null, None),
                "it records no member's end without an answer."),
            (() => flowRuns.YieldAsync(principal, Project, own.Id, None), "it stops no flow run, its own included."),
            (() => flowRuns.ResumeOnEventAsync(principal, Project, own.Id, Ids.New(), "pull-request-merged", 1, None),
                "it resumes no flow run, its own included."),
            (() => flowRuns.ResumeOnDerivedParcelsAsync(principal, Project, own.Id, None), "it resumes no flow run, its own included."),
        ];
        await SettledAsync(daemon, Project, own.Id);
        int ownEvents = (await EventsAsync(daemon, Project, own.Id)).Count;
        foreach ((Func<Task> write, string refusal) in daemonsOwn)
        {
            DomainException refused = await Assert.ThrowsAsync<DomainException>(write);
            Assert.Equal($"{bound}; {refusal}", refused.Message);
        }

        // a refused write appends nothing, to its own flow run either
        Assert.Equal(ownEvents, (await EventsAsync(daemon, Project, own.Id)).Count);

        // a refused write appends nothing
        Assert.Equal(siblingEvents, (await EventsAsync(daemon, Project, sibling.Id)).Count);
        // a refused write appends nothing
        Assert.Equal(elsewhereEvents, (await EventsAsync(daemon, Other, elsewhere.Id)).Count);
        // a refused start starts nothing
        Assert.Empty(await FlowRunDriver.OfParcelAsync(owner, Project, spare.Id));

        // Queries are open to the session in its bound project only, and the refusals leave its token resolving.
        DomainException exception4 = await Assert.ThrowsAsync<DomainException>(() => session.GetAsync<List<FlowRunView>>($"/flow-runs?project={Other}", None));
        Assert.StartsWith(rule, exception4.Message, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(daemon, access.Token, HttpMethod.Get, $"/flow-runs?project={Project}", null));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_session_reads_only_in_its_bound_project_moves_and_sets_fields_only_on_its_own_flow_runs_parcel_and_a_refusal_names_both_projects()
    {
        using var temp = new TemporaryHome();
        var executor = new GatedExecutor(BuildScript());
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await RegisteredProjects.AddAsync(daemon, Other, None);
        await PublishSingleAsync(daemon, Project);
        using var owner = new DaemonClient(temp.Home, sessionToken: null);
        FlowRunView own = await StartSingleAsync(owner, Project, "Its own");
        await executor.Collecting.WaitAsync(Patience);
        using var session = new DaemonClient(temp.Home, AccessOf(executor, own.Id).Token);

        // Neither of these parcels is held by a live flow run, so only the session scope refuses a move of either.
        ParcelView mine = await owner.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Mine", null), None);
        ParcelView theirs = await owner.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Other, "task", "Theirs", null), None);
        string refusal = $"A session's principal records only on flow run {Ids.Short(own.Id)} in project '{Project}'*project '{Other}' is not project '{Project}'*";

        Func<Task>[] elsewhere =
        [
            () => session.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Other, theirs.Id, "paused"), None),
            () => session.PostAsync<ParcelView>("/parcels/set-field", new ParcelSetFieldRequest(Other, theirs.Id, "objective", FieldValue.OfText("Not mine.")), None),
            () => session.GetAsync<List<ParcelView>>($"/parcels?project={Other}", None),
            () => session.GetAsync<ParcelView>($"/parcels/{theirs.Id}?project={Other}", None),
        ];
        foreach (Func<Task> call in elsewhere)
        {
            DomainException refused = await Assert.ThrowsAsync<DomainException>(call);
            Assert.Matches(WildcardPattern.ToRegex(refusal), refused.Message);
        }

        // a refused write appends nothing
        Assert.Single(await EventsAsync(daemon, Other, theirs.Id));
        Assert.Equal("refine", (await owner.GetAsync<ParcelView>($"/parcels/{theirs.Id}?project={Other}", None)).Stage);

        // Inside its bound project, the session moves and sets fields only on the parcel its own flow run runs on.
        string notOwn = $"A session's principal records only on flow run {Ids.Short(own.Id)} in project '{Project}'*parcel {Ids.Short(mine.Id)} is not parcel {Ids.Short(own.ParcelId)}*";
        Func<Task>[] another =
        [
            () => session.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, mine.Id, "paused"), None),
            () => session.PostAsync<ParcelView>("/parcels/set-field", new ParcelSetFieldRequest(Project, mine.Id, "objective", FieldValue.OfText("Not mine.")), None),
        ];
        foreach (Func<Task> call in another)
        {
            DomainException refused = await Assert.ThrowsAsync<DomainException>(call);
            Assert.Matches(WildcardPattern.ToRegex(notOwn), refused.Message);
        }

        Assert.Single(await EventsAsync(daemon, Project, mine.Id));

        ParcelView set = await session.PostAsync<ParcelView>(
            "/parcels/set-field", new ParcelSetFieldRequest(Project, own.ParcelId, "objective", FieldValue.OfText("Mine.")), None);
        Assert.Equal(FieldValue.OfText("Mine."), set.Fields.Single(f => f.Name == "objective").Value);
        // The route's move names no flow run, so its own parcel, which its live flow run holds, does not move for it.
        DomainException held = await Assert.ThrowsAsync<DomainException>(
            () => session.PostAsync<ParcelView>("/parcels/move", new ParcelMoveRequest(Project, own.ParcelId, "paused"), None));
        Assert.StartsWith($"Parcel {Ids.Short(own.ParcelId)} is held by flow run {Ids.Short(own.Id)}", held.Message, StringComparison.Ordinal);
        Assert.Equivalent(
            await owner.GetAsync<List<ParcelView>>($"/parcels?project={Project}", None),
            await session.GetAsync<List<ParcelView>>($"/parcels?project={Project}", None),
            strict: true);
        Assert.Equivalent(set, await session.GetAsync<ParcelView>($"/parcels/{own.ParcelId}?project={Project}", None), strict: true);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_session_is_refused_the_relate_route_since_relating_parcels_is_open_only_to_people_and_nothing_is_recorded()
    {
        using var temp = new TemporaryHome();
        var executor = new GatedExecutor(BuildScript());
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await PublishSingleAsync(daemon, Project);
        using var owner = new DaemonClient(temp.Home, sessionToken: null);
        FlowRunView own = await StartSingleAsync(owner, Project, "Its own");
        await executor.Collecting.WaitAsync(Patience);
        using var session = new DaemonClient(temp.Home, AccessOf(executor, own.Id).Token);
        ParcelView blocked = await owner.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Blocked", null), None);
        ParcelView blocker = await owner.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Blocker", null), None);

        DomainException refused = await Assert.ThrowsAsync<DomainException>(
            () => session.PostAsync<ParcelView>("/parcels/relate", new ParcelRelateRequest(Project, blocked.Id, RelationKinds.BlockedBy, blocker.Id), None));

        Assert.Equal("'parcel.relate' is not open to the Agent role.", refused.Message);
        Assert.Empty((await owner.GetAsync<ParcelView>($"/parcels/{blocked.Id}?project={Project}", None)).Relations);
        Assert.Single(await EventsAsync(daemon, Project, blocked.Id));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_token_still_resolves_during_the_retry_after_an_invalid_answer_and_stops_once_the_answer_is_recorded()
    {
        using var temp = new TemporaryHome();
        var invalid = new ScriptEntry("""{"verdict":"maybe"}""", "/transcripts/1.jsonl", Scripts.Usage(1));
        var executor = new GatedExecutor(BuildScript(invalid, Scripts.Answer("done", 2))) { FreeCollects = 1 };
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await PublishSingleAsync(daemon, Project);
        using var owner = new DaemonClient(temp.Home, sessionToken: null);
        FlowRunView flowRun = await StartSingleAsync(owner, Project, "Retried");

        // The first collect passes and is invalid, so the session is resumed and its second collect held.
        await executor.Holding.WaitAsync(Patience);
        Assert.Single(executor.Inner.Resumes);
        SessionAccess access = AccessOf(executor, flowRun.Id);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(daemon, access.Token, HttpMethod.Get, $"/flow-runs?project={Project}", null));

        executor.Open();
        await FlowRunDriver.UntilAsync(owner, Project, flowRun.Id, "ended");

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(daemon, access.Token, HttpMethod.Get, $"/flow-runs?project={Project}", null));
        // the retry resumes the session; it is not a launch
        Assert.Single(executor.Inner.Spawns);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_token_stops_resolving_once_another_pauses_its_flow_run_and_a_relaunch_on_the_same_visit_gets_one_of_its_own_until_a_stop()
    {
        using var temp = new TemporaryHome();
        var executor = new GatedExecutor(BuildScript(Scripts.Answer("done", 1)));
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await PublishSingleAsync(daemon, Project);
        using var owner = new DaemonClient(temp.Home, sessionToken: null);
        FlowRunView flowRun = await StartSingleAsync(owner, Project, "Relaunched");
        await executor.Collecting.WaitAsync(Patience);

        string first = AccessOf(executor, flowRun.Id).Token;
        Guid firstLaunch = await LaunchOfAsync(daemon, Project, flowRun.Id);
        Principal early = await daemon.Services.GetRequiredService<SessionTokens>().ResolveAsync(first, None)
            ?? throw new InvalidOperationException("The first launch's token did not resolve while it ran.");

        await FlowRunDriver.PauseAsync(owner, Project, flowRun.Id, "A person pauses it.");
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(daemon, first, HttpMethod.Get, $"/flow-runs?project={Project}", null));

        // A write whose token resolved before the launch ended is refused on the flow run as it now stands.
        FlowRunService flowRuns = daemon.Services.GetRequiredService<FlowRunService>();
        int recorded = (await EventsAsync(daemon, Project, flowRun.Id)).Count;
        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => flowRuns.RespawnAsync(early, Project, flowRun.Id, "build", None));
        Assert.Matches(
            WildcardPattern.ToRegex($"A session's principal records only on flow run {Ids.Short(flowRun.Id)} in project '{Project}'*; that launch has ended, so it records nothing more."),
            exception.Message);
        Assert.Equal(recorded, (await EventsAsync(daemon, Project, flowRun.Id)).Count);

        // The gate stays shut, so the relaunch's collect is held as the first one was.
        await FlowRunDriver.UntilAsync(() => executor.Inner.Stops.Count == 1, "the paused agent step's session is stopped");
        await FlowRunDriver.ResumeAsync(owner, Project, flowRun.Id, "Go on.");
        await FlowRunDriver.UntilAsync(() => executor.Inner.Spawns.Count == 2, "the resumed agent step launches again");
        await FlowRunDriver.UntilAsync(
            async () => await LaunchOfAsync(daemon, Project, flowRun.Id) != firstLaunch && (await FlowRunDriver.ShowAsync(owner, Project, flowRun.Id)).Status == "running",
            "the relaunch is recorded");

        string second = executor.Inner.Spawns[1].Access?.Token ?? throw new InvalidOperationException("The relaunch carried no session access.");
        Assert.NotEqual(first, second);
        await FlowRunDriver.UntilAsync(
            async () => await StatusAsync(daemon, second, HttpMethod.Get, $"/flow-runs?project={Project}", null) == HttpStatusCode.OK,
            "the relaunch's token resolves");
        // a token that stopped resolving never resolves again
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(daemon, first, HttpMethod.Get, $"/flow-runs?project={Project}", null));

        await FlowRunDriver.StopAsync(owner, Project, flowRun.Id, "Not needed any more.");
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(daemon, second, HttpMethod.Get, $"/flow-runs?project={Project}", null));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_move_or_field_set_whose_token_resolved_before_its_launch_ended_is_refused_on_its_own_parcel_and_records_nothing()
    {
        using var temp = new TemporaryHome();
        var executor = new GatedExecutor(BuildScript());
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await PublishSingleAsync(daemon, Project);
        using var owner = new DaemonClient(temp.Home, sessionToken: null);
        FlowRunView flowRun = await StartSingleAsync(owner, Project, "Ended before it wrote");
        await executor.Collecting.WaitAsync(Patience);

        Principal early = await daemon.Services.GetRequiredService<SessionTokens>().ResolveAsync(AccessOf(executor, flowRun.Id).Token, None)
            ?? throw new InvalidOperationException("The launch's token did not resolve while it ran.");
        await FlowRunDriver.PauseAsync(owner, Project, flowRun.Id, "A person pauses it.");

        // Each write names the session's own parcel, so only the ended launch refuses it.
        ParcelService parcels = daemon.Services.GetRequiredService<ParcelService>();
        string ended = $"A session's principal records only on flow run {Ids.Short(flowRun.Id)} in project '{Project}'*; that launch has ended, so it records nothing more.";
        Func<Task>[] writes =
        [
            () => parcels.MoveAsync(early, Project, flowRun.ParcelId, "paused", None),
            () => parcels.SetFieldAsync(early, Project, flowRun.ParcelId, "objective", FieldValue.OfText("Too late."), None),
        ];
        foreach (Func<Task> write in writes)
        {
            int recorded = (await EventsAsync(daemon, Project, flowRun.ParcelId)).Count;
            DomainException refused = await Assert.ThrowsAsync<DomainException>(write);
            Assert.Matches(WildcardPattern.ToRegex(ended), refused.Message);
            Assert.Equal(recorded, (await EventsAsync(daemon, Project, flowRun.ParcelId)).Count);
        }

        await FlowRunDriver.UntilAsync(() => executor.Inner.Stops.Count == 1, "the paused agent step's session is stopped");
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_token_the_daemon_never_issued_is_refused_with_401()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(daemon, "not-a-token-this-daemon-issued", HttpMethod.Get, "/projects", null));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(daemon, null, HttpMethod.Get, "/projects", null));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(daemon, daemon.Info.Token, HttpMethod.Get, "/projects", null));

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_client_holding_a_session_token_starts_no_daemon_when_none_answers()
    {
        using var temp = new TemporaryHome();
        using var session = new DaemonClient(temp.Home, "a-session-token");

        DomainException exception = await Assert.ThrowsAsync<DomainException>(() => session.GetAsync<List<FlowRunView>>($"/flow-runs?project={Project}", None));
        Assert.StartsWith("The daemon that started this session is not running", exception.Message, StringComparison.Ordinal);

        Assert.False(File.Exists(temp.Home.DaemonInfoPath));
        Assert.False(File.Exists(temp.Home.LogPath), "no detached daemon was started to write its log");
    }

    [Fact]
    public void A_client_presents_the_session_token_only_to_the_home_whose_daemon_issued_it()
    {
        using var temp = new TemporaryHome();
        string other = Path.Combine(temp.Home.Path, "elsewhere");

        Assert.Equal("a-session-token", DaemonClient.SessionTokenFor(temp.Home, "a-session-token", temp.Home.Path));
        Assert.Equal("a-session-token", DaemonClient.SessionTokenFor(temp.Home, "a-session-token", temp.Home.Path + Path.DirectorySeparatorChar));
        // another home's daemon did not issue the token
        Assert.Null(DaemonClient.SessionTokenFor(temp.Home with { Path = other }, "a-session-token", temp.Home.Path));
        // a token that names no home is sent nowhere
        Assert.Null(DaemonClient.SessionTokenFor(temp.Home, "a-session-token", null));
        Assert.Null(DaemonClient.SessionTokenFor(temp.Home, null, temp.Home.Path));
    }

    [Fact]
    public async Task A_client_for_another_home_reaches_its_daemon_with_that_daemons_own_token()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        string? token = DaemonClient.SessionTokenFor(temp.Home, "a-session-token", Path.Combine(temp.Home.Path, "the-session-home"));
        using var client = new DaemonClient(temp.Home, token);

        List<ProjectView> projects = await client.GetAsync<List<ProjectView>>("/projects", None);

        // the call carried the daemon token, not a token this daemon never issued
        Assert.NotNull(projects);
        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_launchs_token_is_stored_by_its_hash_before_its_session_starts_and_its_plain_value_is_nowhere_in_the_database()
    {
        using var temp = new TemporaryHome();
        IDocumentStore? daemonStore = null;
        SessionTokenRecord? storedAtSpawn = null;
        var executor = new GatedExecutor(BuildScript(Scripts.Answer("done", 1)))
        {
            BeforeSpawn = async access =>
            {
                if (access is not null && daemonStore is not null)
                {
                    await using IQuerySession query = daemonStore.QuerySession(Tenants.Node);
                    storedAtSpawn = await query.LoadAsync<SessionTokenRecord>(HashOf(access.Token), None);
                }
            },
        };
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = executor }, None);
        daemonStore = daemon.Services.GetRequiredService<IDocumentStore>();
        await RegisteredProjects.AddAsync(daemon, Project, None);
        await PublishSingleAsync(daemon, Project);
        using var owner = new DaemonClient(temp.Home, sessionToken: null);
        FlowRunView flowRun = await StartSingleAsync(owner, Project, "Stored by its hash");
        await executor.Collecting.WaitAsync(Patience);

        SessionAccess access = AccessOf(executor, flowRun.Id);
        Guid launch = await LaunchOfAsync(daemon, Project, flowRun.Id);
        // the binding is saved before the session's process starts
        Assert.NotNull(storedAtSpawn);
        Assert.Equal(Project, storedAtSpawn?.Project);
        Assert.Equal(flowRun.Id, storedAtSpawn?.FlowRunId);
        Assert.Equal(launch, storedAtSpawn?.LaunchId);

        // Read once the daemon has stopped and let go of the store; a daemon stop keeps the binding. The
        // hash is on disk, which shows these are the files the store writes; the plain token is not.
        await daemon.StopAsync(None);
        byte[] plain = Encoding.UTF8.GetBytes(access.Token);
        byte[] hash = Encoding.UTF8.GetBytes(HashOf(access.Token));
        byte[][] files = [.. (await StoreFiles.ReadOnceClosedAsync(temp.Home, daemon.DisposeAsync)).Select(file => file.Content)];
        Assert.True(files.Any(bytes => bytes.AsSpan().IndexOf(hash) >= 0), "the binding is stored by the token's hash");
        foreach (byte[] bytes in files)
        {
            // the token's plain value is never written to the store
            Assert.Equal(-1, bytes.AsSpan().IndexOf(plain));
        }
    }

    [Fact]
    public async Task A_token_issued_before_a_restart_resolves_on_the_reattached_launch_under_the_same_rule_and_stops_once_its_answer_is_recorded()
    {
        using var temp = new TemporaryHome();
        var stalled = new GatedExecutor(BuildScript(Scripts.Answer("done", 1), Scripts.Answer("done", 2), Scripts.Answer("done", 3)));
        FlowRunView own;
        FlowRunView sibling;
        FlowRunView elsewhere;
        SessionAccess access;
        Guid launch;
        await using (RunningDaemon first = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = stalled }, None))
        {
            await RegisteredProjects.AddAsync(first, Project, None);
            await RegisteredProjects.AddAsync(first, Other, None);
            await PublishSingleAsync(first, Project);
            await PublishSingleAsync(first, Other);
            using var starter = new DaemonClient(temp.Home, sessionToken: null);
            own = await StartSingleAsync(starter, Project, "Its own");
            sibling = await StartSingleAsync(starter, Project, "A sibling");
            elsewhere = await StartSingleAsync(starter, Other, "Elsewhere");
            await FlowRunDriver.UntilAsync(() => stalled.Inner.Spawns.Count == 3, "every flow run has launched its agent step");
            await SettledAsync(first, Project, own.Id);
            await SettledAsync(first, Project, sibling.Id);
            await SettledAsync(first, Other, elsewhere.Id);
            access = AccessOf(stalled, own.Id);
            launch = await LaunchOfAsync(first, Project, own.Id);
            await first.StopAsync(None);
        }

        // a daemon stop leaves every session for a reattach
        Assert.Empty(stalled.Inner.Stops);
        var binding = new SessionBinding(Project, own.Id, launch);
        string rule = $"A session's principal records only on flow run {Ids.Short(own.Id)} in project '{Project}'";

        var held = new GatedExecutor(stalled.Inner);
        await using (RunningDaemon second = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = held }, None))
        {
            await FlowRunDriver.UntilAsync(() => held.Inner.Reattaches.Count == 3, "every flow run has reattached its session");
            using var owner = new DaemonClient(temp.Home, sessionToken: null);
            using var session = new DaemonClient(temp.Home, access.Token);

            // The token resolves to the same principal it did before the restart, and records on its own flow run.
            Principal principal = await second.Services.GetRequiredService<SessionTokens>().ResolveAsync(access.Token, None)
                ?? throw new InvalidOperationException("The token issued before the restart did not resolve after it.");
            Assert.Equal(Principal.ForSession(binding), principal);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(second, access.Token, HttpMethod.Get, $"/flow-runs?project={Project}", null));
            FlowRunService flowRuns = second.Services.GetRequiredService<FlowRunService>();
            Guid sessionId = held.Inner.Spawns.Single(s => s.Access == access).Handle.Id;
            await flowRuns.RecordUsageAsync(principal, Project, own.Id, "build", "build", sessionId, Scripts.Usage(1), None);
            Assert.Single((await EventsAsync(second, Project, own.Id)).OfType<AgentStepUsageRecorded>());

            // A reattach records nothing, and every other flow run recorded its session before the stop.
            await SettledAsync(second, Project, sibling.Id);
            await SettledAsync(second, Other, elsewhere.Id);
            int siblingEvents = (await EventsAsync(second, Project, sibling.Id)).Count;
            int elsewhereEvents = (await EventsAsync(second, Other, elsewhere.Id)).Count;

            DomainException exception = await Assert.ThrowsAsync<DomainException>(() => FlowRunDriver.PauseAsync(session, Project, sibling.Id, "Not mine."));
            Assert.StartsWith(rule, exception.Message, StringComparison.Ordinal);
            DomainException exception2 = await Assert.ThrowsAsync<DomainException>(() => FlowRunDriver.PauseAsync(session, Other, elsewhere.Id, "Not mine either."));
            Assert.StartsWith(rule, exception2.Message, StringComparison.Ordinal);
            ParcelView spare = await owner.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(Project, "task", "Never started", null), None);
            DomainException exception3 = await Assert.ThrowsAsync<DomainException>(() => FlowRunDriver.StartAsync(session, Project, spare.Id, Single));
            Assert.Matches(WildcardPattern.ToRegex(rule + "*a flow run it starts is never its own*"), exception3.Message);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, await StatusAsync(second, access.Token, HttpMethod.Post, $"/flow-runs/{sibling.Id}/pause", new FlowRunPauseRequest(Project, "Not mine.")));

            // a refused write appends nothing
            Assert.Equal(siblingEvents, (await EventsAsync(second, Project, sibling.Id)).Count);
            // a refused write appends nothing
            Assert.Equal(elsewhereEvents, (await EventsAsync(second, Other, elsewhere.Id)).Count);
            // a refused start starts nothing
            Assert.Empty(await FlowRunDriver.OfParcelAsync(owner, Project, spare.Id));

            await held.Holding.WaitAsync(Patience);
            await second.StopAsync(None);
        }

        // A further stop and start during the reattached collect leaves the token resolving.
        var answering = new GatedExecutor(stalled.Inner);
        await using RunningDaemon third = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = answering }, None);
        await answering.Holding.WaitAsync(Patience);
        Assert.Equal(Principal.ForSession(binding), await third.Services.GetRequiredService<SessionTokens>().ResolveAsync(access.Token, None));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(third, access.Token, HttpMethod.Get, $"/flow-runs?project={Project}", null));

        answering.Open();
        using var client = new DaemonClient(temp.Home, sessionToken: null);
        await FlowRunDriver.UntilAsync(client, Project, own.Id, "ended");

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(third, access.Token, HttpMethod.Get, $"/flow-runs?project={Project}", null));
        await FlowRunDriver.UntilAsync(
            async () => (await BindingsOfAsync(third, launch)).Count == 0,
            "the ended agent step's bindings are removed");
        // no flow run launched its agent step again
        Assert.Equal(3, answering.Inner.Spawns.Count);

        await third.StopAsync(None);
    }

    [Fact]
    public async Task A_token_whose_session_a_restart_finds_lost_gets_401_and_its_binding_is_removed_and_stays_refused_after_a_resume()
    {
        using var temp = new TemporaryHome();
        var stalled = new GatedExecutor(BuildScript(Scripts.Answer("done", 1)));
        (Guid flowRunId, SessionAccess access, Guid launch) = await StopDuringCollectAsync(temp, stalled, "Lost across the restart");

        var fresh = new GatedExecutor(BuildScript(Scripts.Answer("done", 1)));
        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = fresh }, None);
        using var owner = new DaemonClient(temp.Home, sessionToken: null);
        FlowRunView paused = await FlowRunDriver.UntilAsync(owner, Project, flowRunId, "paused");
        Assert.StartsWith("Step 'build' lost the session agent 'build' was launched in across a daemon restart", paused.PauseReason, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(second, access.Token, HttpMethod.Get, $"/flow-runs?project={Project}", null));
        await FlowRunDriver.UntilAsync(
            async () => (await BindingsOfAsync(second, launch)).Count == 0,
            "the lost launch's binding is removed");

        await FlowRunDriver.ResumeAsync(owner, Project, flowRunId, "Perform it again.");
        await fresh.Holding.WaitAsync(Patience);
        string relaunched = Assert.Single(fresh.Inner.Spawns).Access?.Token
            ?? throw new InvalidOperationException("The relaunch carried no session access.");
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(second, relaunched, HttpMethod.Get, $"/flow-runs?project={Project}", null));
        // a token that stopped resolving never resolves again
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(second, access.Token, HttpMethod.Get, $"/flow-runs?project={Project}", null));
        Assert.Empty(await BindingsOfAsync(second, launch));

        await second.StopAsync(None);
    }

    [Fact]
    public async Task A_binding_kept_by_a_daemon_stop_whose_flow_run_was_paused_while_no_daemon_ran_is_removed_at_the_next_start()
    {
        using var temp = new TemporaryHome();
        var stalled = new GatedExecutor(BuildScript(Scripts.Answer("done", 1)));
        (Guid flowRunId, SessionAccess access, Guid launch) = await StopDuringCollectAsync(temp, stalled, "Paused while stopped");

        await using (IDocumentStore store = StoreConfiguration.Open(temp.Home.DatabasePath))
        {
            // a daemon stop keeps the binding
            Assert.Equal(HashOf(access.Token), Assert.Single(await BindingsOfAsync(store, launch)).Id);
            await new FlowRunService(store, TimeProvider.System).PauseAsync(
                Principal.LocalOwner, Project, flowRunId, "A person paused it.", FlowRunLevers.PerformAgain("build"), None);
        }

        var held = new GatedExecutor(stalled.Inner);
        await using RunningDaemon second = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = held }, None);

        // the start removes a binding whose launch its flow run no longer expects
        Assert.Empty(await BindingsOfAsync(second, launch));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(second, access.Token, HttpMethod.Get, $"/flow-runs?project={Project}", null));

        await second.StopAsync(None);
    }

    /// <summary>
    /// Starts a daemon, launches the one agent step of a flow run on <paramref name="stalled"/>, and stops
    /// the daemon while that agent step's collect is held, once the flow run has recorded its session.
    /// </summary>
    private static async Task<(Guid FlowRunId, SessionAccess Access, Guid Launch)> StopDuringCollectAsync(
        TemporaryHome temp, GatedExecutor stalled, string title)
    {
        await using RunningDaemon first = await Daemons.StartAsync(temp.Home, new DaemonOptions { Executor = stalled }, None);
        await RegisteredProjects.AddAsync(first, Project, None);
        await PublishSingleAsync(first, Project);
        using var owner = new DaemonClient(temp.Home, sessionToken: null);
        FlowRunView flowRun = await StartSingleAsync(owner, Project, title);
        await stalled.Holding.WaitAsync(Patience);
        await SettledAsync(first, Project, flowRun.Id);
        SessionAccess access = AccessOf(stalled, flowRun.Id);
        Guid launch = await LaunchOfAsync(first, Project, flowRun.Id);
        await first.StopAsync(None);
        // a daemon stop leaves the session for a reattach
        Assert.Empty(stalled.Inner.Stops);
        return (flowRun.Id, access, launch);
    }

    private static Task<IReadOnlyList<SessionTokenRecord>> BindingsOfAsync(RunningDaemon daemon, Guid launch) =>
        BindingsOfAsync(daemon.Services.GetRequiredService<IDocumentStore>(), launch);

    private static async Task<IReadOnlyList<SessionTokenRecord>> BindingsOfAsync(IDocumentStore store, Guid launch)
    {
        await using IQuerySession query = store.QuerySession(Tenants.Node);
        return await query.Query<SessionTokenRecord>().Where(r => r.LaunchId == launch).ToListAsync(None);
    }

    private static string HashOf(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static ScriptedExecutor BuildScript(params ScriptEntry[] entries) =>
        new(new Dictionary<string, IReadOnlyList<ScriptEntry>> { ["build"] = entries });

    private static Task<Flow> PublishSingleAsync(RunningDaemon daemon, string project) =>
        Publishing.FlowAsync(daemon, project, new Flow
        {
            Name = Single,
            Accepts = ["task"],
            Outcome = "built",
            Budget = 10m,
            SpawnCap = 3,
            Steps =
            [
                new FlowStep
                {
                    Name = "build",
                    Agent = "build",
                    AnswerSchema = "build",
                    Transitions = [new FlowTransition { Field = "verdict", Value = FlowValue.Of("done"), VisitCap = 1, Target = Flow.End }],
                },
            ],
        });

    private static async Task<FlowRunView> StartSingleAsync(DaemonClient client, string project, string title)
    {
        ParcelView parcel = await client.PostAsync<ParcelView>("/parcels", new ParcelAddRequest(project, "task", title, null), None);
        return await FlowRunDriver.StartAsync(client, project, parcel.Id, Single);
    }

    /// <summary>The session access the flow run's one launch was spawned with, found by the flow run's working directory.</summary>
    private static SessionAccess AccessOf(GatedExecutor executor, Guid flowRunId)
    {
        SessionAccess? access = Assert.Single(executor.Inner.Spawns, s => s.WorkingDirectory.EndsWith(flowRunId.ToString(), StringComparison.Ordinal)).Access;
        Assert.NotNull(access);
        return access;
    }

    private static async Task<Guid> LaunchOfAsync(RunningDaemon daemon, string project, Guid flowRunId)
    {
        FlowRun? flowRun = await daemon.Services.GetRequiredService<FlowRunService>().ShowAsync(Principal.LocalOwner, project, flowRunId, None);
        return flowRun?.Current?.LaunchId ?? Guid.Empty;
    }

    private static async Task<IReadOnlyList<object>> EventsAsync(RunningDaemon daemon, string project, Guid flowRunId)
    {
        await using IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(project);
        var events = await session.Events.FetchStreamAsync(flowRunId, token: None);
        return [.. events.Select(e => e.Data)];
    }

    /// <summary>
    /// Waits until the flow run has recorded its session, after which its runner appends nothing more
    /// while the gate stays closed.
    /// </summary>
    private static Task SettledAsync(RunningDaemon daemon, string project, Guid flowRunId) =>
        FlowRunDriver.UntilAsync(
            async () => (await EventsAsync(daemon, project, flowRunId)).OfType<AgentStepSessionOpened>().Any(),
            $"flow run {Ids.Short(flowRunId)} in project '{project}' has recorded its session");

    private static HttpClient Http(RunningDaemon daemon) => new() { BaseAddress = new Uri(daemon.Info.BaseAddress) };

    /// <summary>The status a call presenting <paramref name="token"/>, or no token, is answered with.</summary>
    private static async Task<HttpStatusCode> StatusAsync(RunningDaemon daemon, string? token, HttpMethod method, string path, object? body)
    {
        using HttpClient http = Http(daemon);
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType());
        }

        if (token is not null)
        {
            request.Headers.Add(DaemonHost.TokenHeader, token);
        }

        using HttpResponseMessage response = await http.SendAsync(request, None);
        return response.StatusCode;
    }
}
