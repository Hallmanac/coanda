using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Coanda.Core.FlowRuns;

namespace Coanda.Daemon;

/// <summary>
/// The content hash of a folder, written in the <see cref="FileHash"/> form: the one function an agent
/// step's launch hashes each skill folder it gives its session with, and the one anything comparing
/// against that record calls again. It covers every file in the folder at any depth, a file whose
/// name starts with a dot included, by the file's path relative to the folder with <c>/</c> separators
/// and the file's bytes, and nothing else: not a file's mode, times, or the folder's place on disk,
/// and not an empty folder. It follows no link: a link anywhere in the folder, or the folder itself
/// being one, fails the hash.
/// </summary>
public static class FolderHash
{
    /// <summary>
    /// The hash of the folder at <paramref name="directory"/>. The files are taken in the ordinal order
    /// of their relative paths, and each adds the byte length of its UTF-8 path, the path, and the
    /// SHA-256 digest of its bytes, so where one path or file ends and the next begins cannot be
    /// mistaken. A folder that is gone, a file that cannot be opened, or a link throws an
    /// <see cref="IOException"/> or an <see cref="UnauthorizedAccessException"/>.
    /// </summary>
    public static string Of(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var root = new DirectoryInfo(directory);
        if (FileEntries.IsLink(root))
        {
            throw new IOException($"'{root.FullName}' is a symbolic link or other reparse point, which is never followed.");
        }

        if (!root.Exists)
        {
            throw new DirectoryNotFoundException($"The folder '{root.FullName}' does not exist.");
        }

        List<(string Path, FileInfo File)> files = [];
        Collect(root, string.Empty, files);
        files.Sort((left, right) => string.CompareOrdinal(left.Path, right.Path));

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[sizeof(long)];
        foreach ((string path, FileInfo file) in files)
        {
            byte[] name = Encoding.UTF8.GetBytes(path);
            BinaryPrimitives.WriteInt64BigEndian(length, name.Length);
            hash.AppendData(length);
            hash.AppendData(name);
            using FileStream content = file.OpenRead();
            hash.AppendData(SHA256.HashData(content));
        }

        return FileHash.Prefix + Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static void Collect(DirectoryInfo folder, string prefix, List<(string Path, FileInfo File)> files)
    {
        foreach (FileSystemInfo entry in folder.EnumerateFileSystemInfos("*", FileEntries.Everything))
        {
            string path = prefix + entry.Name;
            switch (entry)
            {
                case { } link when FileEntries.IsLink(link):
                    throw new IOException($"'{link.FullName}' is a symbolic link or other reparse point, which is never followed.");
                case DirectoryInfo inner:
                    Collect(inner, path + "/", files);
                    break;
                case FileInfo file:
                    files.Add((path, file));
                    break;
            }
        }
    }
}
