using System.Collections.Concurrent;

namespace TicTacToang.Application.Services;

public sealed class ApplicationActionRateLimiter
{
    private readonly ConcurrentDictionary<string, WindowState> _windows = new();

    public void Require(string action, string subject, int limit, TimeSpan window)
    {
        var key = $"{action}:{subject}";
        var now = DateTimeOffset.UtcNow;
        var state = _windows.GetOrAdd(key, _ => new WindowState());
        lock (state.Sync)
        {
            while (state.Requests.Count > 0 && state.Requests.Peek() <= now - window) state.Requests.Dequeue();
            if (state.Requests.Count >= limit)
            {
                var retryAfter = Math.Max(1, (int)Math.Ceiling((state.Requests.Peek().Add(window) - now).TotalSeconds));
                throw new ApplicationActionRateLimitException(action, retryAfter);
            }
            state.Requests.Enqueue(now);
        }
    }

    private sealed class WindowState { public object Sync { get; } = new(); public Queue<DateTimeOffset> Requests { get; } = new(); }
}

public sealed class ApplicationActionRateLimitException(string action, int retryAfterSeconds)
    : InvalidOperationException($"Rate limit reached for {action}. Try again in {retryAfterSeconds} second(s).")
{
    public int RetryAfterSeconds { get; } = retryAfterSeconds;
}
