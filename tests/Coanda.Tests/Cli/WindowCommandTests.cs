using Coanda.Cli.Commands;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Endpoints;
using Coanda.Daemon.Executors.ClaudeCode;
using Coanda.Daemon.Store;
using Coanda.Daemon.Windows;
using Coanda.Tests.Daemon;
using Fisher;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Cli;

/// <summary>
/// <c>coa window attach</c> and <c>coa window show</c>, run as the built executable against a daemon the test
/// started. The inbox a window exports is set in the process's environment under the names the Claude Code
/// adapter reads (<see cref="ClaudeInbox"/>); on Windows the adapter addresses no inbox, so every attach there
/// is refused as one run outside a window.
/// </summary>
public sealed class WindowCommandTests
{
    private const string Address = "/tmp/cc-socks/cli-window.sock";
    private const string Token = "cli-window-token-c3b8";
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly IReadOnlyDictionary<string, string> InsideAWindow = new Dictionary<string, string>
    {
        [ClaudeInbox.AddressVariable] = Address,
        [ClaudeInbox.TokenVariable] = Token,
    };

    [Fact]
    public async Task Run_outside_a_window_attach_is_refused_saying_so_and_attaches_nothing()
    {
        using var temp = new TemporaryHome();
        await RegisterAsync(temp, "alpha");
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);

        Ran refused = await CoaProcess.RunAsync(temp.Home, "alpha", null, None, "window", "attach");
        Assert.Equal(2, refused.ExitCode);
        Assert.Contains("coa window attach must be run from inside the window", refused.Output, StringComparison.Ordinal);

        Ran shown = await CoaProcess.RunAsync(temp.Home, "alpha", null, None, "window", "show");
        Assert.True(shown.ExitCode == 0, shown.Output + shown.Error);
        Assert.Equal("No window is attached to project 'alpha'.", shown.Output.Trim());

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task Attach_makes_the_session_the_projects_window_says_what_it_replaced_and_prints_no_inbox()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TemporaryHome();
        await RegisterAsync(temp, "alpha");
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);

        // The project is the current directory's name when neither --project nor COANDA_PROJECT names one.
        string directory = Directory.CreateDirectory(Path.Combine(temp.Home.Path, "alpha")).FullName;
        Ran first = await CoaProcess.RunAsync(temp.Home, null, directory, InsideAWindow, None, "window", "attach");
        Assert.True(first.ExitCode == 0, first.Output + first.Error);
        Assert.StartsWith("This session is now the window of project 'alpha', attached at ", first.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("replaces", first.Output, StringComparison.Ordinal);
        AttachedWindow held = await HeldAsync(daemon, "alpha");
        Assert.Equal(Address, held.Address);
        Assert.Equal(Token, held.Token);

        // COANDA_PROJECT names it next, and --project before either.
        Ran second = await CoaProcess.RunAsync(temp.Home, "alpha", null, InsideAWindow, None, "window", "attach");
        Assert.True(second.ExitCode == 0, second.Output + second.Error);
        Assert.Contains($"It replaces the window attached at {WindowRendering.Time(held.AttachedAt)}.", second.Output, StringComparison.Ordinal);

        Ran unregistered = await CoaProcess.RunAsync(temp.Home, "alpha", null, InsideAWindow, None, "window", "attach", "--project", "gamma");
        Assert.Equal(2, unregistered.ExitCode);
        Assert.Contains("Project 'gamma' is not registered", unregistered.Output, StringComparison.Ordinal);

        Ran shown = await CoaProcess.RunAsync(temp.Home, null, null, None, "window", "show", "--project", "alpha");
        Assert.True(shown.ExitCode == 0, shown.Output + shown.Error);
        Assert.StartsWith("A window has been attached to project 'alpha' since ", shown.Output, StringComparison.Ordinal);
        Assert.Contains("Nothing has been delivered to it yet.", shown.Output, StringComparison.Ordinal);
        Assert.Contains("No delivery to it has failed.", shown.Output, StringComparison.Ordinal);

        foreach (Ran ran in new[] { first, second, unregistered, shown })
        {
            Assert.DoesNotContain(Address, ran.Output + ran.Error, StringComparison.Ordinal);
            Assert.DoesNotContain(Token, ran.Output + ran.Error, StringComparison.Ordinal);
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public void Show_prints_the_latest_delivery_and_the_latest_failure_with_its_reason()
    {
        DateTimeOffset attached = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
        IReadOnlyList<string> lines = WindowRendering.Shown(new WindowView(
            "alpha", true, attached, attached.AddMinutes(5), attached.AddMinutes(9), "The window's inbox did not take the message: it closed."));

        Assert.Equal(
            [
                $"A window has been attached to project 'alpha' since {WindowRendering.Time(attached)}.",
                $"Last delivered: {WindowRendering.Time(attached.AddMinutes(5))}.",
                $"Last failed delivery: {WindowRendering.Time(attached.AddMinutes(9))}: The window's inbox did not take the message: it closed.",
            ],
            lines);
    }

    private static async Task RegisterAsync(TemporaryHome temp, string project)
    {
        await using IDocumentStore store = await SeededStore.OpenAsync(temp.Home.DatabasePath);
        await RegisteredProjects.AddAsync(store, project, None);
    }

    private static async Task<AttachedWindow> HeldAsync(RunningDaemon daemon, string project)
    {
        await using IQuerySession session = daemon.Services.GetRequiredService<IDocumentStore>().QuerySession(Tenants.Node);
        return await session.LoadAsync<AttachedWindow>(project, None) ?? throw new InvalidOperationException("No window is held.");
    }
}
