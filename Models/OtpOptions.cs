namespace SupervisorValidation.Models;

public sealed class OtpOptions
{
    public string SigningKey { get; set; } = string.Empty;
    public int CodeLifetimeMinutes { get; set; } = 5;
    public int MaximumAttempts { get; set; } = 5;
    public int ResendCooldownSeconds { get; set; } = 60;
}
