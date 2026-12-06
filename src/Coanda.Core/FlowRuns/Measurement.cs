namespace Coanda.Core.FlowRuns;

/// <summary>
/// What one agent step cost: tokens, cost in US dollars, turns, and how long it took.
/// <see cref="Tokens"/> is the total; the four counts after <see cref="Duration"/> split it into
/// input, output, cache read, and cache write tokens, and are all null on a measurement that does
/// not split its total, as every one recorded before the split was.
/// </summary>
public sealed record Measurement(
    long Tokens,
    decimal CostUsd,
    int Turns,
    TimeSpan Duration,
    long? InputTokens = null,
    long? OutputTokens = null,
    long? CacheReadTokens = null,
    long? CacheWriteTokens = null);
