using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace PersikMusic.Core.Threading
{
    /// <summary>
    /// Retry-политика для сетевых операций: экспоненциальный backoff,
    /// джиттер, уважает CancellationToken, не ретраит критические ошибки
    /// (OutOfMemory, StackOverflow ловить нельзя, но и не ловим — только Exception).
    /// </summary>
    public static class RetryPolicy
    {
        public static async System.Threading.Tasks.Task<T> ExecuteAsync<T>(
            Func<CancellationToken, System.Threading.Tasks.Task<T>> operation,
            int maxAttempts = 3,
            TimeSpan? initialDelay = null,
            Func<Exception, bool>? shouldRetry = null,
            CancellationToken cancellationToken = default)
        {
            if (operation == null)
                throw new ArgumentNullException(nameof(operation));
            if (maxAttempts < 1)
                throw new ArgumentOutOfRangeException(nameof(maxAttempts));

            var delay = initialDelay ?? TimeSpan.FromMilliseconds(300);
            var random = new Random();

            for (int attempt = 1; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    return await operation(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    bool retryable = shouldRetry?.Invoke(ex) ?? IsTransient(ex);
                    if (!retryable || attempt >= maxAttempts)
                        throw;

                    Diagnostics.ErrorHandler.Report(
                        $"Попытка {attempt}/{maxAttempts} не удалась: {ex.GetType().Name}: {ex.Message}. Retry через {delay.TotalMilliseconds:F0} мс.",
                        "RetryPolicy");

                    // Экспоненциальный backoff с джиттером ±30%
                    var jitter = 1.0 + (random.NextDouble() * 0.6 - 0.3);
                    var wait = TimeSpan.FromMilliseconds(delay.TotalMilliseconds * jitter);
                    await System.Threading.Tasks.Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                    delay = TimeSpan.FromMilliseconds(delay.TotalMilliseconds * 2);
                }
            }
        }

        public static System.Threading.Tasks.Task ExecuteAsync(
            Func<CancellationToken, System.Threading.Tasks.Task> operation,
            int maxAttempts = 3,
            TimeSpan? initialDelay = null,
            Func<Exception, bool>? shouldRetry = null,
            CancellationToken cancellationToken = default)
        {
            return ExecuteAsync(
                async ct =>
                {
                    await operation(ct).ConfigureAwait(false);
                    return true;
                },
                maxAttempts,
                initialDelay,
                shouldRetry,
                cancellationToken);
        }

        /// <summary>
        /// Эвристика транзиентных ошибок: сетевые, таймауты, 5xx.
        /// 4xx (кроме 429) — не транзиентны, ретраить бессмысленно.
        /// </summary>
        public static bool IsTransient(Exception ex)
        {
            if (ex is TimeoutException)
                return true;

            if (ex is OperationCanceledException)
                return false;

            if (ex is System.Net.Http.HttpRequestException httpEx)
            {
                // 408, 429, 5xx
                var statusCode = (int?)httpEx.StatusCode;
                if (statusCode == null)
                    return true; // DNS/socket — транзиентно
                return statusCode == 408 || statusCode == 429 || statusCode >= 500;
            }

            if (ex is System.Net.Sockets.SocketException)
                return true;

            if (ex is System.IO.IOException)
                return true;

            // AWS SDK транзиентные ошибки
            var typeName = ex.GetType().Name;
            if (typeName.Contains("AmazonServiceException") ||
                typeName.Contains("AmazonClientException"))
            {
                return true;
            }

            return false;
        }
    }
}
