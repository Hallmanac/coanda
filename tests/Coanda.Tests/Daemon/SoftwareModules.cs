using System.Text.Json;
using System.Text.Json.Nodes;
using Coanda.Cli;

namespace Coanda.Tests.Daemon;

/// <summary>
/// The software module directories a test daemon hosts. <see cref="Daemons"/> hosts <see cref="WithoutRefineBinding"/>
/// unless a test names a directory, so a test that creates a task for some other purpose is not handed the refine flow
/// run the shipped task type starts at creation; a test of that start, or of what the shipped module imports, names
/// <see cref="Shipped"/>.
/// </summary>
internal static class SoftwareModules
{
    private static readonly Lazy<string> withoutRefineBinding = new(CopyWithoutRefineBinding);

    /// <summary>The software module's directory as the build left it beside the daemon.</summary>
    public static string Shipped => ModuleComposition.SoftwareModulePath;

    /// <summary>
    /// A copy of <see cref="Shipped"/>, made once per test process, whose task type binds no flow at <c>refine</c> and is
    /// otherwise the shipped one: <see cref="Coanda.Tests.Core.PreviousTypes.TaskBeforeRefineBinding"/>.
    /// </summary>
    public static string WithoutRefineBinding => withoutRefineBinding.Value;

    private static string CopyWithoutRefineBinding()
    {
        string copy = Path.Combine(Path.GetTempPath(), "coanda-tests", $"software-without-refine-binding-{Environment.ProcessId}");
        if (Directory.Exists(copy))
        {
            Directory.Delete(copy, recursive: true);
        }

        foreach (string file in Directory.EnumerateFiles(Shipped, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(copy, Path.GetRelativePath(Shipped, file));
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
