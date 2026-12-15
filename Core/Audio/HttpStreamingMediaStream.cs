using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using PersikMusic.Core.Networking;

namespace PersikMusic.Core.Audio
{
    /// <summary>
    /// Seekable HTTP-поток для стриминга аудио без записи на диск.
    /// Блочная буферизация (sliding window) + HTTP Range, упреждающая загрузка нескольких блоков,
    /// общий реестр загрузок (Read и prefetch не качают один блок дважды), сетевые операции
    /// выполняются ВНЕ блокировки. Ошибки сети не маскируются под «конец файла».
    /// Совместим с NAudio StreamMediaFoundationReader.
    /// </summary>
    public sealed class HttpStreamingMediaStream : Stream
    {
        public const int DefaultChunkSize = 512 * 1024; // 512 КБ на блок
        private const int MinChunkSize = 64 * 1024;
        private const int MaxChunksInRam = 8;           // 4 MiB including read-ahead
        private const int PrefetchAhead = 4;            // блоков вперёд (≈2 МБ) — хватает на Hi-Res FLAC 24/192
        private const int MaxAttempts = 3;
        private const int MaxUnseekableBytes = 32 * 1024 * 1024;

        private readonly Func<CancellationToken, Task<string>> _urlProvider;
        private readonly HttpClient _httpClient;
        private readonly bool _disposeHttpClient;
        private readonly int _chunkSize;
        private const int StartupBytes = 128 * 1024;
        private int FirstSize => Math.Min(StartupBytes, _chunkSize);
        private EntityTagHeaderValue? _validator;
        private long ChunkAt(long pos) => pos < FirstSize ? 0 : 1 + (pos - FirstSize) / _chunkSize;
        private long ChunkStart(long index) => index == 0 ? 0 : FirstSize + (index - 1) * _chunkSize;
        private byte[]? _fullData; // если сервер не поддерживает Range — весь файл в памяти
        private readonly object _lock = new();
        private readonly CancellationTokenSource _cts = new();

        private readonly Dictionary<long, byte[]> _chunkCache = new();
        private readonly LinkedList<long> _lruChunks = new();
        private readonly Dictionary<long, Task<byte[]>> _inflight = new();

        internal (int Cached, int Pending) BufferUsage
        {
            get { lock (_lock) return (_chunkCache.Count, _inflight.Count); }
        }
        private readonly long _length;
        private long _position;
        private long _seekVersion;
        private readonly object _readGate = new();
        private volatile bool _disposed;

        public AudioFormatInfo FormatInfo { get; }
        public override bool CanRead => !_disposed;
        public override bool CanSeek => !_disposed;
        public override bool CanWrite => false;
        public override long Length => _length;

        public override long Position
        {
            get
            {
                lock (_lock)
                {
                    ThrowIfDisposed();
                    return _position;
                }
            }
            set
            {
                lock (_lock)
                {
                    ThrowIfDisposed();
                    if (value < 0 || value > _length)
                        throw new ArgumentOutOfRangeException(nameof(value), "Position out of range.");
                    _position = value;
                    _seekVersion++;
                }
            }
        }

        private HttpStreamingMediaStream(
            Func<CancellationToken, Task<string>> urlProvider,
            HttpClient httpClient,
            bool disposeHttpClient,
            long length,
            byte[]? initialChunk,
            byte[]? fullData,
            AudioFormatInfo formatInfo,
            int chunkSize)
        {
            _urlProvider = urlProvider ?? throw new ArgumentNullException(nameof(urlProvider));
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _disposeHttpClient = disposeHttpClient;
            _chunkSize = chunkSize;
            _fullData = fullData;
            _length = fullData?.Length ?? length;
            FormatInfo = formatInfo;

            if (fullData == null && initialChunk is { Length: > 0 })
            {
                _chunkCache[0] = initialChunk;
                _lruChunks.AddLast(0L);
            }
        }

        public static Task<HttpStreamingMediaStream> CreateAsync(
            Func<string> urlProvider,
            HttpClient? httpClient = null,
            int chunkSize = DefaultChunkSize,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(urlProvider);
            return CreateAsync(_ => Task.FromResult(urlProvider()), httpClient, chunkSize, cancellationToken);
        }

        private static HttpRequestMessage CreateRangeRequest(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
                throw new UnauthorizedAccessException("Недопустимый адрес аудиопотока.");
            var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            return request;
        }

