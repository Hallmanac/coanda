namespace Coanda.Cli;

/// <summary>
/// The report of a daemon that exited before it was ready, quoting across lines what it wrote to its log and
/// printed to its output file. The exception handler prints it as a refusal, as it does a
/// <see cref="Coanda.Core.DomainException"/>, but keeps its line breaks, escaping every other control character.
/// </summary>
public sealed class DaemonStartFailure(string report) : Exception(report);
