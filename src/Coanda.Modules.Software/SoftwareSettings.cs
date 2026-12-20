using Coanda.Sdk.Commands;

namespace Coanda.Modules.Software;

/// <summary>
/// The names of the software module's replicated settings in a project, and of the task field it owns
/// that names the repo a task works in. <see cref="SoftwareDescribe.Settings"/> declares the settings.
/// </summary>
public static class SoftwareSettings
{
    /// <summary>Each repo's primary branch: an object naming, for a repo's name, its branch.</summary>
    public const string PrimaryBranch = "primary-branch";

    /// <summary>The command line the gates step runs first.</summary>
    public const string Build = "build";

    /// <summary>The command line the gates step runs once the build passes.</summary>
    public const string Test = "test";

    /// <summary>
    /// The checks a merge of a pull request waits for, by check run name or commit status context, each
    /// until it has succeeded, whether or not it has been reported yet. Unset, the merge waits on every
    /// check reported on the head, and holds a head with none reported for
    /// <see cref="Steps.GatedMergeStep.SettleBound"/> after it was recorded before merging it. Naming
    /// checks is how a project makes the merge wait for a check that has not been reported by the time
    /// every reported check has finished, such as one created only after another finishes or one from a
    /// slower integration.
    /// </summary>
    public const string RequiredChecks = "required-checks";

    /// <summary>
    /// The GitHub accounts whose review requests may start a review in the project, each by its numeric account
    /// id: a list of unique positive whole numbers. Unset or empty, it lists no account, so no review request
    /// is admitted. The review request check reads it on each check, so a change applies from the next one.
    /// </summary>
    public const string ReviewRequesters = "review-requesters";

    /// <summary>The build command a project that sets none runs.</summary>
    public const string DefaultBuild = "dotnet build";

    /// <summary>The test command a project that sets none runs.</summary>
    public const string DefaultTest = "dotnet test";

    /// <summary>The task field, owned by the module, naming the repo the task works in.</summary>
    public const string ReposField = "repos";

    /// <summary>
    /// The file inside a credential profile selected for the module that holds the GitHub token its steps
    /// act with in the project. A profile is a directory directly inside the module's area of the node home.
    /// </summary>
    public const string GitHubTokenFile = "github-token";

    /// <summary>The verbs of the command that gives one of the module's settings a value, which a withheld command is named by.</summary>
    public const string SetVerbs = "coa project module set";

    /// <summary>
    /// The command that gives the setting <paramref name="name"/> the value <paramref name="example"/> in
    /// <paramref name="project"/>, or null when the project, the setting, or one of <paramref name="exampleNames"/>, the
    /// names placed inside the example, may not stand in a copied command (<see cref="CopiedCommand.MayCarry"/>).
    /// </summary>
    public static string? SetCommand(string project, string name, string example, IReadOnlyList<string> exampleNames) =>
        CopiedCommand.MayCarryAll([project, SoftwareSteps.Module, name, .. exampleNames])
            ? $"{SetVerbs} {project} {SoftwareSteps.Module} {name} {example}"
            : null;
}
