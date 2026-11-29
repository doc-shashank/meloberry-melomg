namespace Melomg.Cli.Parsing;

public static class CommandTokenizer
{
    internal static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--out", "--app-data", "--model", "--provider", "--confidence", "--iou",
        "--title", "--view", "--page", "--category", "--min-conf",
        "--format", "--dpi", "--quality", "--padding",
        "--mask-match", "--mask-style", "--mask-color", "--naming",
        "--set", "--move", "--caption", "--label", "--num", "--index",
        "--match", "--style", "--color", "--cli-prefix"
    };

    internal static readonly HashSet<string> BooleanFlagOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "project", "refresh", "retain-db", "offline",
        "include-caption", "mask-all", "no-masks", "meta", "keep-overlay", "manifest",
        "overlay", "skip-model", "keep-model", "force",
        "quiet", "verbose"
    };
}
