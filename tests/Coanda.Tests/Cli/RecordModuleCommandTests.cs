using System.Text.RegularExpressions;
using Coanda.Cli;
using Coanda.Core.Registry;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Projects;
using Coanda.Modules.Software;
using Coanda.Tests.Daemon;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Cli;

/// <summary>
/// On a daemon composed as <c>coa daemon run</c> composes it (<see cref="ModuleComposition"/>), a project the
/// record module is switched on for holds decisions and lessons through <c>coa parcel add</c>, <c>coa parcel
/// set</c>, and <c>coa type list</c>, and a project it is off for sees neither type.
/// </summary>
public sealed partial class RecordModuleCommandTests
{
    private const string On = "kept";
    private const string Off = "plain";
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_project_the_record_module_is_on_for_holds_decisions_and_one_it_is_off_for_sees_neither_record_type()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        await RegisteredProjects.AddAsync(daemon, On, None);
        await RegisteredProjects.AddAsync(daemon, Off, None);
        await daemon.Services.GetRequiredService<ProjectService>().SetModulesAsync(
            Principal.LocalOwner, On, [SoftwareSteps.Module, ModuleComposition.RecordModule], None);
        using var client = new DaemonClient(temp.Home);

        // On: a decision defaults to proposed, can be added at recorded, and takes its claim.
        Ran proposed = await CoaProcess.RunAsync(temp.Home, None, "parcel", "add", "--project", On, "--type", "decision", "--title", "Seal every class");
        Assert.True(proposed.ExitCode == 0, proposed.Output + proposed.Error);
        Ran recorded = await CoaProcess.RunAsync(
            temp.Home, None, "parcel", "add", "--project", On, "--type", "decision", "--title", "Events are past tense", "--stage", "recorded");
        Assert.True(recorded.ExitCode == 0, recorded.Output + recorded.Error);
        List<ParcelView> parcels = await client.GetAsync<List<ParcelView>>($"/parcels?project={On}", None);
        Assert.Equivalent(
            new[] { ("decision", "Seal every class", "proposed"), ("decision", "Events are past tense", "recorded") },
            parcels.Select(p => (p.Type, p.Title, p.Stage)),
            strict: true);
        ParcelView decision = Assert.Single(parcels, p => p.Stage == "recorded");
        Assert.Contains("at recorded", Squashed(recorded.Output, keepSpaces: true), StringComparison.Ordinal);

        Ran set = await CoaProcess.RunAsync(
            temp.Home, None, "parcel", "set", decision.Id.ToString(), "claim", "--project", On, "--text", "Events are named in the past tense.");
        Assert.True(set.ExitCode == 0, set.Output + set.Error);
        ParcelView shown = await client.GetAsync<ParcelView>($"/parcels/{decision.Id}?project={On}", None);
        Assert.Equal("Events are named in the past tense.", Assert.Single(shown.Fields, f => f.Name == "claim").Value?.Text);

        Ran onTypes = await CoaProcess.RunAsync(temp.Home, None, "type", "list", "--project", On);
        Assert.True(onTypes.ExitCode == 0, onTypes.Output + onTypes.Error);
        Assert.Contains("decision", Squashed(onTypes.Output), StringComparison.Ordinal);
        Assert.Contains("lesson", Squashed(onTypes.Output), StringComparison.Ordinal);

        // Off: the same add is refused, and the type list names neither record type.
        Ran refused = await CoaProcess.RunAsync(temp.Home, None, "parcel", "add", "--project", Off, "--type", "decision", "--title", "Seal every class");
        Assert.NotEqual(0, refused.ExitCode);
        Assert.Contains("'decision'isnotaninstalledparceltype", Squashed(refused.Output + refused.Error), StringComparison.Ordinal);
        Assert.Empty(await client.GetAsync<List<ParcelView>>($"/parcels?project={Off}", None));

        Ran offTypes = await CoaProcess.RunAsync(temp.Home, None, "type", "list", "--project", Off);
        Assert.True(offTypes.ExitCode == 0, offTypes.Output + offTypes.Error);
        Assert.DoesNotContain("decision", Squashed(offTypes.Output), StringComparison.Ordinal);
        Assert.DoesNotContain("lesson", Squashed(offTypes.Output), StringComparison.Ordinal);
        Assert.Contains("task", Squashed(offTypes.Output), StringComparison.Ordinal);

        await daemon.StopAsync(None);
    }

    /// <summary>
    /// The text with every escape sequence removed, since the CLI may colour what it prints, and with all white
    /// space removed unless <paramref name="keepSpaces"/>, in which case each run of it becomes one space,
    /// since the CLI wraps what it prints.
    /// </summary>
    private static string Squashed(string text, bool keepSpaces = false) =>
        Whitespace().Replace(Escapes().Replace(text, string.Empty), keepSpaces ? " " : string.Empty);

    [GeneratedRegex(@"\x1b\[[0-9;]*[A-Za-z]")]
    private static partial Regex Escapes();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
