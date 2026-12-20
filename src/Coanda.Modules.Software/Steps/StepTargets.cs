using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Coanda.Modules.Software.Repositories;
using Coanda.Sdk.Client;
using Coanda.Sdk.Contract;

namespace Coanda.Modules.Software.Steps;

/// <summary>
/// What a step that acts on a repo acts on: the project, the repo's name and remote, and the repo's
/// primary branch, which the module's settings name or, when they name none, the remote reports as its default.
/// </summary>
public sealed record RepoTarget(string Project, string Repo, string Remote, string PrimaryBranch);

/// <summary>What a step read before acting: the value, or the pause it answers instead when it could not read one.</summary>
public sealed class Needed<T>
    where T : class
{
    private readonly T? value;
    private readonly DispatchAnswer? pause;

    private Needed(T? value, DispatchAnswer? pause)
    {
        this.value = value;
        this.pause = pause;
    }

    public static Needed<T> Ready(T value) => new(value ?? throw new ArgumentNullException(nameof(value)), null);

    public static Needed<T> Paused(DispatchAnswer pause) => new(null, pause ?? throw new ArgumentNullException(nameof(pause)));

    /// <summary>Whether the step lacks the value and answers <paramref name="answer"/> instead; when it does not, <paramref name="found"/> is the value.</summary>
    public bool Lacks([NotNullWhen(false)] out T? found, [NotNullWhen(true)] out DispatchAnswer? answer)
    {
        if (pause is { } paused)
        {
            (found, answer) = (null, paused);
            return true;
        }

        (found, answer) = (value ?? throw new InvalidOperationException("A needed value holds neither a value nor a pause."), null);
        return false;
    }
}

/// <summary>
/// How the module's steps find what they act on: the repo the task works in, which the task's
/// <see cref="SoftwareSettings.ReposField"/> field names, and the module's settings in the project. A
/// step that needs either and cannot have it pauses with a lever saying what to set.
/// </summary>
public static class StepTargets
{
    /// <summary>
    /// The repo the task works in and its primary branch. The repo is the one the task's repos field
    /// names; a task whose field is empty in a project with one repo has the field set to that repo first,
    /// as the module that owns it, so a later step on the task acts on the same repo; and a parcel whose type
    /// version declares no repos field acts on the project's only repo. A project with more than one repo
    /// and an empty field, a field naming a repo the project does not have, and a field naming more than
    /// one repo each pause with a lever that names the field. Two pauses have a lever that stops the flow
    /// run instead, since performing the step again would pause the same way: a project with no repos
    /// (<see cref="Levers.NoRepos"/>), whatever the field holds, and a parcel whose type version declares no
    /// repos field in a project with more than one repo (<see cref="Levers.NoReposField"/>), which nothing
    /// can name the repo for while the parcel keeps that version. The primary branch is the one the module's
    /// setting names for the repo; when it names none, it is the branch the repo's remote reports as its
    /// default as the step runs (<see cref="ProjectClones.DefaultBranchAsync"/>), read afresh each time and
    /// recorded nowhere. A remote that reports no default branch the module accepts pauses with a lever
    /// that names the setting, and one that cannot be reached pauses with the perform-again lever, quoting git.
    /// </summary>
    public static async Task<Needed<RepoTarget>> TargetAsync(
        StepContext context, CoreProject project, ProjectClones clones, CancellationToken cancellationToken)
    {
        if ((await RepoAsync(context, project, cancellationToken)).Lacks(out CoreRepo? chosen, out DispatchAnswer? pause))
        {
            return Needed<RepoTarget>.Paused(pause);
        }

        return await TargetOfAsync(context, project, chosen, clones, cancellationToken);
    }

