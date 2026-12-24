namespace DiskHashWatch;

public static class ExclusionRules
{
    // Paths use exact spelling so one case-sensitive tree cannot exclude its sibling.
    // Only an explicit extension suffix applies at arbitrary depth.
    public static string[] Validate(IEnumerable<string> lines)
    {
        var rules = new HashSet<string>(StringComparer.Ordinal);
        foreach (string line in lines)
        {
            string rule = line.Trim().Replace('/', '\\');
            if (rule.Length == 0) continue;
            bool extension = rule.StartsWith("*.", StringComparison.Ordinal);
            var path = extension ? rule[2..] : Path.TrimEndingDirectorySeparator(rule);
            if (path.Length == 0 || extension && path.Contains('\\') || Path.IsPathRooted(path)
                || path.Split('\\').Any(part => part is "" or "." or ".." || part.EndsWith('.') ||
                    part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new InvalidDataException(CoreText.Format("排除规则无效。请检查 {0}", rule));
            rules.Add(rule);
        }
        return rules.ToArray();
    }

    internal static bool Matches(string relative, string[] rules)
    {
        foreach (string rule in rules)
        {
            if (rule.StartsWith("*.", StringComparison.Ordinal)
                ? relative.AsSpan().EndsWith(rule.AsSpan(1), StringComparison.OrdinalIgnoreCase)
                : rule.EndsWith('\\') ? relative.StartsWith(rule, StringComparison.Ordinal) : relative == rule)
                return true;
        }
        return false;
    }
}
