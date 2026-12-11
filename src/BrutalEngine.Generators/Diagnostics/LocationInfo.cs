using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace BrutalEngine.Generators.Diagnostics;

/// <summary>
/// A source location as values only (file path, text span, line span), so a pipeline value can carry it without
/// holding a syntax tree and still compare equal between runs.
/// </summary>
/// <param name="FilePath">The syntax tree's file path.</param>
/// <param name="Span">The character span in the file.</param>
/// <param name="LineSpan">The same span as zero-based lines and columns.</param>
internal sealed record LocationInfo(string FilePath, TextSpan Span, LinePositionSpan LineSpan)
{
    /// <summary>The location of <paramref name="token"/>.</summary>
    public static LocationInfo From(SyntaxToken token) => From(token.GetLocation());

    /// <summary>The location of <paramref name="node"/>.</summary>
    public static LocationInfo From(SyntaxNode node) => From(node.GetLocation());

    /// <summary>The same file, span and lines as <paramref name="location"/>.</summary>
    public static LocationInfo From(Location location) =>
        new(location.SourceTree?.FilePath ?? string.Empty, location.SourceSpan, location.GetLineSpan().Span);

    /// <summary>A location that points at the same file, span and lines.</summary>
    public Location ToLocation() => Location.Create(FilePath, Span, LineSpan);
}
