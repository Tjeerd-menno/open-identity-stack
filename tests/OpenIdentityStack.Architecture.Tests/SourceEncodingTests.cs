using System.Text;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Source files are UTF-8 without a byte order mark. Visual Studio saves new files with one by default, and
/// #674 slipped a BOM into RemotePermissionManifestFetcherTests.cs that way. It shows up as a one-character
/// change on the first line of the diff and breaks tools that read the first bytes of a file.
/// EF Core writes a BOM into the migrations it generates, so those are skipped.
/// </summary>
public sealed class SourceEncodingTests
{
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private static readonly HashSet<string> SourceExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".ts", ".tsx", ".js", ".mjs", ".cjs", ".yml", ".yaml", ".md", ".py", ".sh",
    };

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.Ordinal)
    {
        ".git", "bin", "obj", "node_modules", "dist", "Migrations",
    };

    [Fact]
    public void SourceFiles_HaveNoUtf8ByteOrderMark()
    {
        string repoRoot = RepositoryFiles.Root;
        var violations = new List<string>();
        foreach (string file in EnumerateSourceFiles(repoRoot))
        {
            if (StartsWithUtf8Bom(file))
            {
                violations.Add(
                    $"{SourceText.Relative(repoRoot, file)}: starts with a UTF-8 byte order mark. Save the file as UTF-8 without BOM (in Visual Studio: File > Save As > the arrow next to Save > Save with Encoding > Unicode (UTF-8 without signature)), or delete its first three bytes (EF BB BF).");
            }
        }

        violations.Sort(StringComparer.Ordinal);
        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void BomCheck_RejectsTheHistoricalBomPrefixedTestFile()
    {
        byte[] withBom = [.. Utf8Bom, .. Encoding.UTF8.GetBytes("using System.Net;\r\nusing System.Text;\r\n")];
        byte[] withoutBom = Encoding.UTF8.GetBytes("using System.Net;\r\nusing System.Text;\r\n");

        StartsWithUtf8Bom(withBom).ShouldBeTrue();
        StartsWithUtf8Bom(withoutBom).ShouldBeFalse();
        StartsWithUtf8Bom([]).ShouldBeFalse();
    }

    private static bool StartsWithUtf8Bom(ReadOnlySpan<byte> content) => content.StartsWith(Utf8Bom);

    private static bool StartsWithUtf8Bom(string file)
    {
        using FileStream stream = File.OpenRead(file);
        byte[] head = new byte[Utf8Bom.Length];
        int read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return StartsWithUtf8Bom(head.AsSpan(0, read));
    }

    private static IEnumerable<string> EnumerateSourceFiles(string directory)
    {
        foreach (string file in Directory.EnumerateFiles(directory))
        {
            if (SourceExtensions.Contains(Path.GetExtension(file)))
            {
                yield return file;
            }
        }

        foreach (string subdirectory in Directory.EnumerateDirectories(directory))
        {
            if (SkippedDirectories.Contains(Path.GetFileName(subdirectory)))
            {
                continue;
            }

            foreach (string file in EnumerateSourceFiles(subdirectory))
            {
                yield return file;
            }
        }
    }
}