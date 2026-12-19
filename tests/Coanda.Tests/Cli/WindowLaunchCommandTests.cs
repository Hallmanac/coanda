using System.Diagnostics;
using System.Runtime.Versioning;
using Coanda.Core.Agents;
using Coanda.Core.Definitions;
using Coanda.Core.Registry;
using Coanda.Daemon;
using Coanda.Daemon.Api;
using Coanda.Daemon.Definitions;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Executors.ClaudeCode;
using Coanda.Daemon.Projects;
using Coanda.Daemon.Windows;
using Coanda.Modules.Software;
using Coanda.Tests.Daemon;
using Coanda.Tests.Daemon.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace Coanda.Tests.Cli;

/// <summary>
/// <c>coa window launch</c>, run as the built executable against a daemon the test started. No claude process is
/// started: where the line is run, it is run by a POSIX shell against a script standing in for the executable,
/// which records the arguments and variables it was started with, and only on macOS and Linux.
/// </summary>
public sealed class WindowLaunchCommandTests
{
    private const string Alpha = "alpha";
    private const string Beta = "beta";
    private const string SafeMode = "CLAUDE_CODE_SAFE_MODE";
    private const string Simple = "CLAUDE_CODE_SIMPLE";
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task The_line_starts_the_configured_executable_with_the_recipe_bound_to_the_project_and_home_under_a_home_path_with_a_space_and_a_quote()
    {
        string root = Path.Combine(Path.GetTempPath(), "coanda-tests", Guid.NewGuid().ToString("N"));
        NodeHome home = new NodeHome(Path.Combine(root, "it's a home")).EnsureExists();
        try
        {
            await File.WriteAllTextAsync(home.ConfigurationPath, """{ "executor": "claude-code", "claudeExecutable": "bin/claude" }""", None);
            string executable = Path.Combine(home.Path, "bin", "claude");
            await using RunningDaemon daemon = await Daemons.StartAsync(home, NodeConfiguration.Load(home), None);
            await RegisteredProjects.AddAsync(daemon, Alpha, None);
            DefinitionService definitions = daemon.Services.GetRequiredService<DefinitionService>();
            await WindowLaunchTests.RecordAsync(definitions, WindowLaunchTests.Recipe, DefinitionScope.Project, Alpha, publish: true, None);

            Ran launched = await CoaProcess.RunAsync(home, Alpha, null, None, "window", "launch");

            Assert.True(launched.ExitCode == 0, launched.Output + launched.Error);
            string persona = home.WindowPersonaPath(Alpha);
            Assert.Equal(WindowLaunch.Line(executable, WindowLaunchTests.Recipe, persona, home.Path, Alpha) + Environment.NewLine, launched.Output);
            Assert.Contains(
                $"Launching the window of project 'alpha' from agent 'window' version 1, content hash {WindowLaunchTests.Recipe.Hash}, resolved from the project's own scope.",
                launched.Error,
                StringComparison.Ordinal);
            Assert.DoesNotContain("skills", launched.Error, StringComparison.Ordinal);
            Assert.Equal(WindowLaunch.Persona(WindowLaunchTests.Recipe), await File.ReadAllTextAsync(persona, None));

            // A newer published version's persona is what the next launch's file carries.
            AgentDefinition newer = WindowLaunchTests.Recipe with { Persona = WindowLaunchTests.Recipe.Persona with { Role = "A newer window." } };
            await WindowLaunchTests.RecordAsync(definitions, newer, DefinitionScope.Project, Alpha, publish: true, None);
            Ran relaunched = await CoaProcess.RunAsync(home, null, null, None, "window", "launch", "--project", Alpha);
            Assert.True(relaunched.ExitCode == 0, relaunched.Output + relaunched.Error);
            Assert.Contains("version 2", relaunched.Error, StringComparison.Ordinal);
            Assert.Equal(WindowLaunch.Persona(newer), await File.ReadAllTextAsync(persona, None));

            if (!OperatingSystem.IsWindows())
            {
                IReadOnlyList<string> recorded = await RunLineAsync(executable, relaunched.Output.TrimEnd('\n'), home.Path, Path.Combine(root, "ran.txt"));
                Assert.Equal(
                    [
                        "--append-system-prompt-file", persona,
                        "--model", "opus[1m]",
                        "--effort", "high",
                        "--tools", "Read,Glob,Grep",
                        $"project={Alpha}",
                        $"home={home.Path}",
                        "token=unset",
                        "session-home=unset",
                        "environment-file=unset",
                        "enclosing-session=unset",
                        "config-directory=/a/config/directory",
                        "safe-mode=unset",
                        "simple=unset",
                    ],
                    recorded);
            }

            await daemon.StopAsync(None);
        }
        finally
        {
            TemporaryHome.Remove(root);
        }
    }

