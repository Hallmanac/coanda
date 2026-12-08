using System.Reflection;
using Coanda.Cli;
using Coanda.Core.Definitions;
using Coanda.Core.Flows;
using Coanda.Core.Triggers;
using Coanda.Core.Types;
using Coanda.Daemon.Api;
using Coanda.Daemon.Modules;
using Coanda.Daemon.SystemSteps;
using Coanda.Modules.Software;
using Coanda.Modules.Software.Events;
using Coanda.Sdk.Contract;
using Coanda.Tests.Sdk;
using Coanda.Tests.Sdk.Contract;
using NJsonSchema;

namespace Coanda.Tests.Modules.Software;

/// <summary>
/// The software module's types, flows, agents, and trigger are JSON files in its project's definitions folder,
/// one definition per file, beside a <c>module.json</c> the contract's manifest schema accepts, and no
/// C# defines them.
/// </summary>
public sealed class SoftwareModuleDefinitionsTests
{
    /// <summary>The types that once carried the definitions in C#, none of which may come back.</summary>
    private static readonly string[] RetiredTypes = ["ShippedDefinitions", "ShippedDefinition", "ShippedTypes", "ShippedFlows", "ShippedAgents"];

    [Fact]
    public void The_manifest_validates_against_the_contracts_manifest_schema()
    {
        JsonSchema schema = ModuleSchemas.Load("manifest.schema.json");

        string manifest = File.ReadAllText(Path.Combine(SoftwareDefinitions.ProjectPath, ModuleArtifact.ManifestFile));

        Assert.Empty(schema.Validate(manifest));
        Assert.Equal(ModuleApi.Version, SoftwareDefinitions.Manifest.ModuleApiVersion);
    }

    [Fact]
    public void The_manifests_name_is_the_name_the_steps_are_prefixed_with_and_projects_switch_the_module_on_by()
    {
        string name = SoftwareDefinitions.Manifest.Name;

        Assert.Equal(SoftwareSteps.Module, name);
        Assert.All(SoftwareSteps.All, step => Assert.StartsWith($"{name}/", step, StringComparison.Ordinal));
        Assert.All(SoftwareDescribe.Answer.Steps, step => Assert.StartsWith($"{name}/", step.Name, StringComparison.Ordinal));
        Assert.Contains(name, ModuleComposition.DefaultModules);
    }

    [Fact]
    public async Task The_definitions_folder_holds_the_four_types_seven_flows_nine_agents_and_three_triggers_one_per_file_named_for_it()
    {
        ModuleArtifact artifact = await ModuleArtifact.ReadAsync(SoftwareDefinitions.ProjectPath, CancellationToken.None);

        Assert.Equal((SoftwareDefinitions.Manifest.Name, SoftwareDefinitions.Manifest.Version), (artifact.Module, artifact.Version));
        Assert.Equal(
            [
                (DefinitionKind.ParcelType, "idea"), (DefinitionKind.ParcelType, "review"), (DefinitionKind.ParcelType, "task"), (DefinitionKind.ParcelType, "window-delivery"),
                (DefinitionKind.Flow, "build"), (DefinitionKind.Flow, "courier"), (DefinitionKind.Flow, "discovery"), (DefinitionKind.Flow, "merge"), (DefinitionKind.Flow, "rebase"), (DefinitionKind.Flow, "refine"), (DefinitionKind.Flow, "review-on-assignment"),
                (DefinitionKind.Agent, "build"), (DefinitionKind.Agent, "challenger"), (DefinitionKind.Agent, "discovery"), (DefinitionKind.Agent, "fix"), (DefinitionKind.Agent, "refine"),
                (DefinitionKind.Agent, "reviewer-adversarial"), (DefinitionKind.Agent, "reviewer-assigned"), (DefinitionKind.Agent, "reviewer-conformance"), (DefinitionKind.Agent, "reviewer-security"), (DefinitionKind.Agent, "window"),
                (DefinitionKind.Trigger, "courier-on-attention"), (DefinitionKind.Trigger, "rebase-on-base-moved"), (DefinitionKind.Trigger, "review-on-review-requested"),
            ],
            artifact.Definitions.Select(d => (d.Definition.Kind, d.Definition.Name)));
        Assert.All(artifact.Definitions, d => Assert.Equal($"{d.Definition.Name}.json", Path.GetFileName(d.File)));
        Assert.Equivalent(SoftwareDefinitions.All, artifact.Definitions.Select(d => d.Definition), strict: true);
    }

    [Fact]
    public async Task The_build_copies_the_manifest_and_definitions_beside_the_daemon_where_it_reads_them()
    {
        ModuleArtifact copied = await ModuleArtifact.ReadAsync(ModuleComposition.SoftwareModulePath, CancellationToken.None);
        ModuleArtifact source = await ModuleArtifact.ReadAsync(SoftwareDefinitions.ProjectPath, CancellationToken.None);

        Assert.Equal((source.Module, source.Version), (copied.Module, copied.Version));
        Assert.Equal(source.Definitions.Select(d => d.Definition), copied.Definitions.Select(d => d.Definition));
    }

    [Fact]
    public void No_csharp_defines_the_modules_definitions()
    {
        Assert.False(Directory.Exists(RepositoryFiles.PathOf("src/Coanda.Core/Software")));
        Type[] everywhere =
        [
            .. typeof(Flow).Assembly.GetTypes(), .. typeof(DaemonHost).Assembly.GetTypes(), .. typeof(SoftwareModule).Assembly.GetTypes(),
            .. typeof(ModuleManifest).Assembly.GetTypes(), .. typeof(Coanda.Cli.DaemonClient).Assembly.GetTypes(), .. Assembly.GetExecutingAssembly().GetTypes(),
        ];
        foreach (string name in RetiredTypes)
        {
            Assert.DoesNotContain(everywhere, type => type.Name == name);
        }

    }

