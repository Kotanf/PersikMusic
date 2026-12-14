using System.Buffers;

namespace PersikMusic.Core;

internal static class ArtworkBuffer
{
    internal const int Limit = 8 * 1024 * 1024;

    internal static async Task<MemoryStream?> ReadAsync(Stream source, long? length, CancellationToken token)
    {
        if (length is <= 0 or > Limit) return null;
        if (length is long size)
        {
            // HTTP frames a known-length response. Never decode a partially filled buffer.
            var data = GC.AllocateUninitializedArray<byte>((int)size);
            await source.ReadExactlyAsync(data, token).ConfigureAwait(false);
            return new MemoryStream(data, writable: false);
        }

        var block = ArrayPool<byte>.Shared.Rent(32 * 1024);
        try
        {
            var buffer = new MemoryStream();
            int count;
            while ((count = await source.ReadAsync(block.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + count > Limit) return null;
                buffer.Write(block, 0, count);
            }
            if (buffer.Length == 0) return null;
            buffer.Position = 0;
            return buffer;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(block);
        }
    }
}