    [Fact]
    public async Task A_project_with_the_software_module_on_and_no_window_of_its_own_launches_from_the_shipped_recipe_with_the_file_tools_and_the_shell()
    {
        using var temp = new TemporaryHome();
        await File.WriteAllTextAsync(temp.Home.ConfigurationPath, """{ "executor": "claude-code", "claudeExecutable": "bin/claude" }""", None);
        string executable = Path.Combine(temp.Home.Path, "bin", "claude");
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, NodeConfiguration.Load(temp.Home), None);
        await RegisteredProjects.AddAsync(daemon, Alpha, None);
        await daemon.Services.GetRequiredService<ProjectService>().SetModulesAsync(Principal.LocalOwner, Alpha, [SoftwareSteps.Module], None);

        Ran launched = await CoaProcess.RunAsync(temp.Home, Alpha, null, None, "window", "launch");

        Assert.True(launched.ExitCode == 0, launched.Output + launched.Error);
        string persona = temp.Home.WindowPersonaPath(Alpha);
        Assert.Equal(WindowLaunch.Line(executable, SoftwareAgents.Window, persona, temp.Home.Path, Alpha) + Environment.NewLine, launched.Output);
        Assert.Contains("--tools 'Read,Glob,Grep,Bash' )", launched.Output, StringComparison.Ordinal);
        Assert.Contains(
            $"Launching the window of project 'alpha' from agent 'window' version 1, content hash {SoftwareAgents.Window.Hash}, resolved from the module 'software'.",
            launched.Error,
            StringComparison.Ordinal);
        Assert.Equal(WindowLaunch.Persona(SoftwareAgents.Window), await File.ReadAllTextAsync(persona, None));

        if (!OperatingSystem.IsWindows())
        {
            IReadOnlyList<string> recorded = await RunLineAsync(executable, launched.Output.TrimEnd('\n'), temp.Home.Path, Path.Combine(temp.Home.Path, "ran.txt"));
            Assert.Equal(["--tools", "Read,Glob,Grep,Bash"], recorded.Skip(6).Take(2));
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task A_project_with_no_recipe_or_a_recipe_the_line_cannot_start_is_refused_on_standard_error_with_no_line_and_no_file()
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, None);
        await RegisteredProjects.AddAsync(daemon, Alpha, None);
        await RegisteredProjects.AddAsync(daemon, Beta, None);
        // with the software module off, alpha resolves no window recipe of the module's
        await daemon.Services.GetRequiredService<ProjectService>().SetModulesAsync(Principal.LocalOwner, Alpha, [], None);
        DefinitionService definitions = daemon.Services.GetRequiredService<DefinitionService>();

        Ran none = await CoaProcess.RunAsync(temp.Home, Alpha, null, None, "window", "launch");
        Assert.NotEqual(0, none.ExitCode);
        Assert.Equal(string.Empty, none.Output);
        Assert.Equal(WindowLaunch.NoRecipe(Alpha), none.Error.Trim());

        await WindowLaunchTests.RecordAsync(definitions, WindowLaunchTests.Recipe with { Confined = true }, DefinitionScope.Project, Alpha, publish: true, None);
        Ran confined = await CoaProcess.RunAsync(temp.Home, Alpha, null, None, "window", "launch");
        Assert.NotEqual(0, confined.ExitCode);
        Assert.Equal(string.Empty, confined.Output);
        Assert.Contains("declares itself confined", confined.Error, StringComparison.Ordinal);

        AgentDefinition other = WindowLaunchTests.Recipe with { Model = new ModelSpec("other", "m", "e") };
        await WindowLaunchTests.RecordAsync(definitions, other, DefinitionScope.Project, Alpha, publish: true, None);
        Ran vendor = await CoaProcess.RunAsync(temp.Home, Alpha, null, None, "window", "launch");
        Assert.NotEqual(0, vendor.ExitCode);
        Assert.Equal(string.Empty, vendor.Output);
        Assert.Contains("names the vendor 'other'", vendor.Error, StringComparison.Ordinal);

        Assert.False(Directory.Exists(temp.Home.WindowsPath));

