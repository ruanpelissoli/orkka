namespace Orkka.Modules.Tasks.Contracts;

using System.Globalization;
using System.Text;

/// <summary>
/// Project naming takes precedence over the ticket source's template:
/// <c>{type}</c> (feature, bugfix, refactor, improvement), <c>{key}</c> (SHOP-12) and <c>{slug}</c>
/// (the title, lower-case and hyphenated). Always a valid git ref name, or null when the template
/// renders to nothing usable — the caller then falls back to Orkka's own naming.
/// </summary>
public static class TrackerBranchName
{
    public const string DefaultTemplate = "{type}/{key}-{slug}";
    private const int MaxSlug = 40;
    private const int MaxLength = 120;

    public static string? Render(
        string? template, TaskType type, string ticketKey, string title,
        string? projectPrefix = null, bool includeDescription = true, IEnumerable<string>? labels = null)
    {
        if (projectPrefix is not null)
        {
            var prefix = projectPrefix is "feature" or "hotfix" or "breaking"
                ? projectPrefix : AutomaticPrefix(type, labels);
            // GitHub keys are owner/repo#123. Keep the namespace to distinguish issues with
            // the same number while leaving exactly one slash between prefix and ticket.
            // Reserve space for the issue number before shortening a long repository name.
            var hash = ticketKey.LastIndexOf('#');
            var number = hash >= 0 ? Sanitize(ticketKey[(hash + 1)..]) : "";
            var key = number.Length > 0
                ? Sanitize(ticketKey[..hash].Replace('/', '-'), MaxLength - prefix.Length - number.Length - 2) + "-" + number
                : Sanitize(ticketKey.Replace('/', '-'));
            var stem = $"{prefix}/{key.TrimStart('-')}";
            if (stem.EndsWith('/')) return null;
            var description = includeDescription ? Slug(StripKeyPrefix(title, ticketKey)) : "";
            var available = MaxLength - stem.Length - 1;
            if (description.Length == 0 || available <= 0) return stem;
            return $"{stem}-{description[..Math.Min(description.Length, available)].TrimEnd('-')}";
        }

        var typeName = type switch
        {
            TaskType.BugFix => "bugfix",
            TaskType.Refactor => "refactor",
            TaskType.Improvement => "improvement",
            _ => "feature",
        };

        var raw = (string.IsNullOrWhiteSpace(template) ? DefaultTemplate : template)
            .Replace("{type}", typeName, StringComparison.Ordinal)
            .Replace("{key}", ticketKey, StringComparison.Ordinal)
            .Replace("{slug}", Slug(StripKeyPrefix(title, ticketKey)), StringComparison.Ordinal);

        var name = Sanitize(raw);
        return name.Length == 0 ? null : name;
    }

    private static string AutomaticPrefix(TaskType type, IEnumerable<string>? labels)
    {
        return BranchLabel(labels).Prefix ?? (type == TaskType.BugFix ? "hotfix" : "feature");
    }

    /// <summary>Return the actual label so intake can retain it within the task tag limit.</summary>
    public static (string? Label, string? Prefix) BranchLabel(IEnumerable<string>? labels)
    {
        string? hotfix = null, feature = null;
        foreach (var label in labels ?? [])
        {
            switch (label?.Trim().ToLowerInvariant())
            {
                case "breaking" or "breaking-change" or "breaking change": return (label, "breaking");
                case "hotfix": hotfix = label; break;
                case "feature": feature = label; break;
            }
        }
        if (hotfix is not null) return (hotfix, "hotfix");
        return feature is not null ? (feature, "feature") : (null, null);
    }

    /// <summary>Imported titles read "[SHOP-12] Add invoice export"; the key is already in the name.</summary>
    private static string StripKeyPrefix(string title, string key)
    {
        var prefix = $"[{key}]";
        return title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? title[prefix.Length..] : title;
    }

    private static string Slug(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue; // é → e
            sb.Append(char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-');
        }

        var slug = Collapse(sb.ToString(), '-').Trim('-');
        if (slug.Length > MaxSlug)
            slug = slug[..MaxSlug].TrimEnd('-');
        return slug;
    }

    /// <summary>
    /// Keeps what git allows in a ref name (git check-ref-format): ASCII letters, digits, and
    /// <c>/ - _ .</c>; no empty, dot-led or ".lock" components, no "..", no trailing dot.
    /// </summary>
    private static string Sanitize(string name, int limit = MaxLength)
    {
        if (limit <= 0) return "";
        var sb = new StringBuilder();
        foreach (var c in name)
            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.' ? c : '-');

        var parts = Collapse(Collapse(sb.ToString(), '-'), '.')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim('-', '.'))
            .Select(p => p.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) ? p[..^5] : p)
            .Where(p => p.Length > 0);

        var joined = string.Join('/', parts);
        if (joined.Length > limit)
            joined = joined[..limit].TrimEnd('-', '.', '/');
        return joined;
    }

    private static string Collapse(string text, char c)
    {
        var doubled = new string(c, 2);
        while (text.Contains(doubled, StringComparison.Ordinal))
            text = text.Replace(doubled, c.ToString(), StringComparison.Ordinal);
        return text;
    }
}
