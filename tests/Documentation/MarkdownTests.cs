using System.Text.RegularExpressions;

namespace Documentation;

/// <summary>Keeps the documents true. Their C# is a copy of an example that this project compiles: the code between
/// <c>// snippet: Name</c> and <c>// endsnippet</c>, shown after <c>&lt;!-- snippet: Name --&gt;</c>.</summary>
public sealed partial class MarkdownTests
{
    private const string MainBranch = "https://github.com/Qyperion/NetDock/blob/main/";

    // A block in any other language needs an example, and so does one that names no language. GitHub shows cs like csharp: it marks C#
    // for another library, which this project does not reference.
    private static readonly string[] LanguagesWithoutExamples = ["cs", "dockerfile", "shell", "text", "yaml"];

    private static readonly string Root = FindRoot();

    private static readonly string[] Documents =
    [
        "README.md",
        "CHANGELOG.md",
        "CONTRIBUTING.md",
        "SECURITY.md",
        "src/NetDock/README.md",
        .. Directory.EnumerateFiles(Path.Combine(Root, "docs"), "*.md", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Root, f)),
    ];

    // Parts with the same name are one example: its using directives are at the top of a file, its statements in a method.
    private static readonly Dictionary<string, string> Examples = Directory
        .EnumerateFiles(Path.Combine(Root, "tests", "Documentation", "Examples"), "*.cs", SearchOption.AllDirectories)
        .SelectMany(f => ExamplePart.Matches(Read(f)))
        .GroupBy(p => p.Groups["name"].Value, p => Unindent(p.Groups["code"].Value))
        .ToDictionary(e => e.Key, e => string.Join('\n', e));

    [GeneratedRegex(@"^ *// snippet: (?<name>\S+)\n(?<code>.*?)^ *// endsnippet$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex ExamplePart { get; }

    [GeneratedRegex(@"^(<!-- snippet: (?<name>\S+) -->\n)?```(?<language>\S*)\n(?<code>.*?)^```$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex Block { get; }

    [GeneratedRegex("""(\]\(|<img src=")(?<target>[^)#\s"]*)(#(?<anchor>[^)\s"]+))?[)"]""")]
    private static partial Regex Link { get; }

    [GeneratedRegex("^#+ (?<text>.+)$", RegexOptions.Multiline)]
    private static partial Regex Heading { get; }

    [GeneratedRegex(@"[^\p{L}\p{N} _-]")]
    private static partial Regex NotInAnchor { get; }

    [Fact]
    public void Blocks_OfEveryDocument_AreCopiesOfExamplesOrInAnotherLanguage() => Assert.All(Documents, document =>
    {
        // Act
        var text = Read(document);
        var blocks = Block.Matches(text);

        // Assert
        foreach (Match block in blocks)
        {
            var name = block.Groups["name"].Value;
            if (name.Length > 0)
                Assert.Equal(Examples.GetValueOrDefault(name, $"There is no example '{name}'."), block.Groups["code"].Value);
            else if (!LanguagesWithoutExamples.Contains(block.Groups["language"].Value))
                Assert.Fail($"The line before this block has to be <!-- snippet: Name -->\n{block.Value}");
        }

        // A block or a marker that the pattern does not match, for example an indented one, would escape the comparison.
        Assert.DoesNotMatch(@"```|~~~|\n *<!-- snippet", Block.Replace(text, ""));
    });

    [Fact]
    public void Examples_AllOfThem_AreShownInADocument()
    {
        // Act
        var shown = Documents.SelectMany(d => Block.Matches(Read(d))).Select(b => b.Groups["name"].Value).Where(n => n.Length > 0);

        // Assert
        Assert.Equal(Examples.Keys.Order(), shown.Distinct().Order());
    }

    [Fact]
    public void Links_WithinTheRepository_LeadToAFileAndAHeading() => Assert.All(Documents, document =>
    {
        // Act
        var links = Link.Matches(Block.Replace(Read(document), ""));

        // Assert
        foreach (Match link in links)
        {
            var target = link.Groups["target"].Value;
            if (target.StartsWith(MainBranch, StringComparison.Ordinal))
                target = Path.Combine(Root, target[MainBranch.Length..]);
            else if (target.Contains(':'))
                continue;

            var file = target.Length > 0 ? Path.Combine(Root, Path.GetDirectoryName(document)!, target) : document;
            Assert.True(Path.Exists(Path.Combine(Root, file)), $"{link.Value} leads to no file.");
            if (link.Groups["anchor"] is { Success: true } anchor)
                Assert.Contains(anchor.Value, Heading.Matches(Block.Replace(Read(file), "")).Select(h => ToAnchor(h.Groups["text"].Value)));
        }
    });

    // As GitHub does it.
    private static string ToAnchor(string heading) => NotInAnchor.Replace(heading.ToLowerInvariant(), "").Replace(' ', '-');

    private static string Unindent(string code)
    {
        var lines = code.Split('\n');
        var indent = lines.Where(l => l.Length > 0).Min(l => l.Length - l.TrimStart().Length);
        return string.Join('\n', lines.Select(l => l.Length > 0 ? l[indent..] : l));
    }

    private static string Read(string file) => File.ReadAllText(Path.Combine(Root, file)).ReplaceLineEndings("\n");

    private static string FindRoot()
    {
        var directory = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(directory, "NetDock.slnx")))
            directory = Path.GetDirectoryName(directory) ?? throw new InvalidOperationException("The root of the repository was not found.");

        return directory;
    }
}
