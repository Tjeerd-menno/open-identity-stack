namespace OpenIdentityStack.TestSupport;

/// <summary>
/// Finds repository files from a test's output directory. Tests use this instead of walking up from
/// AppContext.BaseDirectory themselves; RepositoryFilesTests in Architecture.Tests rejects new copies.
/// </summary>
internal static class RepositoryFiles
{
    internal static string Root { get; } = FindRoot();

    internal static string PathTo(params string[] relativeParts) => Path.Combine([Root, .. relativeParts]);

    internal static string ReadAllText(params string[] relativeParts) => File.ReadAllText(PathTo(relativeParts));

    private static string FindRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "OpenIdentityStack.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Could not find the repository root (OpenIdentityStack.slnx) above the test output directory.");
    }
}
