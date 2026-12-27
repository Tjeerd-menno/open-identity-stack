using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace OpenIdentityStack.Architecture.Tests;

internal static class SourceText
{
    internal readonly record struct TestMethod(string Name, int Line, string Body);

    internal static string Relative(string repoRoot, string file) =>
        Path.GetRelativePath(repoRoot, file).Replace('\\', '/');

    internal static int LineAt(string source, int index)
    {
        int line = 1;
        int end = Math.Min(index, source.Length);
        for (int i = 0; i < end; i++)
        {
            if (source[i] == '\n')
            {
                line++;
            }
        }

        return line;
    }

    /// <summary>
    /// Replaces comments with spaces and keeps every other character, so indexes still
    /// point at the same place in the original file.
    /// </summary>
    internal static string StripComments(string source) =>
        StripComments(source, CSharpSyntaxTree.ParseText(source).GetRoot());

    private static string StripComments(string source, SyntaxNode root)
    {
        char[] text = source.ToCharArray();
        foreach (SyntaxTrivia trivia in root.DescendantTrivia())
        {
            if (trivia.Kind() is not (SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia
                or SyntaxKind.SingleLineDocumentationCommentTrivia or SyntaxKind.MultiLineDocumentationCommentTrivia))
            {
                continue;
            }

            for (int i = trivia.FullSpan.Start; i < trivia.FullSpan.End; i++)
            {
                if (text[i] is not ('\r' or '\n'))
                {
                    text[i] = ' ';
                }
            }
        }

        return new string(text);
    }

    internal static bool TryMethodBody(string source, string methodName, out int line, out string body)
    {
        SyntaxNode root = CSharpSyntaxTree.ParseText(source).GetRoot();
        foreach (SyntaxNode node in root.DescendantNodes())
        {
            (SyntaxToken name, BlockSyntax? block) = node switch
            {
                MethodDeclarationSyntax method => (method.Identifier, method.Body),
                LocalFunctionStatementSyntax local => (local.Identifier, local.Body),
                _ => default,
            };
            if (block is not null && name.ValueText == methodName)
            {
                line = LineAt(source, name.SpanStart);
                body = StripComments(source, root)[block.OpenBraceToken.Span.End..block.CloseBraceToken.SpanStart];
                return true;
            }
        }

        line = 0;
        body = string.Empty;
        return false;
    }

    internal static List<TestMethod> TestMethods(string source)
    {
        SyntaxNode root = CSharpSyntaxTree.ParseText(source).GetRoot();
        string stripped = StripComments(source, root);
        var methods = new List<TestMethod>();
        foreach (MethodDeclarationSyntax method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            if (!method.AttributeLists.SelectMany(list => list.Attributes).Any(attribute =>
                attribute.Name.GetLastToken().ValueText is "Fact" or "Theory" or "FactAttribute" or "TheoryAttribute"))
            {
                continue;
            }

            string? body = method.Body is { } block
                ? stripped[block.OpenBraceToken.Span.End..block.CloseBraceToken.SpanStart]
                : method.ExpressionBody is { } arrow
                    ? stripped[arrow.Expression.SpanStart..arrow.Expression.Span.End]
                    : null;
            if (body is not null)
            {
                methods.Add(new TestMethod(method.Identifier.ValueText, LineAt(source, method.ReturnType.SpanStart), body));
            }
        }

        return methods;
    }

    internal static bool IsUnderSkippedDirectory(string repoRoot, string file)
    {
        string relative = Path.GetRelativePath(repoRoot, file);
        foreach (string segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (segment is ".git" or "bin" or "obj" or "node_modules" or "dist")
            {
                return true;
            }
        }

        return false;
    }
}
