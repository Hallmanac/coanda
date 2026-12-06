using System.Text.Json;
using System.Text.Json.Nodes;
using Coanda.Core;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.SystemSteps;
using Coanda.Tests.Daemon.FlowRuns;
using static Coanda.Tests.Daemon.Triggers.DerivedWaiting;
using static Coanda.Tests.Daemon.Triggers.TriggerFiring;

namespace Coanda.Tests.Daemon.SystemSteps;

/// <summary>
/// The wait-for-derived-parcels step dispatched on its own against a seeded flow run: which parcels it waits on, read from
/// the flow run's own derive-parcels results alone, and what it answers for each standing of those parcels.
/// </summary>
public sealed class WaitForDerivedParcelsSystemStepTests
{
    [Fact]
    public async Task The_step_waits_on_the_union_of_every_derive_result_in_derived_order_and_on_nothing_derived_another_way()
    {
        using var temp = new TemporaryHome();
        await SeedAsync(temp, async seeded =>
        {
            await FlowAsync(seeded.Store, Fan);
            Guid parcelId = await TaskAsync(seeded.Store, "Fanned out");
            Guid flowRunId = (await seeded.FlowRuns.StartAsync(Principal.LocalOwner, Project, parcelId, Fan.Name, None)).Id;
            Guid a = await ChildAsync(seeded, parcelId, flowRunId, "A");
            Guid b = await ChildAsync(seeded, parcelId, flowRunId, "B");
            Guid c = await ChildAsync(seeded, parcelId, flowRunId, "C");

            await RecordAsync(seeded, flowRunId, "derive", Derived(a, b), enter: false);

            // A derive that lists nothing, and one that failed and lists no parcel ids, contribute nothing.
            await RecordAsync(seeded, flowRunId, "derive", Derived());
            await RecordAsync(seeded, flowRunId, "derive", SystemStepAnswer.FailedWith(CoreSystemSteps.DeriveParcels, "Refused."));

            // A first wait covers the first batch.
            await seeded.FlowRuns.StartStepAsync(FlowRunAdvancer.PrincipalFor(flowRunId), Project, flowRunId, "wait", None);
            Assert.Equal([a, b], ChildrenOf(await DispatchAsync(seeded, flowRunId, resumed: true)));

            // A second derive lists a child already derived and a new one; a later wait covers both batches, each child once.
            await RecordAsync(seeded, flowRunId, "derive", Derived(b, c));

            // A parcel derived from the flow run's parcel and the flow run by other means, and parcel ids another step's
            // result lists, are not waited on.
            Guid bystander = await ChildAsync(seeded, parcelId, flowRunId, "Bystander");
            await seeded.FlowRuns.StartStepAsync(FlowRunAdvancer.PrincipalFor(flowRunId), Project, flowRunId, "approve", None);
            await seeded.FlowRuns.RecordResultAsync(
                Principal.LocalOwner, Project, flowRunId, "approve", CoreSystemSteps.WaitForHuman,
                JsonSerializer.SerializeToElement(new { verdict = "done", parcelIds = new[] { bystander.ToString() } }), None);

            await seeded.FlowRuns.StartStepAsync(FlowRunAdvancer.PrincipalFor(flowRunId), Project, flowRunId, "wait", None);
            FlowRun flowRun = await seeded.FlowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None) ?? throw new InvalidOperationException("No flow run.");
            Assert.Equal([a, b, c], DerivedParcelsWait.Children(flowRun));
            Assert.Equal([a, b, c], ChildrenOf(await DispatchAsync(seeded, flowRunId, resumed: true)));
        });
    }

    [Theory]
    [InlineData("completed", "completed", "alike", "completed")]
    [InlineData("completed", "duplicate", "mixed", null)]
    public async Task Children_all_closed_answer_done_on_the_first_dispatch_without_pausing(string first, string second, string settled, string? resolution)
    {
        using var temp = new TemporaryHome();
        await SeedAsync(temp, async seeded =>
        {
            (Guid flowRunId, IReadOnlyList<Guid> children) = await AtWaitAsync(seeded, 2);
            await CloseAsync(seeded.Store, children[0], imported: false, first);
            await CloseAsync(seeded.Store, children[1], imported: false, second);

            JsonElement result = Done(await DispatchAsync(seeded, flowRunId, resumed: false));
            Assert.Equal(settled, result.GetProperty(WaitForDerivedParcelsSystemStep.SettledMember).GetString());
            Assert.Equal(resolution, result.TryGetProperty(WaitForDerivedParcelsSystemStep.ResolutionMember, out JsonElement shared) ? shared.GetString() : null);
            Assert.Equal(CoreSystemSteps.WaitForDerivedParcels, result.GetProperty("systemStep").GetString());
            JsonElement child = result.GetProperty(WaitForDerivedParcelsSystemStep.ChildrenMember)[0];
            Assert.Equal(
                (children[0].ToString(), "task", "Child 1", first),
                (child.GetProperty("id").GetString(), child.GetProperty("type").GetString(), child.GetProperty("title").GetString(), child.GetProperty("resolution").GetString()));
        });
    }

    [Fact]
    public async Task A_flow_run_that_derived_nothing_answers_none_on_the_first_dispatch()
    {
        using var temp = new TemporaryHome();
        await SeedAsync(temp, async seeded =>
        {
            (Guid flowRunId, _) = await AtWaitAsync(seeded, 0);

            JsonElement result = Done(await DispatchAsync(seeded, flowRunId, resumed: false));
            Assert.Equal(WaitForDerivedParcelsSystemStep.NoChildren, result.GetProperty(WaitForDerivedParcelsSystemStep.SettledMember).GetString());
            Assert.False(result.TryGetProperty(WaitForDerivedParcelsSystemStep.ResolutionMember, out _));
            Assert.Equal(0, result.GetProperty(WaitForDerivedParcelsSystemStep.ChildrenMember).GetArrayLength());
        });
    }

    [Fact]
    public async Task An_open_child_pauses_with_how_many_are_open_and_a_resume_answers_open_with_its_resolution_null()
    {
        using var temp = new TemporaryHome();
        await SeedAsync(temp, async seeded =>
        {
            (Guid flowRunId, IReadOnlyList<Guid> children) = await AtWaitAsync(seeded, 3);
            await CloseAsync(seeded.Store, children[0], imported: false);

            SystemStepAnswer.Paused paused = Assert.IsType<SystemStepAnswer.Paused>(await DispatchAsync(seeded, flowRunId, resumed: false));
            Assert.Equal("Step 'wait' waits for the 3 parcel(s) this flow run derived to close, and 2 are still open.", paused.Reason);
            Assert.Equal(WaitForDerivedParcelsSystemStep.Lever("wait"), paused.Lever);
            Assert.Contains("with the derived parcels as they stand", paused.Lever, StringComparison.Ordinal);

            JsonElement result = Done(await DispatchAsync(seeded, flowRunId, resumed: true));
            Assert.Equal(WaitForDerivedParcelsSystemStep.Open, result.GetProperty(WaitForDerivedParcelsSystemStep.SettledMember).GetString());
            Assert.False(result.TryGetProperty(WaitForDerivedParcelsSystemStep.ResolutionMember, out _));
            Assert.Equal(
                ["completed", null, null],
                result.GetProperty(WaitForDerivedParcelsSystemStep.ChildrenMember).EnumerateArray().Select(c => c.GetProperty("resolution").GetString()));
        });
    }

    [Fact]
    public async Task A_child_this_nodes_record_does_not_hold_counts_as_open_with_its_type_title_and_resolution_null()
    {
        using var temp = new TemporaryHome();
        await SeedAsync(temp, async seeded =>
        {
            await FlowAsync(seeded.Store, Fan);
            Guid parcelId = await TaskAsync(seeded.Store, "Fanned out");
            Guid flowRunId = (await seeded.FlowRuns.StartAsync(Principal.LocalOwner, Project, parcelId, Fan.Name, None)).Id;
            Guid unseen = Ids.New();
            await RecordAsync(seeded, flowRunId, "derive", Derived(unseen), enter: false);
            await seeded.FlowRuns.StartStepAsync(FlowRunAdvancer.PrincipalFor(flowRunId), Project, flowRunId, "wait", None);

            Assert.Contains("1 is still open", Assert.IsType<SystemStepAnswer.Paused>(await DispatchAsync(seeded, flowRunId, resumed: false)).Reason, StringComparison.Ordinal);
            JsonElement result = Done(await DispatchAsync(seeded, flowRunId, resumed: true));
            Assert.Equal(WaitForDerivedParcelsSystemStep.Open, result.GetProperty(WaitForDerivedParcelsSystemStep.SettledMember).GetString());
            JsonElement child = Assert.Single(result.GetProperty(WaitForDerivedParcelsSystemStep.ChildrenMember).EnumerateArray());
            Assert.Equal(unseen.ToString(), child.GetProperty("id").GetString());
            Assert.All(new[] { "type", "title", "resolution" }, member => Assert.Equal(JsonValueKind.Null, child.GetProperty(member).ValueKind));
        });
    }

    [Fact]
    public async Task A_resume_after_every_child_closed_answers_as_the_children_closed()
    {
        using var temp = new TemporaryHome();
        await SeedAsync(temp, async seeded =>
        {
            (Guid flowRunId, IReadOnlyList<Guid> children) = await AtWaitAsync(seeded, 2);
            await CloseAsync(seeded.Store, children[0], imported: false, "superseded");
            await CloseAsync(seeded.Store, children[1], imported: false, "superseded");

            JsonElement result = Done(await DispatchAsync(seeded, flowRunId, resumed: true));
            Assert.Equal(WaitForDerivedParcelsSystemStep.Alike, result.GetProperty(WaitForDerivedParcelsSystemStep.SettledMember).GetString());
            Assert.Equal("superseded", result.GetProperty(WaitForDerivedParcelsSystemStep.ResolutionMember).GetString());
        });
    }

    /// <summary>Starts <see cref="Fan"/> on a new task, derives <paramref name="count"/> children, and enters the wait step.</summary>
    private static async Task<(Guid FlowRun, IReadOnlyList<Guid> Children)> AtWaitAsync(Seeded seeded, int count)
    {
        await FlowAsync(seeded.Store, Fan);
        Guid parcelId = await TaskAsync(seeded.Store, "Fanned out");
        Guid flowRunId = (await seeded.FlowRuns.StartAsync(Principal.LocalOwner, Project, parcelId, Fan.Name, None)).Id;
        IReadOnlyList<Guid> children = await DeriveAsync(seeded, flowRunId, parcelId, count);
        await seeded.FlowRuns.StartStepAsync(FlowRunAdvancer.PrincipalFor(flowRunId), Project, flowRunId, "wait", None);
        return (flowRunId, children);
    }

    private static async Task<Guid> ChildAsync(Seeded seeded, Guid parcelId, Guid flowRunId, string title) =>
        (await seeded.Parcels.AddAsync(Principal.LocalOwner, Project, "task", title, null, null, new DerivedFrom(parcelId, flowRunId), None)).Id;

    private static SystemStepAnswer.Done Derived(params Guid[] ids) =>
        SystemStepAnswer.DoneWith(
            CoreSystemSteps.DeriveParcels,
            (DeriveParcelsSystemStep.FromArgument, "derive"),
            (DeriveParcelsSystemStep.ParcelIdsMember, new JsonArray([.. ids.Select(id => (JsonNode?)id.ToString())])));

    /// <summary>Enters <paramref name="step"/> unless told not to, dispatches it, and records <paramref name="outcome"/> as the dispatch's outcome.</summary>
    private static async Task RecordAsync(Seeded seeded, Guid flowRunId, string step, SystemStepAnswer outcome, bool enter = true)
    {
        Principal runner = FlowRunAdvancer.PrincipalFor(flowRunId);
        if (enter)
        {
            await seeded.FlowRuns.StartStepAsync(runner, Project, flowRunId, step, None);
        }

        FlowRun dispatched = await seeded.FlowRuns.DispatchedAsync(runner, Project, flowRunId, step, None);
        await seeded.FlowRuns.RecordOutcomeAsync(
            runner, Project, flowRunId, dispatched.Current?.DispatchId ?? throw new InvalidOperationException("No dispatch id."), outcome, None);
    }

    private static async Task<SystemStepAnswer> DispatchAsync(Seeded seeded, Guid flowRunId, bool resumed)
    {
        FlowRun flowRun = await seeded.FlowRuns.ShowAsync(Principal.LocalOwner, Project, flowRunId, None) ?? throw new InvalidOperationException("No flow run.");
        var request = new SystemStepDispatch(
            FlowRunAdvancer.PrincipalFor(flowRunId), Project, flowRunId, flowRun.ParcelId, Fan, Fan.Step("wait") ?? throw new InvalidOperationException("No wait step."),
            resumed, Visit: 1, DispatchId: Ids.New(), WorkPath: string.Empty);
        return await new WaitForDerivedParcelsSystemStep(seeded.Parcels, seeded.FlowRuns).DispatchAsync(request, None);
    }

    private static JsonElement Done(SystemStepAnswer answer)
    {
        JsonElement result = Assert.IsType<SystemStepAnswer.Done>(answer).Result;
        Assert.Equal(SystemStepAnswer.DoneVerdict, result.GetProperty(SystemStepAnswer.Verdict).GetString());
        return result;
    }

    private static IReadOnlyList<Guid> ChildrenOf(SystemStepAnswer answer) =>
        [.. Done(answer).GetProperty(WaitForDerivedParcelsSystemStep.ChildrenMember).EnumerateArray().Select(c => Guid.Parse(c.GetProperty("id").GetString() ?? string.Empty))];
}
