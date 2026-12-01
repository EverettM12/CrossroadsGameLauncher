using System.Text.RegularExpressions;

namespace CrossroadsGameLauncher.Services;

public static class GameTitleFormatter
{
    private static readonly Regex BracketedTagRegex = new(@"\s*\[[^\]]*\]", RegexOptions.Compiled);
    private static readonly Regex MultipleWhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    public static string CleanXciTitle(string filePath)
    {
        string title = Path.GetFileNameWithoutExtension(filePath);

        // XCI filenames commonly contain title IDs, versions, and dump tags in brackets.
        title = BracketedTagRegex.Replace(title, " ");

        // Turn underscores into regular word separators and collapse spacing.
        title = title.Replace('_', ' ');
        title = MultipleWhitespaceRegex.Replace(title, " ").Trim();

        return title;
    }
}