    [Fact]
    public void The_trigger_on_a_moved_base_starts_the_rebase_flow_on_the_events_parcel_with_no_filters_and_no_cap()
    {
        TriggerDefinition trigger = SoftwareDefinitions.RebaseOnBaseMoved;

        trigger.Validate();
        Assert.Equal(("rebase-on-base-moved", BaseMoves.Kind), (trigger.Name, trigger.EventKind));
        Assert.Empty(trigger.Filters);
        Assert.Null(trigger.Target.CreateParcel);
        Assert.Equal(SoftwareFlows.Rebase.Name, trigger.Target.EventParcel?.Flow);
        Assert.Null(trigger.HourlyCap);
        Assert.Contains(SoftwareDescribe.Answer.EventKinds, k => k.Kind == trigger.EventKind);
    }

    [Fact]
    public void The_trigger_on_a_review_request_creates_a_review_parcel_naming_the_pull_request_for_an_admitted_request_and_starts_review_on_assignment_within_an_hourly_cap()
    {
        TriggerDefinition trigger = SoftwareDefinitions.ReviewOnReviewRequested;

        trigger.Validate();
        Assert.Equal(("review-on-review-requested", ReviewRequests.Kind), (trigger.Name, trigger.EventKind));
        Assert.Equal(
            new Dictionary<string, string> { [ReviewRequests.RequesterListedField] = "true", [ReviewRequests.HeadInRepoField] = "true" },
            trigger.Filters);
        Assert.Null(trigger.Target.EventParcel);
        CreateParcelTarget create = trigger.Target.CreateParcel ?? throw new InvalidOperationException("The trigger creates no parcel.");
        Assert.Equal((SoftwareTypes.Review.Name, ReviewRequests.ReferenceField, SoftwareFlows.ReviewOnAssignment.Name), (create.ParcelType, create.TitleField, create.Flow));
        // Only the pull request's number, which the module composed, reaches the parcel's fields.
        Assert.Equal(new Dictionary<string, string> { ["pull-request"] = ReviewRequests.PullRequestField }, create.Fields);
        Assert.Contains(SoftwareTypes.Review.Fields, f => f.Name == "pull-request" && f.Kind == FieldKinds.Reference);
        Assert.Null(create.FixedValues);
        Assert.Equal(10, trigger.HourlyCap);
        // Every filter names a field the describe answer declares watchable, so the trigger compiles to a watch.
        EventKindDescription kind = Assert.Single(SoftwareDescribe.Answer.EventKinds, k => k.Kind == trigger.EventKind);
        Assert.All(trigger.Filters.Keys, field => Assert.Contains(field, kind.WatchableFields));
    }

    [Fact]
    public void The_courier_creates_a_window_delivery_titled_by_the_pause_and_starts_the_courier_flow_on_it_within_an_hourly_cap()
    {
        TriggerDefinition trigger = SoftwareDefinitions.CourierOnAttention;

        trigger.Validate();
        Assert.Equal(("courier-on-attention", TriggerEvent.AttentionKind), (trigger.Name, trigger.EventKind));
        Assert.Empty(trigger.Filters);
        Assert.Null(trigger.Target.EventParcel);
        CreateParcelTarget create = trigger.Target.CreateParcel ?? throw new InvalidOperationException("The courier creates no parcel.");
        Assert.Equal((SoftwareTypes.WindowDelivery.Name, TriggerEvent.TitleField, SoftwareFlows.Courier.Name), (create.ParcelType, create.TitleField, create.Flow));
        Assert.Null(create.Fields);
        Assert.Null(create.FixedValues);
        Assert.Equal(12, trigger.HourlyCap);
    }

    [Fact]
    public void The_courier_flow_only_delivers_to_the_window_and_each_verdict_ends_it_closing_a_delivery_whose_type_binds_no_flow()
    {
        Flow courier = SoftwareFlows.Courier;
        ParcelType delivery = SoftwareTypes.WindowDelivery;
        string[] verdicts =
        [
            DeliverToWindowSystemStep.DeliveredVerdict,
            DeliverToWindowSystemStep.NoWindowVerdict,
            DeliverToWindowSystemStep.NothingUndeliveredVerdict,
            SystemStepAnswer.FailedVerdict,
        ];

        courier.Validate(ShippedSystemSteps.Names);
        Assert.Equal([delivery.Name], courier.Accepts);
        FlowStep step = Assert.Single(courier.Steps);
        Assert.Equal(CoreSystemSteps.DeliverToWindow, step.SystemStep);
        Assert.Empty(step.Arguments);
        Assert.Equal(verdicts, step.Transitions.Select(t => t.Value.GetString()));
        Assert.All(step.Transitions, t => Assert.Equal(("verdict", Flow.End, t.Value.GetString(), t.Value.GetString()), (t.Field, t.Target, t.Outcome, t.Closes)));
        Assert.Equal(verdicts, delivery.Resolutions);
        Assert.Empty(delivery.FlowBindings);
        Assert.Empty(delivery.Moves);
        Assert.DoesNotContain(delivery.Name, new[] { SoftwareTypes.Task.Name, SoftwareTypes.Idea.Name });
    }
}
