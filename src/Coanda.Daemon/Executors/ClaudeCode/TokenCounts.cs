using System.Text.Json;
using Coanda.Core.FlowRuns;

namespace Coanda.Daemon.Executors.ClaudeCode;

/// <summary>
/// The four kinds of token a Claude Code process reports, kept apart, with <see cref="Total"/>
/// their sum. Each is read with <see cref="ClaudeStream.Count"/>, so a figure that is absent or not a
/// whole number counts as zero, and every sum is checked when the counts are made, so counts whose
/// total would overflow throw rather than wrap.
/// </summary>
public readonly record struct TokenCounts
{
    public static readonly TokenCounts Zero = new(0, 0, 0, 0);

    public TokenCounts(long input, long output, long cacheRead, long cacheWrite)
    {
        Input = input;
        Output = output;
        CacheRead = cacheRead;
        CacheWrite = cacheWrite;
        Total = checked(input + output + cacheRead + cacheWrite);
    }

    public long Input { get; }

    public long Output { get; }

    public long CacheRead { get; }

    public long CacheWrite { get; }

    /// <summary>The four kinds added together.</summary>
    public long Total { get; }

    /// <summary>The figures of an assistant message's or a result's <c>usage</c>.</summary>
    public static TokenCounts FromUsage(JsonElement usage) =>
        Read(usage, "input_tokens", "output_tokens", "cache_read_input_tokens", "cache_creation_input_tokens");

    /// <summary>The figures of one model in a result's per-model usage.</summary>
    public static TokenCounts FromModel(JsonElement model) =>
        Read(model, "inputTokens", "outputTokens", "cacheReadInputTokens", "cacheCreationInputTokens");

    public static TokenCounts operator +(TokenCounts first, TokenCounts second) => new(
        checked(first.Input + second.Input),
        checked(first.Output + second.Output),
        checked(first.CacheRead + second.CacheRead),
        checked(first.CacheWrite + second.CacheWrite));

    /// <summary>A measurement whose total is <see cref="Total"/> and whose four counts are these.</summary>
    public Measurement Measure(decimal costUsd, int turns, TimeSpan duration) =>
        new(Total, costUsd, turns, duration, Input, Output, CacheRead, CacheWrite);

    private static TokenCounts Read(JsonElement element, string input, string output, string cacheRead, string cacheWrite) =>
        element.ValueKind == JsonValueKind.Object
            ? new TokenCounts(
                ClaudeStream.Count(element, input) ?? 0L,
                ClaudeStream.Count(element, output) ?? 0L,
                ClaudeStream.Count(element, cacheRead) ?? 0L,
                ClaudeStream.Count(element, cacheWrite) ?? 0L)
            : Zero;
}
