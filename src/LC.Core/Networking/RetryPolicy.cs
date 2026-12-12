namespace LC.Core.Networking;

/// <summary>Exponential backoff with jitter for transient network failures.</summary>
public sealed class RetryPolicy
{
    public int MaxAttempts { get; }
    public TimeSpan InitialDelay { get; }
    public TimeSpan MaxDelay { get; }
    private readonly Random _random = new();

    public RetryPolicy(int maxRetries, TimeSpan? initialDelay = null, TimeSpan? maxDelay = null)
    {
        MaxAttempts = Math.Max(1, maxRetries + 1);
        InitialDelay = initialDelay ?? TimeSpan.FromSeconds(1);
        MaxDelay = maxDelay ?? TimeSpan.FromSeconds(20);
    }

    public static bool IsTransient(Exception ex) => ex switch
    {
        HttpRequestException => true,
        TaskCanceledException => true,
        IOException => true,
        System.Net.Sockets.SocketException => true,
        _ => false
    };

    public async Task<T> ExecuteAsync<T>(Func<int, CancellationToken, Task<T>> action, Action<int, Exception, TimeSpan>? onRetry, CancellationToken ct)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await action(attempt, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsTransient(ex) && attempt < MaxAttempts)
            {
                last = ex;
                var exponential = InitialDelay.TotalMilliseconds * Math.Pow(2, attempt - 1);
                var jitter = _random.NextDouble() * 250;
                var delay = TimeSpan.FromMilliseconds(Math.Min(exponential + jitter, MaxDelay.TotalMilliseconds));
                onRetry?.Invoke(attempt, ex, delay);
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
        throw last ?? new InvalidOperationException("Retry loop exited unexpectedly.");
    }
}