        public static async Task<HttpStreamingMediaStream> CreateAsync(
            Func<CancellationToken, Task<string>> urlProvider,
            HttpClient? httpClient = null,
            int chunkSize = DefaultChunkSize,
            CancellationToken cancellationToken = default)
        {
            if (urlProvider == null) throw new ArgumentNullException(nameof(urlProvider));
            chunkSize = Math.Clamp(chunkSize, MinChunkSize, DefaultChunkSize);

            bool disposeClient = false;
            if (httpClient == null)
            {
                httpClient = SecureHttpClientFactory.CreateForStreaming();
                disposeClient = true;
            }

            try
            {
                string url = await urlProvider(cancellationToken).ConfigureAwait(false);
                using var req = CreateRangeRequest(url);
                int firstSize = Math.Min(StartupBytes, chunkSize);
                req.Headers.Range = new RangeHeaderValue(0, firstSize - 1);
                using var resp = await httpClient.SendAsync(
                    req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();

                if (resp.Content.Headers.ContentEncoding.Any(e => !e.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Unexpected audio content encoding.");
                byte[] data;
                if (resp.StatusCode == HttpStatusCode.PartialContent)
                {
                    var range = resp.Content.Headers.ContentRange;
                    if (range == null || !range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) ||
                        range.Length is not long total || total <= 0 || range.From != 0 ||
                        range.To != Math.Min(total, firstSize) - 1)
                        throw new IOException("Server returned an invalid initial audio range.");

                    int expected = (int)Math.Min(total, firstSize);
                    data = await ReadLimitedAsync(resp.Content, expected, cancellationToken).ConfigureAwait(false);
                    if (data.Length != expected) throw new IOException("Incomplete initial audio range.");
                    var format = AudioFormatDetector.DetectFromBytes(data.AsSpan(0, Math.Min(data.Length, 1 << 20)));
                    return new HttpStreamingMediaStream(
                        urlProvider, httpClient, disposeClient, total, data, null, format, chunkSize)
                    {
                        _validator = resp.Headers.ETag is { IsWeak: false, Tag: not "*" } tag ? tag : null
                    };
                }

                if (resp.StatusCode != HttpStatusCode.OK) throw new IOException("Unexpected audio response.");
                data = await ReadLimitedAsync(resp.Content, MaxUnseekableBytes, cancellationToken).ConfigureAwait(false);
                if (data.Length == 0)
                    throw new IOException("Server returned no audio.");

                // A server without Range support can still return a small file in memory.
                var fullFormat = AudioFormatDetector.DetectFromBytes(data.AsSpan(0, Math.Min(data.Length, 1 << 20)));
                return new HttpStreamingMediaStream(
                    urlProvider, httpClient, disposeClient, data.Length, null, data, fullFormat, chunkSize);
            }
            catch
            {
                if (disposeClient)
                    httpClient.Dispose();
                throw;
            }
        }

        public static HttpStreamingMediaStream Create(
            string url,
            HttpClient? httpClient = null,
            int chunkSize = DefaultChunkSize)
        {
            // Task.Run — защита от дедлока на UI-потоке с SynchronizationContext.
            return Task.Run(() => CreateAsync(() => url, httpClient, chunkSize)).GetAwaiter().GetResult();
        }

        // ───────────────────────── Чтение ─────────────────────────

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadCore(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer) => ReadCore(buffer);

        private int ReadCore(Span<byte> dest)
        {
            // Serialize readers, leaving Seek and Dispose free to interrupt a network wait.
            lock (_readGate) return ReadSequential(dest);
        }

        private int ReadSequential(Span<byte> dest)
        {
            int total = 0;
            long lastPos = 0;
            long version;
            lock (_lock) version = _seekVersion;

            while (!dest.IsEmpty)
            {
                long pos;
                lock (_lock)
                {
                    ThrowIfDisposed();
                    if (_seekVersion != version)
                    {
                        if (total != 0) return total;
                        version = _seekVersion;
                    }
                    pos = _position;
                }

                if (pos >= _length)
                    break;

                int n;
                if (_fullData is { } fullData)
                {
                    n = (int)Math.Min(dest.Length, _length - pos);
                    fullData.AsSpan((int)pos, n).CopyTo(dest);
                }
                else
                {
                    long idx = ChunkAt(pos);
                    int off = (int)(pos - ChunkStart(idx));

                    byte[] chunk;
                    try
                    {
                        chunk = GetChunk(idx);
                    }
                    catch (OperationCanceledException) when (_disposed)
                    {
                        throw new ObjectDisposedException(nameof(HttpStreamingMediaStream));
                    }

                    if (off >= chunk.Length)
                        throw new IOException($"Chunk {idx} is shorter than expected.");

                    n = Math.Min(dest.Length, chunk.Length - off);
                    chunk.AsSpan(off, n).CopyTo(dest);
                }

                dest = dest[n..];
                total += n;
                lastPos = pos + n;

                lock (_lock)
                {
                    ThrowIfDisposed();
                    // A late HTTP response must not undo the decoder's more recent seek.
                    if (version != _seekVersion) return total;
                    _position = lastPos;
                }
            }

            if (total > 0 && _fullData == null)
                SchedulePrefetch(ChunkAt(lastPos - 1));

            return total;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            lock (_lock)
            {
                ThrowIfDisposed();

                long target = origin switch
                {
                    SeekOrigin.Begin => offset,
                    SeekOrigin.Current => _position + offset,
                    SeekOrigin.End => _length + offset,
                    _ => throw new ArgumentOutOfRangeException(nameof(origin))
                };

                _seekVersion++;
                _position = Math.Clamp(target, 0, _length);
                return _position;
            }
        }

        // ───────────────────────── Загрузка блоков ─────────────────────────

        /// <summary>Возвращает блок из кэша, присоединяется к уже идущей загрузке или запускает новую.</summary>
        private byte[] GetChunk(long idx)
        {
            Task<byte[]> pending;
            lock (_lock)
            {
                ThrowIfDisposed();

                if (_chunkCache.TryGetValue(idx, out var cached))
                {
                    TouchLru(idx);
                    return cached;
                }

                pending = _inflight.TryGetValue(idx, out var running) ? running : StartDownloadLocked(idx);
            }

            // Downloads take _lock to publish their result. Never wait under it.
            return pending.GetAwaiter().GetResult();
        }

        // Keep captured state off the cache-hit path.
        private Task<byte[]> StartDownloadLocked(long idx)
        {
            var token = _cts.Token;
            var task = Task.Run(() => DownloadChunkAsync(idx, token));
            _inflight[idx] = task;
            _ = task.ContinueWith(static failed => { _ = failed.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }

        private async Task<byte[]> DownloadChunkAsync(long idx, CancellationToken ct)
        {
            long start = ChunkStart(idx);
            int expected = (int)Math.Min(idx == 0 ? FirstSize : _chunkSize, _length - start);
            long end = start + expected - 1;

            try
            {
                Exception? last = null;

                for (int attempt = 0; attempt < MaxAttempts; attempt++)
                {
                    ct.ThrowIfCancellationRequested();

                    try
                    {
                        // URL запрашивается заново на каждой попытке (presigned-ссылки могут протухнуть).
                        string url = await _urlProvider(ct).ConfigureAwait(false);
                        using var req = CreateRangeRequest(url);
                        req.Headers.Range = new RangeHeaderValue(start, end);
                        if (_validator != null) req.Headers.IfMatch.Add(_validator);

                        using var resp = await _httpClient.SendAsync(
                            req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                        if (resp.StatusCode == HttpStatusCode.PreconditionFailed ||
                            (_validator != null && resp.Headers.ETag is { } actual && !_validator.Equals(actual)))
                            throw new InvalidDataException("Audio object changed during playback.");
                        resp.EnsureSuccessStatusCode();
                        if (resp.Content.Headers.ContentEncoding.Any(e => !e.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidDataException("Unexpected audio content encoding.");

                        if (resp.StatusCode != HttpStatusCode.PartialContent)
                            throw new IOException("Server ignored the Range request.");

                        var range = resp.Content.Headers.ContentRange;
                        if (range == null || !range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) ||
                            range.From != start || range.To != end || range.Length != _length)
                            throw new IOException("Server returned an unexpected content range.");
                        byte[] data = await ReadLimitedAsync(resp.Content, expected, ct).ConfigureAwait(false);
                        if (data.Length != expected)
                            throw new IOException($"Short chunk {idx}: got {data.Length}, expected {expected}.");

                        lock (_lock)
                        {
                            if (!_disposed)
                            {
                                _chunkCache[idx] = data;
                                TouchLru(idx);
                                EvictExcessChunks();
                            }
                        }

                        return data;
                    }
                    catch (OperationCanceledException ex) when (ct.IsCancellationRequested || ex.InnerException is not TimeoutException)
                    {
                        throw;
                    }
                    catch (InvalidDataException) { throw; }
                    catch (UnauthorizedAccessException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        last = ex;
                        if (attempt < MaxAttempts - 1)
                            await Task.Delay(200 * (1 << attempt), ct).ConfigureAwait(false);
                    }
                }

                // Раньше здесь возвращался пустой массив => плеер видел «конец файла» и обрывал трек.
                throw new IOException($"Failed to download chunk {idx} after {MaxAttempts} attempts.", last);
            }
            finally
            {
                lock (_lock)
                {
                    _inflight.Remove(idx);
                }
            }
        }

        private static async Task<byte[]> ReadLimitedAsync(HttpContent content, int maximumBytes, CancellationToken token)
        {
            long? contentLength = content.Headers.ContentLength;
            if (contentLength > maximumBytes)
                throw new IOException("Audio response exceeds the buffering limit.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                return await ReadLimitedBodyAsync(content, maximumBytes, contentLength, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!token.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                throw new TimeoutException("Timed out reading the audio response.", ex);
            }
        }

        private static async Task<byte[]> ReadLimitedBodyAsync(HttpContent content, int maximumBytes, long? contentLength, CancellationToken token)
        {
            await using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
            if (contentLength is >= 0)
            {
                var result = GC.AllocateUninitializedArray<byte>((int)contentLength.Value);
                await stream.ReadExactlyAsync(result, token).ConfigureAwait(false);
                return result;
            }

            byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                using var buffer = new MemoryStream();
                while (true)
                {
                    int count = await stream.ReadAsync(rented.AsMemory(), token).ConfigureAwait(false);
                    if (count == 0)
                        return buffer.ToArray();
                    if (buffer.Length + count > maximumBytes)
                        throw new IOException("Audio response exceeds the buffering limit.");
                    buffer.Write(rented, 0, count);
                }
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(rented);
            }
        }

        internal void CancelPendingReads()
        {
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        private void SchedulePrefetch(long currentChunk)
        {
            if (_disposed) return;

            long lastChunk = ChunkAt(_length - 1);
            long to = Math.Min(currentChunk + (currentChunk == 0 && FirstSize < _chunkSize ? 1 : PrefetchAhead), lastChunk);

            lock (_lock)
            {
                if (_disposed || _cts.IsCancellationRequested) return;
                // Leave foreground reads independent of slow speculative downloads after a seek.
                for (long i = currentChunk + 1; i <= to && _inflight.Count < PrefetchAhead; i++)
                    if (!_chunkCache.ContainsKey(i) && !_inflight.ContainsKey(i))
                        _ = StartDownloadLocked(i);
            }
        }

        // Вызывать только под _lock.
        private void TouchLru(long chunkIndex)
        {
            if (_lruChunks.Last?.Value == chunkIndex) return;
            var node = _lruChunks.Find(chunkIndex);
            if (node == null) _lruChunks.AddLast(chunkIndex);
            else
            {
                _lruChunks.Remove(node);
                _lruChunks.AddLast(node);
            }
        }

        internal long BufferedBytes
        {
            get
            {
                lock (_lock)
                {
                    if (_fullData != null) return _fullData.LongLength;
                    long size = 0;
                    foreach (var block in _chunkCache.Values) size += block.Length;
                    return size;
                }
            }
        }

        internal void TrimHistory()
        {
            lock (_lock)
            {
                long current = ChunkAt(_position);
                for (var node = _lruChunks.First; node != null;)
                {
                    var next = node.Next;
                    if (node.Value < current || node.Value > current + PrefetchAhead)
                    {
                        _chunkCache.Remove(node.Value);
                        _lruChunks.Remove(node);
                    }
                    node = next;
                }
            }
        }

        private void EvictExcessChunks()
        {
            long current = ChunkAt(_position);

            while (_chunkCache.Count > MaxChunksInRam)
            {
                var node = _lruChunks.First;
                while (node != null && node.Value >= current && node.Value <= current + PrefetchAhead)
                    node = node.Next;

                if (node == null)
                    break;

                _chunkCache.Remove(node.Value);
                _lruChunks.Remove(node);
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(HttpStreamingMediaStream));
        }

        public override void Flush() { }

        public override void SetLength(long value)
            => throw new NotSupportedException("HttpStreamingMediaStream is read-only.");

        public override void Write(byte[] buffer, int offset, int count)
            => throw new NotSupportedException("HttpStreamingMediaStream is read-only.");

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                lock (_lock)
                {
                    if (_disposed) return;
                    _disposed = true;
                }

                if (disposing)
                {
                    try { _cts.Cancel(); } catch { }

                    lock (_lock)
                    {
                        _fullData = null;
                        _chunkCache.Clear();
                        _lruChunks.Clear();
                        _inflight.Clear();
                    }

                    _cts.Dispose();
                    if (_disposeHttpClient)
                        _httpClient.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }
}
