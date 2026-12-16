using Coanda.Cli;
using Coanda.Daemon;
using Coanda.Tests.Daemon;

namespace Coanda.Tests.Cli;

/// <summary>
/// Every coa option a command cannot run without, given no value or a value holding only white space while every
/// other argument and option the command requires is given, refuses in one sentence naming the option by its long
/// form and exits 2, before it contacts or starts a daemon.
/// </summary>
public sealed class RequiredOptionCommandTests
{
    private const string Project = "required";
    private const string ParcelId = "0192a3b4-c5d6-7e8f-9a0b-1c2d3e4f5a6b";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>
    /// Keeps the refusal free of colour codes, which Spectre writes where it detects a terminal or CI that takes
    /// them, so the test reads the sentence alone.
    /// </summary>
    private static readonly Dictionary<string, string> Plain = new() { ["NO_COLOR"] = "1" };

    /// <summary>
    /// Each case by a key: the option as it is typed, the long form the refusal must name, and the rest of the
    /// command line, which gives every other required argument and option a value.
    /// </summary>
    private static readonly Dictionary<string, (string Typed, string Named, string[] Others)> Cases = new()
    {
        ["flow start --parcel"] = ("--parcel", "--parcel", ["flow", "start", "build", "--project", Project]),
        ["parcel add --title"] = ("--title", "--title", ["parcel", "add", "--project", Project, "--type", "task"]),
        ["parcel close --resolution"] = ("--resolution", "--resolution", ["parcel", "close", ParcelId, "--project", Project, "--reason", "Merged."]),
        ["parcel close -r"] = ("-r", "--resolution", ["parcel", "close", ParcelId, "--project", Project, "--reason", "Merged."]),
        ["parcel close --reason"] = ("--reason", "--reason", ["parcel", "close", ParcelId, "--project", Project, "-r", "completed"]),
        ["parcel relate --blocked-by"] = ("--blocked-by", "--blocked-by", ["parcel", "relate", ParcelId, "--project", Project]),
        ["agent overlay set --model"] = ("--model", "--model", ["agent", "overlay", "set", "builder", "--project", Project, "--effort", "high"]),
        ["agent overlay set --effort"] = ("--effort", "--effort", ["agent", "overlay", "set", "builder", "--project", Project, "--model", "opus"]),
        ["join --root"] = ("--root", "--root", ["join", "git@example.com:owner/project.git"]),
    };

    public static TheoryData<string, string?> MissingOrBlank()
    {
        var data = new TheoryData<string, string?>();
        foreach (string key in Cases.Keys)
        {
            data.Add(key, null);
            data.Add(key, string.Empty);
            data.Add(key, "    ");
            data.Add(key, "      ");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(MissingOrBlank))]
    public async Task A_missing_or_blank_required_option_is_refused_without_starting_a_daemon(string key, string? value)
    {
        (string typed, string named, string[] others) = Cases[key];
        string[] arguments = value is null
            ? others
            : [.. others, typed, value];
        using var temp = new TemporaryHome();

        Ran refused = await CoaProcess.RunAsync(temp.Home, project: null, workingDirectory: null, Plain, None, arguments);
        bool daemonRunning = await DaemonRunningAsync(temp.Home);
        if (daemonRunning)
        {
            _ = await CoaProcess.RunAsync(temp.Home, None, "daemon", "stop");
        }

        Assert.False(daemonRunning, "The refusal started a daemon.");
        Assert.Equal(2, refused.ExitCode);
        Assert.Equal(string.Empty, refused.Output);
        Assert.StartsWith($"Give {named} ", refused.Error, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', refused.Error.TrimEnd());
        Assert.DoesNotContain("Exception", refused.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(" at ", refused.Error, StringComparison.Ordinal);
    }

    private static async Task<bool> DaemonRunningAsync(NodeHome home)
    {
        using var client = new DaemonClient(home, sessionToken: null);
        return await client.FindRunningAsync(None) is not null;
    }
}
