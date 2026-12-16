using System.Buffers.Binary;
using System.Globalization;
using Coanda.Sdk.Repositories;

namespace Coanda.Tests.Sdk.Repositories;

/// <summary>Helpers for tests that run real git under <see cref="Git.Environment"/> with one of its guards taken away.</summary>
internal static class RealGit
{
    /// <summary>
    /// <see cref="Git.Environment"/> with only the setting named <paramref name="key"/> left out and <c>GIT_CONFIG_COUNT</c>
    /// counting what is left, so every other shipped guard stays in place.
    /// </summary>
    public static Dictionary<string, string> EnvironmentWithout(string key)
    {
        Dictionary<string, string> variables = Git.Environment
            .Where(v => !v.Key.StartsWith("GIT_CONFIG_", StringComparison.Ordinal))
            .ToDictionary(StringComparer.Ordinal);
        (string Key, string Value)[] settings = [.. Git.Settings.Where(s => s.Key != key)];
        Assert.Equal(Git.Settings.Count - 1, settings.Length);
        for (int i = 0; i < settings.Length; i++)
        {
            variables[$"GIT_CONFIG_KEY_{i}"] = settings[i].Key;
            variables[$"GIT_CONFIG_VALUE_{i}"] = settings[i].Value;
        }

        variables["GIT_CONFIG_COUNT"] = settings.Length.ToString(CultureInfo.InvariantCulture);
        return variables;
    }

    /// <summary>
    /// Rewrites the entry for <paramref name="commit"/> in the commit-graph file at <paramref name="path"/> so that its
    /// first parent is <paramref name="parent"/>: it finds both in the object id lookup chunk, through the chunk table
    /// and the fanout's commit count, and writes the parent's position over the first-parent position in the commit's
    /// entry in the commit data chunk, as git's commit-graph format lays them out. Git does not check the file's checksum when it reads it.
    /// </summary>
    public static void ForgeFirstParent(string path, string commit, string parent)
    {
        Assert.True(File.Exists(path), $"git wrote no commit-graph at {path}.");
        byte[] graph = File.ReadAllBytes(path);
        Assert.Equal("CGPH"u8.ToArray(), graph[..4]);
        int hashLength = graph[5] switch
        {
            1 => 20,
            2 => 32,
            byte other => throw new InvalidOperationException($"The commit-graph names hash version {other}."),
        };

        long fanout = -1;
        long lookup = -1;
        long data = -1;
        for (int chunk = 0; chunk < graph[6]; chunk++)
        {
            int entry = 8 + (chunk * 12);
            uint id = BinaryPrimitives.ReadUInt32BigEndian(graph.AsSpan(entry));
            long offset = (long)BinaryPrimitives.ReadUInt64BigEndian(graph.AsSpan(entry + 4));
            (fanout, lookup, data) = id switch
            {
                0x4F494446 => (offset, lookup, data), // OIDF
                0x4F49444C => (fanout, offset, data), // OIDL
                0x43444154 => (fanout, lookup, offset), // CDAT
                _ => (fanout, lookup, data),
            };
        }

        Assert.True(fanout >= 0 && lookup >= 0 && data >= 0, "The commit-graph lacks its fanout, object id lookup, or commit data chunk.");
        int count = (int)BinaryPrimitives.ReadUInt32BigEndian(graph.AsSpan((int)fanout + (255 * 4)));
        int Position(string id) => Enumerable.Range(0, count)
            .Single(i => Convert.ToHexStringLower(graph, (int)lookup + (i * hashLength), hashLength) == id);
        int at = (int)data + (Position(commit) * (hashLength + 16)) + hashLength;
        BinaryPrimitives.WriteUInt32BigEndian(graph.AsSpan(at), (uint)Position(parent));

        // git writes the file read-only
        File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        File.WriteAllBytes(path, graph);
    }
}
