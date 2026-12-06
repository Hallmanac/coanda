namespace Coanda.Core.FlowRuns;

/// <summary>
/// One skill an agent step's launch gave its session: the skill's <see cref="Name"/>, the
/// <see cref="Module"/> that ships it under the name its manifest gives, the <see cref="Version"/>
/// that manifest gives, and <see cref="Hash"/>, the content hash of the skill's folder in that
/// module as read at the launch, written in the <see cref="FileHash"/> form. The hash covers each
/// file's path relative to the folder and its bytes, and not its file mode.
/// </summary>
public sealed record LaunchedSkill(string Name, string Module, string Version, string Hash);
