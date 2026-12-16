namespace SupervisorValidation.Services;

/// <summary>
/// Accounts reserved for private workflow and form-functionality checks.
/// Their records remain usable by the test accounts themselves but are not
/// exposed through shared employee or administrator data views.
/// </summary>
public static class AccountPrivacyPolicy
{
    public static IReadOnlySet<string> IsolatedTestEmails { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "toni.madison88@outlook.com",
            "mhark@madison88.com"
        };

    public static bool IsIsolatedTestEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email)
        && IsolatedTestEmails.Contains(email.Trim());
}
