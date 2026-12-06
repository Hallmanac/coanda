using System.Diagnostics;
using System.Text;
using Coanda.Daemon;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Executors.ClaudeCode;
using Xunit.Sdk;

namespace Coanda.Tests.Cli;

/// <summary>What one run of the built <c>coa</c> exited with and printed.</summary>
public sealed record Ran(int ExitCode, string Output, string Error);

/// <summary>Runs the built <c>coa</c> as a process against a node home whose daemon the test started.</summary>
public static class CoaProcess
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(60);
    private static readonly string Coa = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "coa.exe" : "coa");

    /// <summary>Runs <c>coa</c> with <paramref name="arguments"/> against <paramref name="home"/> until it exits.</summary>
    public static Task<Ran> RunAsync(NodeHome home, CancellationToken cancellationToken, params string[] arguments) =>
        RunAsync(home, project: null, workingDirectory: null, cancellationToken, arguments);

    /// <summary>
    /// Runs <c>coa</c> with <paramref name="arguments"/> against <paramref name="home"/> until it exits, with
    /// <c>COANDA_PROJECT</c> set to <paramref name="project"/> when it is given, and in
    /// <paramref name="workingDirectory"/> when it is given.
    /// </summary>
    public static Task<Ran> RunAsync(
        NodeHome home, string? project, string? workingDirectory, CancellationToken cancellationToken, params string[] arguments) =>
        RunAsync(home, project, workingDirectory, new Dictionary<string, string>(), cancellationToken, arguments);

    /// <summary>
    /// Runs <c>coa</c> as <see cref="RunAsync(NodeHome, string?, string?, CancellationToken, string[])"/> does, with
    /// <paramref name="environment"/> set besides. The inbox a Claude Code session the tests run inside exports is
    /// never inherited, so only a test that sets it runs as though inside a window.
    /// </summary>
    public static Task<Ran> RunAsync(
        NodeHome home,
        string? project,
        string? workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken cancellationToken,
        params string[] arguments) =>
        RunAsync(home, project, workingDirectory, environment, outputEncoding: null, cancellationToken, arguments);

    /// <summary>
    /// Runs <c>coa</c> with <paramref name="arguments"/> against <paramref name="home"/> and decodes its standard
    /// output as UTF-8, whatever the console's code page, for a command that writes UTF-8 bytes itself, as
    /// <c>coa parcel list --json</c> does. Every other run decodes with the platform's default, which is the
    /// encoding the console output it reads was written in.
    /// </summary>
    public static Task<Ran> RunUtf8Async(NodeHome home, CancellationToken cancellationToken, params string[] arguments) =>
        RunAsync(home, project: null, workingDirectory: null, new Dictionary<string, string>(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken, arguments);

    private static async Task<Ran> RunAsync(
        NodeHome home,
        string? project,
        string? workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        Encoding? outputEncoding,
        CancellationToken cancellationToken,
        string[] arguments)
    {
        var start = new ProcessStartInfo(Coa)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = outputEncoding,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[NodeHome.EnvironmentVariable] = home.Path;
        start.Environment.Remove(SessionAccess.TokenVariable);
        start.Environment.Remove(SessionAccess.HomeVariable);
        start.Environment.Remove(SessionAccess.ProjectVariable);
        foreach (string inherited in ClaudeCodeInvocation.InboxVariables)
        {
            start.Environment.Remove(inherited);
        }

        if (project is not null)
        {
            start.Environment[SessionAccess.ProjectVariable] = project;
        }

        foreach ((string name, string value) in environment)
        {
            start.Environment[name] = value;
        }

        if (workingDirectory is not null)
        {
            start.WorkingDirectory = workingDirectory;
        }

        using Process process = Process.Start(start) ?? throw new XunitException($"{Coa} did not start.");
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).WaitAsync(Bound, cancellationToken);
        }
        catch (TimeoutException)
        {
            process.Kill(entireProcessTree: true);
            throw new XunitException($"coa {string.Join(' ', arguments)} did not return within {Bound.TotalSeconds:0} seconds.");
        }

        return new Ran(process.ExitCode, await output.WaitAsync(Bound, cancellationToken), await error.WaitAsync(Bound, cancellationToken));
    }
}
