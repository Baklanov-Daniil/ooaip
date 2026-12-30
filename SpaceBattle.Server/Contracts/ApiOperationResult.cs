namespace SpaceBattle.Server.Contracts;

public sealed record ApiOperationResult<T>(
    int StatusCode,
    T? Value,
    string? Error = null,
    string? Location = null,
    int? RetryAfterSeconds = null,
    object? Details = null,
    IReadOnlyDictionary<string, string>? Headers = null)
{
    public static ApiOperationResult<T> Success(
        T value,
        int status = 200,
        string? location = null,
        IReadOnlyDictionary<string, string>? headers = null) =>
        new(status, value, null, location, null, null, headers);

    public static ApiOperationResult<T> Failure(
        int status,
        string error,
        object? details = null,
        int? retryAfterSeconds = null) =>
        new(status, default, error, null, retryAfterSeconds, details, null);
}
