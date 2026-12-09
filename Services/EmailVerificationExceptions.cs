namespace SupervisorValidation.Services;

public sealed class OtpRateLimitException(string message, int retryAfterSeconds) : Exception(message)
{
    public int RetryAfterSeconds { get; } = retryAfterSeconds;
}

public sealed class EmailDeliveryException(
    string message,
    string smtpStatusCode,
    Exception innerException) : Exception(message, innerException)
{
    public string SmtpStatusCode { get; } = smtpStatusCode;
}