    /// <summary>
    /// The repo <paramref name="chosen"/> of <paramref name="project"/> with its primary branch, found as
    /// <see cref="TargetAsync"/> finds the primary branch of the repo it chooses: the module's setting first,
    /// then the remote's default, pausing with the setting's lever, whose example names the repo, when neither
    /// names one, and with the perform-again lever when the remote cannot be reached.
    /// </summary>
    public static async Task<Needed<RepoTarget>> TargetOfAsync(
        StepContext context, CoreProject project, CoreRepo chosen, ProjectClones clones, CancellationToken cancellationToken)
    {
        if (NamedPrimaryBranch(await context.SettingsAsync(cancellationToken), chosen.Name) is { } named)
        {
            return Needed<RepoTarget>.Ready(new RepoTarget(project.Name, chosen.Name, chosen.Remote, named));
        }

        string unset = $"has no primary branch for repo '{chosen.Name}': the software module's setting '{SoftwareSettings.PrimaryBranch}' names none for it in project '{project.Name}'";
        DefaultBranch remoteDefault = await clones.DefaultBranchAsync(project.Name, chosen.Name, cancellationToken);
        return remoteDefault switch
        {
            DefaultBranch.Named found => Needed<RepoTarget>.Ready(new RepoTarget(project.Name, chosen.Name, chosen.Remote, found.Branch)),
            DefaultBranch.Unnamed unnamed => Needed<RepoTarget>.Paused(await MissingSettingAsync(
                context,
                SoftwareSettings.PrimaryBranch,
                $"{unset}, and {unnamed.Reason}.",
                PrimaryBranchExample(chosen.Name),
                [chosen.Name],
                cancellationToken)),
            DefaultBranch.Unreached unreached => Needed<RepoTarget>.Paused(await context.PerformAgainAsync(
                $"{unset}, and the default branch of the repo's remote could not be read: {unreached.Reason}", cancellationToken)),
            _ => throw new InvalidOperationException($"A default branch read ended in a way the step does not know: {remoteDefault.GetType().Name}."),
        };
    }

    /// <summary>
    /// The primary branch the module's <see cref="SoftwareSettings.PrimaryBranch"/> setting names for the
    /// repo <paramref name="repo"/>, or null when it names none, which leaves the remote's default to stand.
    /// </summary>
    public static string? NamedPrimaryBranch(CoreModuleSettings settings, string repo) =>
        settings.ValueOf(SoftwareSettings.PrimaryBranch) is { ValueKind: JsonValueKind.Object } branches
            && branches.TryGetProperty(repo, out JsonElement branch)
            && branch.ValueKind == JsonValueKind.String
            && branch.GetString() is { } named
            && !string.IsNullOrWhiteSpace(named)
                ? named
                : null;

    /// <summary>
    /// The repo the parcel works in as <see cref="RepoAsync"/> chooses it, without writing anything: the one
    /// its repos field names, or the project's only repo when the field is empty or the parcel's type
    /// declares none. It is null where <see cref="RepoAsync"/> would pause: a field naming no repo of the
    /// project or more than one, and an empty or undeclared field in a project with more than one repo.
    /// </summary>
    public static CoreRepo? ChosenRepo(CoreParcel parcel, IReadOnlyList<CoreRepo> repos)
    {
        IReadOnlyList<string> named = parcel.Fields.FirstOrDefault(f => string.Equals(f.Name, SoftwareSettings.ReposField, StringComparison.Ordinal))?.Value?.Items ?? [];
        return named.Count switch
        {
            0 => repos.Count == 1
                ? repos[0]
                : null,
            1 => repos.FirstOrDefault(r => string.Equals(r.Name, named[0], StringComparison.Ordinal)),
            _ => null,
        };
    }

    /// <summary>Whether the parcel's type version declares the <see cref="SoftwareSettings.ReposField"/> field, empty or not.</summary>
    public static bool DeclaresRepos(CoreParcel parcel) =>
        parcel.Fields.Any(f => string.Equals(f.Name, SoftwareSettings.ReposField, StringComparison.Ordinal));

