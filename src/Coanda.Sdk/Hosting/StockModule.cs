using System.Text.Json;
using Coanda.Sdk.Contract;

namespace Coanda.Sdk.Hosting;

/// <summary>
/// A module with no code of its own, built for any module directory: the host reads its
/// <c>module.json</c>, imports its definitions, and holds its skills, so all this module does is answer
/// the module API's calls. It describes no steps, no event kinds, no subscriptions, and no settings, with
/// the version its directory's <c>module.json</c> records; it completes health, stop, watch, and feed
/// without doing anything and answers status as unknown. Nothing dispatches to a module that describes
/// no steps, so a dispatch it is handed directly is answered with a pause, read from the request alone.
/// </summary>
public sealed class StockModule : IModule
{
    /// <summary>The file in the module's directory that records its name and version.</summary>
    public const string ManifestFile = "module.json";

    /// <summary>A module hosted as <paramref name="name"/>, whose <c>module.json</c> is in <paramref name="directory"/>.</summary>
    public StockModule(string name, string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Name = name;
        DirectoryPath = directory;
    }

    /// <summary>The name the module is hosted as, the prefix any step of it would carry.</summary>
    public string Name { get; }

    /// <summary>The directory holding the module's <c>module.json</c>.</summary>
    public string DirectoryPath { get; }

    public Task HealthAsync(CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested
            ? Task.FromCanceled(cancellationToken)
            : Task.CompletedTask;

    /// <summary>Describe: nothing but the module API version and the version <c>module.json</c> records, read when asked.</summary>
    public async Task<DescribeAnswer> DescribeAsync(CancellationToken cancellationToken)
    {
        ModuleManifest manifest = await ReadManifestAsync(cancellationToken);
        return new DescribeAnswer(ModuleApi.Version, manifest.Version, [], [], [], new SettingsSchema([]));
    }

    /// <summary>Dispatch: the module brings no steps, so whatever step the request names is answered with a pause.</summary>
    public Task<DispatchAnswer> DispatchAsync(DispatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return cancellationToken.IsCancellationRequested
            ? Task.FromCanceled<DispatchAnswer>(cancellationToken)
            : Task.FromResult<DispatchAnswer>(new DispatchAnswer.Paused(
                $"Step '{request.Step}' was dispatched to module '{Name}', which brings no steps.",
                $"Change the flow so it names no step of module '{Name}', then resume the flow run."));
    }

    /// <summary>Status: the module runs no dispatch, so it knows none and answers unknown.</summary>
    public Task<StatusAnswer> StatusAsync(StatusRequest request, CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested
            ? Task.FromCanceled<StatusAnswer>(cancellationToken)
            : Task.FromResult<StatusAnswer>(new StatusAnswer.Unknown());

    /// <summary>Stop: the module runs no dispatch, so nothing is left running to stop.</summary>
    public Task StopAsync(StopRequest request, CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested
            ? Task.FromCanceled(cancellationToken)
            : Task.CompletedTask;

    /// <summary>Watch: the module reports no events, so it keeps no watches.</summary>
    public Task WatchAsync(WatchRequest request, CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested
            ? Task.FromCanceled(cancellationToken)
            : Task.CompletedTask;

    /// <summary>Feed: the module subscribes to nothing, so a delivery has nothing for it to do.</summary>
    public Task FeedAsync(FeedDelivery delivery, CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested
            ? Task.FromCanceled(cancellationToken)
            : Task.CompletedTask;

    /// <summary>
    /// The manifest in the module's directory, read as the module API reads one. A manifest that cannot be
    /// read that way is refused naming its path, since describe is asked before the host reads the directory.
    /// </summary>
    private async Task<ModuleManifest> ReadManifestAsync(CancellationToken cancellationToken)
    {
        string path = Path.Combine(DirectoryPath, ManifestFile);
        await using FileStream stream = File.OpenRead(path);
        try
        {
            return await JsonSerializer.DeserializeAsync<ModuleManifest>(stream, ModuleJson.Options, cancellationToken)
                ?? throw new InvalidDataException($"The module manifest at '{path}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The module manifest at '{path}' cannot be read: {exception.Message}", exception);
        }
    }
}
