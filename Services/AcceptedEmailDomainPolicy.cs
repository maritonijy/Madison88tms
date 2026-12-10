namespace SupervisorValidation.Services;

public static class AcceptedEmailDomainPolicy
{
    public const string RejectionMessage =
        "This email domain is not accepted. Use your company email address or contact your administrator.";

    public static bool IsAccepted(string email, IEnumerable<string> configuredPatterns)
    {
        var normalizedEmail = email.Trim();
        var atIndex = normalizedEmail.LastIndexOf('@');
        if (atIndex <= 0 || atIndex == normalizedEmail.Length - 1)
            return false;

        var domain = normalizedEmail[(atIndex + 1)..];
        return configuredPatterns.Any(pattern => Matches(normalizedEmail, domain, pattern));
    }

    public static string FormatPatterns(IEnumerable<string> configuredPatterns) =>
        string.Join(", ", configuredPatterns.Where(pattern => !string.IsNullOrWhiteSpace(pattern)));

    private static bool Matches(string email, string domain, string pattern)
    {
        var normalizedPattern = pattern.Trim();
        if (normalizedPattern.Length == 0)
            return false;

        if (normalizedPattern.StartsWith('@'))
            return domain.Equals(normalizedPattern[1..], StringComparison.OrdinalIgnoreCase);

        if (normalizedPattern.StartsWith('.'))
            return email.EndsWith(normalizedPattern, StringComparison.OrdinalIgnoreCase);

        if (normalizedPattern.Contains('@'))
            return email.Equals(normalizedPattern, StringComparison.OrdinalIgnoreCase);

        return domain.Equals(normalizedPattern, StringComparison.OrdinalIgnoreCase);
    }
}