        // A recipe naming skills launches, says the window is not given them, and runs the node's default executable.
        AgentDefinition withSkills = WindowLaunchTests.Recipe with { Skills = ["walk"] };
        await WindowLaunchTests.RecordAsync(definitions, withSkills, DefinitionScope.Project, Beta, publish: true, None);
        Ran skilled = await CoaProcess.RunAsync(temp.Home, Alpha, null, None, "window", "launch", "--project", Beta);
        Assert.True(skilled.ExitCode == 0, skilled.Output + skilled.Error);
        Assert.Contains("The recipe names the skills 'walk', and the window is not given them.", skilled.Error, StringComparison.Ordinal);
        Assert.Equal(
            WindowLaunch.Line("claude", withSkills, temp.Home.WindowPersonaPath(Beta), temp.Home.Path, Beta) + Environment.NewLine,
            skilled.Output);
        Assert.False(File.Exists(temp.Home.WindowPersonaPath(Alpha)));

        await daemon.StopAsync(None);
    }

    /// <summary>
    /// Runs <paramref name="line"/> through <c>eval</c> in a POSIX shell whose environment holds a session token and
    /// names <paramref name="sessionHome"/> as its session home, and which also names an environment file, carries an
    /// enclosing session's id, names a config directory, and sets both hook-skipping variables, as a shell inside a
    /// session started with <c>--safe-mode</c> or <c>--bare</c> does, after writing at <paramref name="executable"/> a
    /// script that records its arguments, then the project, home, session token, session home, environment file,
    /// enclosing session id, config directory, and both hook-skipping variables it was started with, one per line, to
    /// <paramref name="record"/>. The shell then prints its own session token, session home, environment file, and
    /// both hook-skipping variables, which the line must leave as they were.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    private static async Task<IReadOnlyList<string>> RunLineAsync(string executable, string line, string sessionHome, string record)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        await File.WriteAllTextAsync(
            executable,
            $$"""
            #!/bin/sh
            { printf '%s\n' "$@"; printf 'project=%s\n' "$COANDA_PROJECT"; printf 'home=%s\n' "$COANDA_HOME"; printf 'token=%s\n' "${{{SessionAccess.TokenVariable}}-unset}"; printf 'session-home=%s\n' "${{{SessionAccess.HomeVariable}}-unset}"; printf 'environment-file=%s\n' "${{{ClaudeCodeInvocation.EnvironmentFileVariable}}-unset}"; printf 'enclosing-session=%s\n' "${CLAUDE_CODE_SESSION_ID-unset}"; printf 'config-directory=%s\n' "${{{ClaudeCodeInvocation.ConfigDirectoryVariable}}-unset}"; printf 'safe-mode=%s\n' "${{{SafeMode}}-unset}"; printf 'simple=%s\n' "${{{Simple}}-unset}"; } > {{WindowLaunch.Quoted(record)}}

            """,
            None);
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        const string Token = "a-session-token";
        const string EnvironmentFile = "/an/inbox-variables.sh";
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
        string after = $"printf '%s\\n' \"${{{SessionAccess.TokenVariable}}}\" \"${{{SessionAccess.HomeVariable}}}\" \"${{{ClaudeCodeInvocation.EnvironmentFileVariable}}}\" \"${{{SafeMode}}}\" \"${{{Simple}}}\"";
        foreach (string argument in new[] { "-c", $"eval \"$1\" && {after}", "sh", line })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[SessionAccess.TokenVariable] = Token;
        start.Environment[SessionAccess.HomeVariable] = sessionHome;
        start.Environment[ClaudeCodeInvocation.EnvironmentFileVariable] = EnvironmentFile;
        start.Environment["CLAUDE_CODE_SESSION_ID"] = "an-enclosing-session";
        start.Environment[ClaudeCodeInvocation.ConfigDirectoryVariable] = "/a/config/directory";
        start.Environment[SafeMode] = "1";
        start.Environment[Simple] = "1";
        start.Environment.Remove(SessionAccess.ProjectVariable);
        start.Environment.Remove(NodeHome.EnvironmentVariable);
        using Process shell = Process.Start(start) ?? throw new InvalidOperationException("The shell did not start.");
        string printed = await shell.StandardOutput.ReadToEndAsync(None);
        await shell.WaitForExitAsync(None);
        Assert.Equal(0, shell.ExitCode);
        Assert.Equal($"{Token}\n{sessionHome}\n{EnvironmentFile}\n1\n1\n", printed);
        return [.. (await File.ReadAllTextAsync(record, None)).Split('\n', StringSplitOptions.RemoveEmptyEntries)];
    }
}
