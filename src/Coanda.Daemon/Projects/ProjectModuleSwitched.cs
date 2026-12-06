namespace Coanda.Daemon.Projects;

/// <summary>
/// The answer to switching the module <see cref="Module"/> on (<see cref="On"/> true) or off for the project
/// <see cref="Project"/>: whether the switch recorded anything, which it does not when the module already
/// stood that way, and the project's modules as they stand after it, in ordinal order.
/// </summary>
public sealed record ProjectModuleSwitched(string Project, string Module, bool On, bool Changed, IReadOnlyList<string> Modules);
