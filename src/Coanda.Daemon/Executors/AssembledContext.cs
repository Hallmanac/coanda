namespace Coanda.Daemon.Executors;

/// <summary>
/// A context <see cref="ContextAssembler"/> assembled, at most <see cref="ContextAssembler.Cap"/>
/// characters long, and what the cap left out of the context assembled without it: the lines after the
/// kept prefix, and the uncut context's length less the kept prefix's. Both are zero when nothing was cut.
/// </summary>
public sealed record AssembledContext(string Text, int LinesLeftOut, int CharactersLeftOut)
{
    /// <summary>Whether the cap cut the context, so it ends with the line beginning with <see cref="ContextAssembler.CutLabel"/>.</summary>
    public bool IsCut => LinesLeftOut > 0;
}
