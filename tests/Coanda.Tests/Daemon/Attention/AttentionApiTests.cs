using System.Net;
using System.Text.Json;
using Coanda.Cli;
using Coanda.Core;
using Coanda.Core.Registry;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Attention;
using Coanda.Daemon.Modules;
using Coanda.Modules.Software;
using Coanda.Tests.Daemon.FlowRuns;
using Coanda.Tests.Daemon.Modules;
using Fisher;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Daemon.Attention;

/// <summary>
/// The attention query through the loopback API, as a person and as a module. The flow runs are written
/// before the daemon starts and left paused, ended, or stopped, so the daemon advances none of them.
/// </summary>
public sealed class AttentionApiTests
{
    private const string Alpha = "alpha";
    private const string Beta = "beta";
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<AttentionListTests.Seeded> SeedAsync(NodeHome home)
    {
        await using IDocumentStore store = await SeededStore.OpenAsync(home.DatabasePath, SoftwareDefinitions.All);
        var clock = new AttentionListTests.Clock();
        AttentionListTests.Seeded seeded = await AttentionListTests.SeedAsync(store, clock, withRunning: false);
        await ProjectServices.Software(store, clock).SetModulesAsync(Principal.LocalOwner, Beta, [], None);
        return seeded;
    }

    [Fact]
    public async Task A_person_lists_every_projects_paused_flow_runs_or_one_projects_and_an_unregistered_project_is_refused()
    {
        using var temp = new TemporaryHome();
        AttentionListTests.Seeded seeded = await SeedAsync(temp.Home);
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);

