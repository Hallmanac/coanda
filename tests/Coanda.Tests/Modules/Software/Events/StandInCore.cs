using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Coanda.Modules.Software;
using Coanda.Sdk.Client;
using Coanda.Sdk.Contract;

namespace Coanda.Tests.Modules.Software.Events;

/// <summary>
/// The core's API as the software module's client sees it, in memory: it answers a project's record, the
/// module's settings in it, and its parcel list from what the test holds, and records every event the
/// module sends, answering it as the core would, the first event recorded for a kind and external id
/// standing. A project, a list, or an event the test refuses is answered with the core's error document.
/// </summary>
internal sealed class StandInCore
{
    public static readonly CoreApiOptions Options = new(new Uri("http://127.0.0.1:47199"), "module-token");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Lock gate = new();
    private readonly Dictionary<string, CoreProject> projects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CoreModuleSettings> settings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<CoreParcel>> parcels = new(StringComparer.Ordinal);
    private readonly HashSet<string> refusedLists = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> refusedEvents = [];
    private readonly List<RecordedEvent> sent = [];

    /// <summary>Every event the module sent, in order, refused ones included.</summary>
    public IReadOnlyList<RecordedEvent> Sent
    {
        get
        {
            lock (gate)
            {
                return [.. sent];
            }
        }
    }

    /// <summary>A client of this stand-in, as the module's factory would build one.</summary>
    public CoreApiClient Client() => new(new HttpClient(new Handling(this)), Options);

    /// <summary>
    /// Holds <paramref name="project"/> with <paramref name="repos"/> (one repo named <paramref name="repo"/> at
    /// <paramref name="remote"/> when none are given), the module's primary branch setting naming
    /// <paramref name="primary"/> for every repo unless it is null, its review requesters setting holding
    /// <paramref name="requesters"/> unless it is null, and no credential profile selected. Holding a project
    /// again replaces what was held for it, its parcels apart.
    /// </summary>
    public StandInCore Project(
        string project,
        string? primary = "main",
        string repo = "repo",
        string remote = "https://github.com/example/repo.git",
        long[]? requesters = null,
        params CoreRepo[] repos)
    {
        IReadOnlyList<CoreRepo> held = repos.Length == 0 ? [new CoreRepo(repo, remote)] : repos;
        JsonElement? branches = primary is null
            ? null
            : JsonSerializer.SerializeToElement(held.ToDictionary(r => r.Name, _ => primary));
        lock (gate)
        {
            projects[project] = new CoreProject(project, held);
            settings[project] = new CoreModuleSettings(
                project,
                SoftwareSteps.Module,
                [
                    new CoreReplicatedSetting(SoftwareSettings.PrimaryBranch, false, primary is null ? "Unset" : "Set", branches),
                    new CoreReplicatedSetting(
                        SoftwareSettings.ReviewRequesters, false, requesters is null ? "Unset" : "Set", requesters is null ? null : JsonSerializer.SerializeToElement(requesters)),
                ],
                new CoreCredentialProfile(true, "Default", null));
            parcels.TryAdd(project, []);
        }

        return this;
    }

    /// <summary>
    /// Holds a task in <paramref name="project"/> naming the pull request <paramref name="pullRequest"/> in its
    /// field (none when null), its repos field naming <paramref name="repos"/> (or, with <paramref name="declaresRepos"/>
    /// false, its type declaring no repos field), and closed with <paramref name="resolution"/> when one is given.
    /// </summary>
    public CoreParcel Parcel(string project, string? pullRequest, string[]? repos = null, bool declaresRepos = true, string? resolution = null)
    {
        List<CoreParcelField> fields =
        [
            new("objective", "text", null),
            new("pull-request", "reference", pullRequest is null ? null : CoreFieldValue.OfReference(pullRequest, $"https://github.com/example/repo/pull/{pullRequest}")),
        ];
        if (declaresRepos)
        {
            fields.Add(new CoreParcelField(SoftwareSettings.ReposField, "text-list", new CoreFieldValue(Items: repos ?? [])));
        }

        var parcel = new CoreParcel(Guid.CreateVersion7(), project, "task", resolution is null ? "review" : "closed", "A task", null, fields, resolution);
        lock (gate)
        {
            parcels[project].Add(parcel);
        }

        return parcel;
    }

    /// <summary>Answers every read of <paramref name="project"/>'s parcel list with a refusal.</summary>
    public void RefuseList(string project)
    {
        lock (gate)
        {
            refusedLists.Add(project);
        }
    }

    /// <summary>Answers reads of <paramref name="project"/>'s parcel list again.</summary>
    public void AllowList(string project)
    {
        lock (gate)
        {
            refusedLists.Remove(project);
        }
    }

    /// <summary>Refuses every event that names <paramref name="parcelId"/>.</summary>
    public void RefuseEventsOn(Guid parcelId)
    {
        lock (gate)
        {
            refusedEvents.Add(parcelId);
        }
    }

    private async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Uri uri = request.RequestUri ?? throw new InvalidOperationException("A request with no URI.");
        string? project = System.Web.HttpUtility.ParseQueryString(uri.Query)["project"];
        string path = uri.AbsolutePath;
        if (request.Method == HttpMethod.Post && path == "/events")
        {
            RecordedEvent recorded = await (request.Content ?? throw new InvalidOperationException("An event with no body.")).ReadFromJsonAsync<RecordedEvent>(Json, cancellationToken)
                ?? throw new InvalidOperationException("An empty event.");
            lock (gate)
            {
                sent.Add(recorded);
                if (recorded.ParcelId is { } parcelId && refusedEvents.Contains(parcelId))
                {
                    return Error(HttpStatusCode.BadRequest, "The stand-in core refuses events on this parcel.");
                }

                return Answer(new CoreExternalEvent(
                    Guid.CreateVersion7(), recorded.Project, recorded.Kind, recorded.ExternalId, recorded.ParcelId, recorded.Fields, "module:software", DateTimeOffset.UtcNow));
            }
        }

        lock (gate)
        {
            return (request.Method.Method, path) switch
            {
                ("GET", _) when path.StartsWith("/projects/", StringComparison.Ordinal) =>
                    projects.TryGetValue(Uri.UnescapeDataString(path["/projects/".Length..]), out CoreProject? held)
                        ? Answer(held)
                        : Error(HttpStatusCode.NotFound, "No such project."),
                ("GET", "/project-modules") when project is not null && settings.TryGetValue(project, out CoreModuleSettings? shown) => Answer(shown),
                ("GET", "/parcels") when project is not null && refusedLists.Contains(project) =>
                    Error(HttpStatusCode.InternalServerError, "The stand-in core refuses to list this project's parcels."),
                ("GET", "/parcels") when project is not null && parcels.TryGetValue(project, out List<CoreParcel>? listed) => Answer(listed.ToList()),
                _ => Error(HttpStatusCode.NotFound, $"The stand-in core holds nothing at {request.Method} {uri.PathAndQuery}."),
            };
        }
    }

    private static HttpResponseMessage Answer<T>(T body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body, options: Json) };

    private static HttpResponseMessage Error(HttpStatusCode status, string error) => new(status) { Content = JsonContent.Create(new { error }, options: Json) };

    private sealed class Handling(StandInCore core) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            core.AnswerAsync(request, cancellationToken);
    }
}
