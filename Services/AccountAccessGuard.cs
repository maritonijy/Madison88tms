using Microsoft.Extensions.Caching.Memory;

namespace SupervisorValidation.Services;

public interface IAccountAccessGuard
{
    Task<bool> IsActiveAsync(Guid userId, CancellationToken cancellationToken = default);
    void Invalidate(Guid userId);
}

/// <summary>
/// Blocks signed-in users whose account was deactivated by an administrator.
/// Supabase Auth is the single source of truth for account status; the answer is
/// cached briefly so each request does not call the provider.
/// </summary>
public sealed class AccountAccessGuard(
    ISupabaseAuthService auth,
    IMemoryCache cache,
    ILogger<AccountAccessGuard> logger) : IAccountAccessGuard
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(30);

    public async Task<bool> IsActiveAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        string key = CacheKey(userId);
        if (cache.TryGetValue(key, out bool cached)) return cached;

        try
        {
            var state = await auth.GetAccountStateAsync(userId, cancellationToken);
            var active = state?.IsActive ?? true;
            cache.Set(key, active, CacheDuration);
            return active;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or InvalidOperationException or System.Text.Json.JsonException or TaskCanceledException)
        {
            // Never lock a user out because the provider could not be reached.
            logger.LogWarning(exception, "The account status could not be checked.");
            return true;
        }
    }

    public void Invalidate(Guid userId) => cache.Remove(CacheKey(userId));

    private static string CacheKey(Guid userId) => $"account-active:{userId}";
}
