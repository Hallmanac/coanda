using Coanda.Core.Agents.Events;
using Coanda.Core.Definitions.Events;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Identity.Events;
using Coanda.Core.Modules.Events;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Projects.Events;
using Coanda.Core.Triggers.Events;
using Coanda.Daemon.Store;
using Coanda.Daemon.Transport;

namespace Coanda.Tests.Daemon.Transport;

/// <summary>
/// Every event type the ledger import admits by name is placed in exactly one tenant: recorded only in the node's
/// own (<see cref="NodeTenantEvents"/>), which import refuses, or one a project's record may hold, listed here. A new
/// event type fails this test until someone decides which it is.
/// </summary>
public sealed class NodeTenantEventsTests
{
    /// <summary>The event types a project's record may hold, and so the import may store in a project's tenant.</summary>
    private static readonly IReadOnlySet<Type> ProjectRecordTypes = new HashSet<Type>
    {
        typeof(DefinitionDrafted),
        typeof(DefinitionPublished),
        typeof(DefinitionRetired),
        typeof(AgentStepAnswered),
        typeof(AgentStepRespawned),
        typeof(AgentStepSessionOpened),
        typeof(AgentStepSpawned),
        typeof(AgentStepUnanswered),
        typeof(AgentStepUsageRecorded),
        typeof(FlowRunEnded),
        typeof(FlowRunPaused),
        typeof(FlowRunResumed),
        typeof(FlowRunStarted),
        typeof(FlowRunStopped),
        typeof(GroupJoined),
        typeof(GroupMembersEntered),
        typeof(GroupStepStarted),
        typeof(StepStarted),
        typeof(SystemStepCompleted),
        typeof(SystemStepDispatched),
        typeof(MemberAdded),
        typeof(MemberRemoved),
        typeof(NodeRevoked),
        typeof(NodeVouched),
        typeof(OwnerRootRecorded),
        typeof(RootRotated),
        typeof(SuccessorNamed),
        typeof(SuccessorRevoked),
        typeof(ModuleSettingSet),
        typeof(ParcelClaimed),
        typeof(ParcelClosed),
        typeof(ParcelCreated),
        typeof(ParcelFieldSet),
        typeof(ParcelFlowRunAttached),
        typeof(ParcelFlowRunReleased),
        typeof(ParcelMigrated),
        typeof(ParcelMoved),
        typeof(ParcelRelationRecorded),
        typeof(ProjectModulesSet),
        typeof(ProjectRegistered),
        typeof(ExternalEventRecorded),
        typeof(SubscriptionRecorded),
    };

    [Fact]
    public void Every_event_type_the_import_admits_is_either_node_tenant_only_or_one_a_project_record_holds()
    {
        string[] unplaced = [.. LedgerImport.EventTypes
            .Where(t => !NodeTenantEvents.Types.Contains(t) && !ProjectRecordTypes.Contains(t))
            .Select(t => t.FullName ?? t.Name)
            .Order(StringComparer.Ordinal)];
        Type[] both = [.. NodeTenantEvents.Types.Intersect(ProjectRecordTypes)];

        Assert.Empty(unplaced);
        Assert.Empty(both);
    }

    [Fact]
    public void Every_placed_type_is_one_the_import_admits()
    {
        HashSet<Type> admitted = [.. LedgerImport.EventTypes];

        Assert.DoesNotContain(NodeTenantEvents.Types, t => !admitted.Contains(t));
        Assert.DoesNotContain(ProjectRecordTypes, t => !admitted.Contains(t));
    }

    [Fact]
    public void The_node_tenant_only_types_are_the_profile_and_overlay_events()
    {
        Assert.Equal(
            new HashSet<Type> { typeof(ProjectProfileSet), typeof(ModuleProfileSelected), typeof(AgentOverlaySet), typeof(AgentOverlayCleared) },
            NodeTenantEvents.Types);
    }
}
