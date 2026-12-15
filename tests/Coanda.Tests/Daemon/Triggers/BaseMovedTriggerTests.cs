using Coanda.Cli;
using Coanda.Core.FlowRuns;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Modules;
using Coanda.Modules.Software;
using Coanda.Modules.Software.Events;
using Coanda.Sdk.Client;
using Coanda.Sdk.Contract;
using Coanda.Tests.Daemon.FlowRuns;
using Coanda.Tests.Modules.Software;
using Coanda.Tests.Modules.Software.GitHub;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.Triggers;

/// <summary>
/// The daemon hosts the software module with its shipped definitions: the shipped trigger compiles to a
/// <c>software/base-moved</c> watch the module holds, so the module checks the project's parcels, and an
/// event of that kind starts the rebase flow on the parcel it names, unless that parcel holds a live flow run.
/// </summary>
public sealed class BaseMovedTriggerTests
{
    private const string Project = SoftwareNode.Project;
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task The_module_checks_a_watched_project_and_a_base_moved_event_starts_the_rebase_flow_on_a_parcel_holding_no_live_flow_run()
    {
        await using SoftwareNode node = await SoftwareNode.StartAsync(baseMoveInterval: TimeSpan.FromMilliseconds(50), modulePath: SoftwareModules.WithoutRefineBinding);
        using var client = new DaemonClient(node.Home);

        // The module reads the pull request a parcel names only once the shipped trigger's watch reached it.
        Parcel named = await node.TaskAsync("Names a pull request");
        await node.Parcels.SetFieldAsync(Principal.LocalOwner, Project, named.Id, TaskFields.PullRequest, FieldValue.OfReference("41", FakeGitHub.Url), None);
        await FlowRunDriver.UntilAsync(
            () => node.GitHub.Requests.Any(r => r.IsPullRequestRead && r.Segments[4] == "41"),
            "the module's check reads the pull request the parcel names");

        // A flow run the service starts is not advanced, so it stays live on its parcel.
        Parcel busy = await node.TaskAsync("Holds a live flow run");
        FlowRun holding = await node.Services.GetRequiredService<FlowRunService>().StartAsync(Principal.LocalOwner, Project, busy.Id, SoftwareFlows.Rebase.Name, None);
        Parcel free = await node.TaskAsync("Holds no flow run");
        using var http = new HttpClient();
        var module = new CoreApiClient(http, node.Services.GetRequiredKeyedService<ModuleCoreAccess>(SoftwareSteps.Module).Options());

        await module.RecordEventAsync(Moved(busy.Id, "repo#51@1111111111111111111111111111111111111111"), None);
        CoreExternalEvent second = await module.RecordEventAsync(Moved(free.Id, "repo#52@1111111111111111111111111111111111111111"), None);

        // The loop handles events in order, so once the second has its flow run, the first was handled.
        FlowRunView started = await StartedAsync(client, free.Id);
        Assert.Equal(
            (SoftwareFlows.Rebase.Name, $"trigger:module:{SoftwareSteps.Module}/{SoftwareDefinitions.RebaseOnBaseMoved.Name}:event:{second.Id}"),
            (started.FlowName, started.StartedBy));
        Assert.Equal(holding.Id, Assert.Single(await FlowRunDriver.OfParcelAsync(client, Project, busy.Id)).Id);
        await node.Daemon.StopAsync(None);
    }

    private static RecordedEvent Moved(Guid parcelId, string externalId) => new(
        Project,
        BaseMoves.Kind,
        externalId,
        new Dictionary<string, string> { ["repo"] = "repo", ["pull-request"] = "51", ["base"] = "1111111111111111111111111111111111111111" },
        parcelId);

    private static async Task<FlowRunView> StartedAsync(DaemonClient client, Guid parcelId)
    {
        FlowRunView? started = null;
        await FlowRunDriver.UntilAsync(
            async () => (started = (await FlowRunDriver.OfParcelAsync(client, Project, parcelId)).FirstOrDefault()) is not null,
            "the event's parcel has a flow run");
        return started ?? throw new InvalidOperationException("No flow run started.");
    }
}