    /// <summary>The repo the task works in, as <see cref="TargetAsync"/> finds it.</summary>
    public static async Task<Needed<CoreRepo>> RepoAsync(StepContext context, CoreProject project, CancellationToken cancellationToken)
    {
        CoreParcel parcel = await context.ParcelAsync(cancellationToken);
        CoreParcelField? field = parcel.Fields.FirstOrDefault(f => string.Equals(f.Name, SoftwareSettings.ReposField, StringComparison.Ordinal));
        IReadOnlyList<CoreRepo> repos = project.Repos;
        if (repos.Count == 0)
        {
            return Needed<CoreRepo>.Paused(await context.PausedAsync(
                NoRepos(project.Name, ShortId.Of(parcel.Id), field),
                step => Levers.NoRepos(step, project.Name),
                cancellationToken));
        }

        string held = string.Join(", ", repos.Select(r => $"'{r.Name}'"));
        if (field is null)
        {
            return repos.Count == 1
                ? Needed<CoreRepo>.Ready(repos[0])
                : Needed<CoreRepo>.Paused(await context.PausedAsync(
                    $"has no repo to act on: project '{project.Name}' has {Count(repos.Count)} ({held}), and parcel {ShortId.Of(parcel.Id)}'s type version declares no '{SoftwareSettings.ReposField}' field to name one.",
                    Levers.NoReposField,
                    cancellationToken));
        }

        IReadOnlyList<string> named = field.Value?.Items ?? [];
        switch (named.Count)
        {
            case 0 when repos.Count == 1:
                await context.SetOwnedFieldAsync(SoftwareSettings.ReposField, new CoreFieldValue(Items: [repos[0].Name]), cancellationToken);
                return Needed<CoreRepo>.Ready(repos[0]);
            case 0:
                return await NameRepoAsync(
                    $"has no repo to act on: project '{project.Name}' has {Count(repos.Count)} ({held}), and the task's '{SoftwareSettings.ReposField}' field names none.");
            case > 1:
                return await NameRepoAsync(
                    $"acts on one repo, and the task's '{SoftwareSettings.ReposField}' field names {named.Count}: {string.Join(", ", named.Select(n => $"'{n}'"))}.");
        }

        return repos.FirstOrDefault(r => string.Equals(r.Name, named[0], StringComparison.Ordinal)) is { } found
            ? Needed<CoreRepo>.Ready(found)
            : await NameRepoAsync(
                $"has no repo to act on: the task's '{SoftwareSettings.ReposField}' field names '{named[0]}', and project '{project.Name}' has no such repo; it has {held}.");

        async Task<Needed<CoreRepo>> NameRepoAsync(string what) =>
            Needed<CoreRepo>.Paused(await context.PausedAsync(what, step => Levers.NameRepo(step, project.Name, ShortId.Of(parcel.Id), [.. repos.Select(r => r.Name)]), cancellationToken));
    }

    /// <summary>
    /// Why a step that acts on a repo pauses in a project with no repos, by what the parcel's repos field
    /// holds: no field in its type version, an empty field, one repo named, or more than one.
    /// </summary>
    private static string NoRepos(string project, string parcel, CoreParcelField? field)
    {
        IReadOnlyList<string> named = field?.Value?.Items ?? [];
        return (field, named.Count) switch
        {
            (null, _) => $"has no repo to act on: project '{project}' has no repos, and parcel {parcel}'s type version declares no '{SoftwareSettings.ReposField}' field.",
            (_, 0) => $"has no repo to act on: project '{project}' has no repos, and the task's '{SoftwareSettings.ReposField}' field names none.",
            (_, 1) => $"has no repo to act on: the task's '{SoftwareSettings.ReposField}' field names '{named[0]}', and project '{project}' has no repos.",
            _ => $"acts on one repo, and the task's '{SoftwareSettings.ReposField}' field names {named.Count}: {string.Join(", ", named.Select(n => $"'{n}'"))}; project '{project}' has no repos.",
        };
    }

    /// <summary>
    /// The value of the module's setting <paramref name="name"/> in the project, its default included,
    /// or null when it has none.
    /// </summary>
    public static async Task<JsonElement?> SettingAsync(StepContext context, string name, CancellationToken cancellationToken) =>
        (await context.SettingsAsync(cancellationToken)).ValueOf(name);

    /// <summary>The example value of the primary-branch setting a lever gives for <paramref name="repo"/>: a single-quoted JSON object naming its branch.</summary>
    internal static string PrimaryBranchExample(string repo) => $"'{{\"{repo}\":\"<branch>\"}}'";

    /// <summary>
    /// A pause for a setting the step needs that has no value and no default, whose lever names the setting and the
    /// command that sets it. <paramref name="exampleNames"/> are the names placed inside <paramref name="example"/>.
    /// </summary>
    public static Task<DispatchAnswer> MissingSettingAsync(
        StepContext context, string name, string what, string example, IReadOnlyList<string> exampleNames, CancellationToken cancellationToken) =>
        context.PausedAsync(what, step => Levers.SetSetting(step, context.Request.Project, name, example, exampleNames), cancellationToken);

    private static string Count(int repos) => repos == 1 ? "1 repo" : $"{repos} repos";
}
