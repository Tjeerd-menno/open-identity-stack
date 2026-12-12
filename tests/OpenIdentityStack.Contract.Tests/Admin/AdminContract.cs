using System.Text.RegularExpressions;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Contract.Tests.Admin;

internal static class AdminContract
{
    internal static string Operation(string pathBlock, string method) => Block(pathBlock, method);

    internal static string Schema(string contract, string name) => Block(contract, name);

    private static string Block(string text, string name)
    {
        string block = Regex.Match(text, @"^    " + Regex.Escape(name) + @":\r?\n[\s\S]*?(?=^    \w|\z)", RegexOptions.Multiline).Value;
        block.ShouldNotBeEmpty($"Expected a {name} block.");
        return block;
    }

    internal static string ContractPathBlock(string contract, string path) =>
        Regex.Match(contract, @"^  " + Regex.Escape(path) + @"\r?\n[\s\S]*?(?=^  /|^components:|\z)", RegexOptions.Multiline).Value;

    internal static string ReadContract() =>
        RepositoryFiles.ReadAllText("contracts", "openapi", "001-openiddict-iam", "admin-api.yaml");
}