        List<AttentionView> all = await client.GetAsync<List<AttentionView>>("/attention", None);
        Assert.Equal([seeded.Early, seeded.Middle, seeded.Late], all.Select(v => v.FlowRunId));
        AttentionView early = all[0];
        Assert.Equal(Alpha, early.Project);
        Assert.Equal(seeded.EarlyParcel, early.ParcelId);
        Assert.Equal("Early", early.ParcelTitle);
        Assert.Equal("build", early.FlowName);
        Assert.Equal("build", early.Step);
        Assert.Equal("Waiting on the API owner", early.Reason);
        Assert.Equal("Resume it once they answer", early.Lever);
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 9, 10, 0, TimeSpan.Zero), early.PausedAt);

        List<AttentionView> alpha = await client.GetAsync<List<AttentionView>>($"/attention?project={Alpha}", None);
        Assert.Equal([seeded.Early, seeded.Late], alpha.Select(v => v.FlowRunId));

        DomainException unregistered = await Assert.ThrowsAsync<DomainException>(() => client.GetAsync<List<AttentionView>>("/attention?project=gamma", None));
        Assert.Equal("Project 'gamma' is not registered; register it with coa project add gamma [--repo <url>].", unregistered.Message);

        // A project named with no value is refused rather than read as none named.
        DomainException blank = await Assert.ThrowsAsync<DomainException>(() => client.GetAsync<List<AttentionView>>("/attention?project=", None));
        Assert.Equal("A project name is required; none was given.", blank.Message);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_modules_token_is_answered_for_the_projects_its_module_is_switched_on_for_and_refused_elsewhere()
    {
        using var temp = new TemporaryHome();
        AttentionListTests.Seeded seeded = await SeedAsync(temp.Home);
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        string token = await daemon.Services.GetRequiredService<ModuleTokens>().MintAsync(SoftwareSteps.Module, None);
        using var http = new HttpClient { BaseAddress = new Uri(daemon.Info.BaseAddress) };

        (HttpStatusCode status, string body) = await SendAsync(http, token, "/attention");
        Assert.Equal(HttpStatusCode.OK, status);
        List<AttentionView>? views = JsonSerializer.Deserialize<List<AttentionView>>(body, JsonSerializerOptions.Web);
        Assert.NotNull(views);
        Assert.Equal([seeded.Early, seeded.Late], views.Select(v => v.FlowRunId));

        (HttpStatusCode refusedStatus, string refused) = await SendAsync(http, token, $"/attention?project={Beta}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refusedStatus);
        Assert.Equal(ModuleNode.NotSwitchedOn(SoftwareSteps.Module, Beta), JsonSerializer.Deserialize<ErrorView>(refused, JsonSerializerOptions.Web)?.Error);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_follow_held_after_a_failed_start_is_answered_apart_from_the_paused_flow_runs_naming_its_kind()
    {
        using var temp = new TemporaryHome();
        AttentionListTests.Seeded seeded;
        Guid parcelId;
        Guid followed;
        await using (IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath, SoftwareDefinitions.All))
        {
            var clock = new AttentionListTests.Clock();
            seeded = await AttentionListTests.SeedAsync(store, clock, withRunning: false);
            (parcelId, followed) = await AttentionListTests.HeldFollowAsync(
                store, clock, Alpha, "Held after a failed start", "The seeded failure", new DateTimeOffset(2026, 11, 20, 9, 40, 0, TimeSpan.Zero));
        }

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, FailingHeldFollow(), None);
        using var client = new DaemonClient(temp.Home);
        await HeldWithDaemonFailureAsync(client);

        HeldView held = Assert.Single(await client.GetAsync<List<HeldView>>("/attention/held", None));
        Assert.Equal(HeldView.FollowKind, held.Kind);
        Assert.Equal(Alpha, held.Project);
        Assert.Equal(parcelId, held.ParcelId);
        Assert.Equal("Held after a failed start", held.ParcelTitle);
        HeldFollowView follow = Assert.IsType<HeldFollowView>(held.Follow);
        Assert.Equal(AttentionListTests.HeldFlow, follow.Flow);
        Assert.Equal(followed, follow.FollowedFlowRunId);
        Assert.Equal(DaemonFailure, follow.Failure);
        Assert.Equal(HeldFollow.RetrySentence, follow.Retry);

        Assert.Equal([held], await client.GetAsync<List<HeldView>>($"/attention/held?project={Alpha}", None));
        Assert.Empty(await client.GetAsync<List<HeldView>>($"/attention/held?project={Beta}", None));

        // The paused flow runs are answered as before, with no held follow among them.
        List<AttentionView> paused = await client.GetAsync<List<AttentionView>>("/attention", None);
        Assert.Equal([seeded.Early, seeded.Middle, seeded.Late], paused.Select(v => v.FlowRunId));
        Assert.DoesNotContain(paused, v => v.ParcelId == parcelId);

        // On the wire, the entry names its kind and keeps a follow's members in a member of their own.
        using var http = new HttpClient { BaseAddress = new Uri(daemon.Info.BaseAddress) };
        (HttpStatusCode status, string body) = await SendAsync(http, daemon.Info.Token, "/attention/held");
        Assert.Equal(HttpStatusCode.OK, status);
        using JsonDocument wire = JsonDocument.Parse(body);
        JsonElement entry = Assert.Single(wire.RootElement.EnumerateArray());
        Assert.Equal(["kind", "project", "parcelId", "parcelTitle", "follow"], entry.EnumerateObject().Select(p => p.Name));
        Assert.Equal("follow", entry.GetProperty("kind").GetString());
        Assert.Equal(
            ["flow", "followedFlowRunId", "failure", "failedAt", "retry"],
            entry.GetProperty("follow").EnumerateObject().Select(p => p.Name));

        DomainException unregistered = await Assert.ThrowsAsync<DomainException>(() => client.GetAsync<List<HeldView>>("/attention/held?project=gamma", None));
        Assert.Equal("Project 'gamma' is not registered; register it with coa project add gamma [--repo <url>].", unregistered.Message);

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_held_parcel_is_answered_apart_from_the_paused_flow_runs_with_its_blockers_and_lever_under_the_project_rules()
    {
        using var temp = new TemporaryHome();
        AttentionListTests.Seeded seeded;
        AttentionListTests.HeldParcelSeed alpha;
        AttentionListTests.HeldParcelSeed beta;
        DateTimeOffset heldAt = new(2026, 11, 20, 9, 40, 0, TimeSpan.Zero);
        await using (IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath, SoftwareDefinitions.All))
        {
            var clock = new AttentionListTests.Clock();
            seeded = await AttentionListTests.SeedAsync(store, clock, withRunning: false);
            alpha = await AttentionListTests.HeldParcelAsync(store, clock, Alpha, "Held in alpha", heldAt);
            beta = await AttentionListTests.HeldParcelAsync(store, clock, Beta, "Held in beta", heldAt.AddMinutes(5));
            await ProjectServices.Software(store, clock).SetModulesAsync(Principal.LocalOwner, Beta, [], None);
        }

        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        using var client = new DaemonClient(temp.Home);

        List<HeldView> all = await client.GetAsync<List<HeldView>>("/attention/held", None);
        Assert.Equal([alpha.ParcelId, beta.ParcelId], all.Select(h => h.ParcelId));
        HeldView held = all[0];
        Assert.Equal((HeldView.ParcelKind, Alpha, "Held in alpha"), (held.Kind, held.Project, held.ParcelTitle));
        Assert.Null(held.Follow);
        HeldParcelView parcel = Assert.IsType<HeldParcelView>(held.Parcel);
        Assert.Equal(("build", "build", heldAt), (parcel.Stage, parcel.Flow, parcel.HeldAt));
        Assert.Equal([alpha.Abandoned, alpha.Unheld], parcel.NotReleasing.Select(b => b.ParcelId));
        HeldBlockerView abandoned = parcel.NotReleasing[0];
        Assert.Equal(("abandoned", true), (abandoned.Resolution, abandoned.TypeVersionHeld));
        Assert.Equal($"{Ids.Short(alpha.Abandoned)} is closed as 'abandoned', which its type 'task' does not list as releasing", abandoned.Why);
        HeldBlockerView unheld = parcel.NotReleasing[1];
        Assert.Equal(("completed", AttentionListTests.UnheldTypeHash, false), (unheld.Resolution, unheld.TypeHash, unheld.TypeVersionHeld));
        Assert.Contains("which this node does not hold", unheld.Why, StringComparison.Ordinal);
        Assert.Equal([alpha.Open], parcel.StillOpen);
        Assert.Equal($"Start flow 'build' on the parcel by hand (coa flow start build --parcel {Ids.Short(alpha.ParcelId)} --project {Alpha}), or close the parcel.", parcel.Lever);

        Assert.Equal([alpha.ParcelId], (await client.GetAsync<List<HeldView>>($"/attention/held?project={Alpha}", None)).Select(h => h.ParcelId));
        Assert.Equal([beta.ParcelId], (await client.GetAsync<List<HeldView>>($"/attention/held?project={Beta}", None)).Select(h => h.ParcelId));

        // The paused flow runs are answered as before, with no held parcel among them.
        List<AttentionView> paused = await client.GetAsync<List<AttentionView>>("/attention", None);
        Assert.Equal([seeded.Early, seeded.Middle, seeded.Late], paused.Select(v => v.FlowRunId));
        Assert.DoesNotContain(paused, v => v.ParcelId == alpha.ParcelId || v.ParcelId == beta.ParcelId);

        // On the wire, the entry names its kind and keeps a held parcel's members in a member of their own.
        using var http = new HttpClient { BaseAddress = new Uri(daemon.Info.BaseAddress) };
        (HttpStatusCode status, string body) = await SendAsync(http, daemon.Info.Token, $"/attention/held?project={Alpha}");
        Assert.Equal(HttpStatusCode.OK, status);
        using JsonDocument wire = JsonDocument.Parse(body);
        JsonElement entry = Assert.Single(wire.RootElement.EnumerateArray());
        Assert.Equal(["kind", "project", "parcelId", "parcelTitle", "parcel"], entry.EnumerateObject().Select(p => p.Name));
        Assert.Equal("parcel", entry.GetProperty("kind").GetString());
        Assert.Equal(
            ["stage", "flow", "notReleasing", "stillOpen", "reason", "lever", "heldAt"],
            entry.GetProperty("parcel").EnumerateObject().Select(p => p.Name));

        // A module's token is answered only for the projects its module is switched on for.
        string token = await daemon.Services.GetRequiredService<ModuleTokens>().MintAsync(SoftwareSteps.Module, None);
        (HttpStatusCode moduleStatus, string moduleBody) = await SendAsync(http, token, "/attention/held");
        Assert.Equal(HttpStatusCode.OK, moduleStatus);
        Assert.Equal([alpha.ParcelId], JsonSerializer.Deserialize<List<HeldView>>(moduleBody, JsonSerializerOptions.Web)?.Select(h => h.ParcelId));
        (HttpStatusCode refusedStatus, string refused) = await SendAsync(http, token, $"/attention/held?project={Beta}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refusedStatus);
        Assert.Equal(ModuleNode.NotSwitchedOn(SoftwareSteps.Module, Beta), JsonSerializer.Deserialize<ErrorView>(refused, JsonSerializerOptions.Web)?.Error);

        await daemon.StopAsync(None);
    }

    /// <summary>The message the daemon's start of a held follow fails with in these tests.</summary>
    internal const string DaemonFailure = "The daemon could not start the held follow.";

    /// <summary>
    /// Options that fail every start of <see cref="AttentionListTests.HeldFlow"/> from a follow queue, so the follow a
    /// test writes before the daemon starts stays held after the start's resume of its queue.
    /// </summary>
    internal static DaemonOptions FailingHeldFollow() => new()
    {
        DeferredFollowStarting = (start, _) =>
            start.Flow == AttentionListTests.HeldFlow
                ? throw new InvalidOperationException(DaemonFailure)
                : Task.CompletedTask,
    };

    /// <summary>Waits until the daemon's start has retried the held follow, so it is listed with <see cref="DaemonFailure"/>.</summary>
    internal static Task HeldWithDaemonFailureAsync(DaemonClient client) =>
        FlowRunDriver.UntilAsync(
            async () => (await client.GetAsync<List<HeldView>>("/attention/held", None)).Any(h => h.Follow?.Failure == DaemonFailure),
            "the daemon's start retries the held follow and fails");

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpClient http, string token, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(DaemonHost.TokenHeader, token);
        using HttpResponseMessage response = await http.SendAsync(request, None);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(None));
    }
}
