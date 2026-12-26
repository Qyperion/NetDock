namespace NetDock.Cli;

/// <summary>Replaces secret values with <c>***</c> in text that people read.</summary>
internal sealed class SecretMask(IEnumerable<string> values)
{
    private readonly string[] _secrets =
    [
        .. values
            // A command writes a value of several lines line by line, so the whole value is in no line.
            .SelectMany(v => v.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            // Docker also writes values in quotes and then escapes these characters.
            .SelectMany(l => new[] { l, l.Replace(@"\", @"\\").Replace("\"", "\\\"").Replace("\t", @"\t") })
            // The longest first: a shorter one inside it would leave the rest readable.
            .OrderByDescending(s => s.Length),
    ];

    public string Apply(string text) => _secrets.Aggregate(text, (masked, secret) => masked.Replace(secret, "***"));
}
