using System.Text.Json;
using Coanda.Sdk.Contract;
using Coanda.Sdk.Hosting;
using Coanda.Tests.Daemon.Modules;

namespace Coanda.Tests.Sdk.Hosting;

/// <summary>
/// The SDK's stock module, built for a module directory with no code of the module's own: it describes
/// nothing but the version its <c>module.json</c> records, does nothing on health, stop, watch, and feed,
/// knows no dispatch, and answers a dispatch handed to it directly with a pause read from the request alone.
/// </summary>
public sealed class StockModuleTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task Describe_answers_the_module_api_version_and_the_manifests_version_and_nothing_else()
    {
        using StandInModuleDirectory notes = StandInModuleDirectory.Write("notes", "2.3.4");
        var module = new StockModule("notes", notes.Path);

        DescribeAnswer answer = await module.DescribeAsync(None);

        Assert.Equal((ModuleApi.Version, "2.3.4"), (answer.ModuleApiVersion, answer.Version));
        Assert.Empty(answer.Steps);
        Assert.Empty(answer.EventKinds);
        Assert.Empty(answer.Subscriptions);
        Assert.Empty(answer.SettingsSchema.Replicated);
        Assert.Null(answer.SettingsSchema.CredentialProfile);
        Assert.Null(answer.FeedFrom);
    }

    [Fact]
    public async Task Describe_reads_the_manifest_again_when_asked_again()
    {
        using StandInModuleDirectory notes = StandInModuleDirectory.Write("notes", "1.0.0");
        var module = new StockModule("notes", notes.Path);
        Assert.Equal("1.0.0", (await module.DescribeAsync(None)).Version);

        notes.WriteManifest("notes", "1.1.0");

        Assert.Equal("1.1.0", (await module.DescribeAsync(None)).Version);
    }

    [Fact]
    public async Task A_manifest_that_cannot_be_read_is_refused_naming_its_path()
    {
        using StandInModuleDirectory notes = StandInModuleDirectory.Write("notes", "1.0.0");
        string manifest = Path.Combine(notes.Path, StockModule.ManifestFile);
        await File.WriteAllTextAsync(manifest, "{ \"name\": \"notes\" }", None);
        var module = new StockModule("notes", notes.Path);

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => module.DescribeAsync(None));

        Assert.StartsWith($"The module manifest at '{manifest}' cannot be read: ", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Health_stop_watch_and_feed_complete_and_status_is_unknown()
    {
        using StandInModuleDirectory notes = StandInModuleDirectory.Write("notes", "1.0.0");
        var module = new StockModule("notes", notes.Path);
        Guid dispatch = Guid.CreateVersion7();

        await module.HealthAsync(None);
        await module.StopAsync(new StopRequest(dispatch), None);
        await module.WatchAsync(new WatchRequest("alpha", []), None);
        await module.FeedAsync(new FeedDelivery([]), None);
        StatusAnswer status = await module.StatusAsync(new StatusRequest(dispatch), None);

        Assert.IsType<StatusAnswer.Unknown>(status);
    }

    [Fact]
    public async Task A_dispatch_is_paused_naming_its_step_and_saying_the_module_brings_no_steps()
    {
        // The directory does not exist: the answer is read from the request alone, and there is no core to read.
        var module = new StockModule("notes", Path.Combine(Path.GetTempPath(), "coanda-tests", $"absent-{Guid.CreateVersion7():N}"));
        var request = new DispatchRequest(
            "alpha", Guid.CreateVersion7(), Guid.CreateVersion7(), "notes/file", 1, Guid.CreateVersion7(), false, "/work", new Dictionary<string, JsonElement>());

        DispatchAnswer answer = await module.DispatchAsync(request, None);

        DispatchAnswer.Paused paused = Assert.IsType<DispatchAnswer.Paused>(answer);
        Assert.Equal("Step 'notes/file' was dispatched to module 'notes', which brings no steps.", paused.Reason);
        Assert.False(string.IsNullOrWhiteSpace(paused.Lever));
    }
}
