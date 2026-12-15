using System.Text.Json;
using System.Text.Json.Nodes;
using Coanda.Cli;

namespace Coanda.Tests.Daemon;

/// <summary>
/// The software module directories a test daemon hosts. <see cref="Daemons"/> hosts <see cref="WithoutTriggers"/> unless a
/// test names a directory. That default leaves out the module's shipped triggers, so a trigger shipped later cannot start
/// a flow run or create a parcel that an unrelated test counts, and it leaves out the task type's refine binding, so a test
/// that creates a task for some other purpose is not handed the refine flow run the shipped task type starts at creation.
/// A test that needs the shipped triggers names <see cref="WithoutRefineBinding"/>, which keeps them and leaves out only
/// the refine binding, or <see cref="Shipped"/>, which keeps both; a test of the refine start, or of what the shipped
/// module imports, names <see cref="Shipped"/>.
/// </summary>
internal static class SoftwareModules
{
    private static readonly Lazy<string> withoutRefineBinding = new(() => Copy("software-without-refine-binding", keepTriggers: true));

    private static readonly Lazy<string> withoutTriggers = new(() => Copy("software-without-triggers", keepTriggers: false));

    /// <summary>The software module's directory as the build left it beside the daemon.</summary>
    public static string Shipped => ModuleComposition.SoftwareModulePath;

    /// <summary>
    /// A copy of <see cref="Shipped"/>, made once per test process, whose task type binds no flow at <c>refine</c> and is
    /// otherwise the shipped one: <see cref="Coanda.Tests.Core.PreviousTypes.TaskBeforeRefineBinding"/>. It keeps the
    /// shipped triggers.
    /// </summary>
    public static string WithoutRefineBinding => withoutRefineBinding.Value;

    /// <summary>
    /// A copy of <see cref="WithoutRefineBinding"/>, made once per test process, that holds no trigger definition: the
    /// directory a test daemon hosts by default.
    /// </summary>
    public static string WithoutTriggers => withoutTriggers.Value;

    private static string Copy(string name, bool keepTriggers)
    {
        string copy = Path.Combine(Path.GetTempPath(), "coanda-tests", $"{name}-{Environment.ProcessId}");
        if (Directory.Exists(copy))
        {
            Directory.Delete(copy, recursive: true);
        }

        string triggers = Path.Combine("definitions", "triggers");
        foreach (string file in Directory.EnumerateFiles(Shipped, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(Shipped, file);
            if (!keepTriggers && relative.StartsWith(triggers + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

            string target = Path.Combine(copy, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? copy);
            File.Copy(file, target);
        }

        string task = Path.Combine(copy, "definitions", "types", "task.json");
        JsonNode type = JsonNode.Parse(File.ReadAllText(task)) ?? throw new InvalidOperationException("The shipped task type is empty.");
        JsonArray bindings = type["FlowBindings"]?.AsArray() ?? throw new InvalidOperationException("The shipped task type binds no flow.");
        JsonNode refine = bindings.Single(b => b?["Stage"]?.GetValue<string>() == "refine")
            ?? throw new InvalidOperationException("The shipped task type's refine binding is empty.");
        bindings.Remove(refine);
        File.WriteAllText(task, type.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(copy, recursive: true);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // a copy left behind under the temp folder is removed by the next process given the same id
            }
        };
        return copy;
    }
}
