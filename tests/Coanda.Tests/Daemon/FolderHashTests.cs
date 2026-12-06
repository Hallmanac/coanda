using Coanda.Core.FlowRuns;
using Coanda.Daemon;

namespace Coanda.Tests.Daemon;

/// <summary>
/// A folder's content hash covers every file in it at any depth by its relative path and bytes, and
/// nothing else, and follows no link.
/// </summary>
public sealed class FolderHashTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("coanda-folder-hash-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void A_folders_hash_is_written_in_the_file_hash_form_and_is_the_same_for_identical_files_at_another_location()
    {
        string one = Folder("one", ("SKILL.md", "Say hello."), ("scripts/run.sh", "echo hi"), (".hidden", "kept"));
        string two = Folder("elsewhere/two", (".hidden", "kept"), ("scripts/run.sh", "echo hi"), ("SKILL.md", "Say hello."));

        string hash = FolderHash.Of(one);

        Assert.True(FileHash.IsHash(hash));
        Assert.Equal(hash, FolderHash.Of(two));
        Assert.Equal(hash, FolderHash.Of(one + Path.DirectorySeparatorChar));
    }

    /// <summary>A change to a folder, made on a copy of a base folder, that must change its hash.</summary>
    public static TheoryData<string, Action<string>> Changes() => new()
    {
        { "a byte of a file", f => File.WriteAllText(Path.Combine(f, "SKILL.md"), "Say hellO.") },
        { "a byte of a nested file", f => File.WriteAllText(Path.Combine(f, "scripts", "deep", "run.sh"), "echo ho") },
        { "a byte of a dot-named file", f => File.WriteAllText(Path.Combine(f, ".config"), "y") },
        { "an added file", f => File.WriteAllText(Path.Combine(f, "extra.md"), string.Empty) },
        { "an added nested file", f => File.WriteAllText(Path.Combine(f, "scripts", "deep", "extra.sh"), "echo hi") },
        { "an added dot-named file", f => File.WriteAllText(Path.Combine(f, ".extra"), "x") },
        { "a removed file", f => File.Delete(Path.Combine(f, ".config")) },
        { "a removed nested file", f => File.Delete(Path.Combine(f, "scripts", "deep", "run.sh")) },
        { "a renamed file", f => File.Move(Path.Combine(f, "SKILL.md"), Path.Combine(f, "Skill.md")) },
        { "a renamed nested file", f => File.Move(Path.Combine(f, "scripts", "deep", "run.sh"), Path.Combine(f, "scripts", "deep", "go.sh")) },
        { "a renamed nested folder", f => Directory.Move(Path.Combine(f, "scripts", "deep"), Path.Combine(f, "scripts", "deeper")) },
        { "a file moved up a folder", f => File.Move(Path.Combine(f, "scripts", "deep", "run.sh"), Path.Combine(f, "scripts", "run.sh")) },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void A_folders_hash_changes_with(string change, Action<string> make)
    {
        string before = Folder("before", ("SKILL.md", "Say hello."), ("scripts/deep/run.sh", "echo hi"), (".config", "x"));
        string after = Folder("after", ("SKILL.md", "Say hello."), ("scripts/deep/run.sh", "echo hi"), (".config", "x"));
        Assert.Equal(FolderHash.Of(before), FolderHash.Of(after));

        make(after);

        Assert.True(FolderHash.Of(before) != FolderHash.Of(after), $"The hash did not change with {change}.");
    }

    [Fact]
    public void Where_one_path_or_file_ends_and_the_next_begins_cannot_be_mistaken()
    {
        Assert.NotEqual(FolderHash.Of(Folder("a-bc", ("a", "bc"))), FolderHash.Of(Folder("ab-c", ("ab", "c"))));
        Assert.NotEqual(FolderHash.Of(Folder("two", ("a", "b"), ("c", "d"))), FolderHash.Of(Folder("one", ("a", "bcd"))));
        Assert.NotEqual(FolderHash.Of(Folder("nested", ("a/b", "c"))), FolderHash.Of(Folder("flat", ("a_b", "c"))));
    }

    [Fact]
    public void A_folder_that_is_gone_cannot_be_hashed()
    {
        Assert.Throws<DirectoryNotFoundException>(() => FolderHash.Of(Path.Combine(root, "gone")));
    }

    [Fact]
    public void A_link_inside_the_folder_or_the_folder_being_one_is_never_followed()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Creating a link there needs a privilege the test runner may not hold.
        }

        string target = Folder("target", ("SKILL.md", "Elsewhere."));
        string holding = Folder("holding", ("SKILL.md", "Say hello."));
        File.CreateSymbolicLink(Path.Combine(holding, "secret.md"), Path.Combine(target, "SKILL.md"));
        string linked = Path.Combine(root, "linked");
        Directory.CreateSymbolicLink(linked, target);
        string nested = Folder("nested", ("SKILL.md", "Say hello."));
        Directory.CreateSymbolicLink(Path.Combine(nested, "inner"), target);

        Assert.Contains("never followed", Assert.Throws<IOException>(() => FolderHash.Of(holding)).Message, StringComparison.Ordinal);
        Assert.Contains("never followed", Assert.Throws<IOException>(() => FolderHash.Of(linked)).Message, StringComparison.Ordinal);
        Assert.Contains("never followed", Assert.Throws<IOException>(() => FolderHash.Of(nested)).Message, StringComparison.Ordinal);
    }

    private string Folder(string name, params (string Relative, string Text)[] files)
    {
        string folder = Path.Combine([root, .. name.Split('/')]);
        Directory.CreateDirectory(folder);
        foreach ((string relative, string text) in files)
        {
            string path = Path.Combine([folder, .. relative.Split('/')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? folder);
            File.WriteAllText(path, text);
        }

        return folder;
    }
}
