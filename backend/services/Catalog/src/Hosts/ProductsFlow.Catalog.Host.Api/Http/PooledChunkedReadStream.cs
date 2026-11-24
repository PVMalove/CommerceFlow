using System.Buffers;

namespace ProductsFlow.Catalog.Api.Http;

/// <summary>
/// Сегментированный поток чтения на базе <see cref="ArrayPool{T}.Shared"/> (сегменты по 32 КБ &lt; порога LOH 85 КБ)
/// с жёстким лимитом размера и нулевым использованием диска (<c>/tmp</c>).
/// Используется при чтении части <c>multipart/form-data</c> через <see cref="Microsoft.AspNetCore.WebUtilities.MultipartReader"/>,
/// чтобы знать точный <c>Content-Length</c> для S3/MinIO при <c>readOnlyRootFilesystem: true</c> в Kubernetes без аллокаций в LOH.
/// </summary>
internal sealed class PooledChunkedReadStream : Stream
{
    private const int ChunkSize = 32 * 1024;
    private readonly List<byte[]> chunks;
    private readonly long length;
    private long position;
    private bool disposed;

    private PooledChunkedReadStream(List<byte[]> chunks, long length)
    {
        this.chunks = chunks;
        this.length = length;
    }

    /// <summary>
    /// Считывает входной поток чанками по 32 КБ из <see cref="ArrayPool{T}.Shared"/> с жёстким ограничением <paramref name="maxBytes"/>.
    /// Возвращает <c>(Stream, ExceededLimit)</c>; при превышении лимита все арендованные массивы немедленно возвращаются в пул.
    /// </summary>
    internal static async Task<(PooledChunkedReadStream? Stream, bool ExceededLimit)> ReadBoundedAsync(
        Stream source,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        var chunks = new List<byte[]>();
        long total = 0;

        try
        {
            while (true)
            {
                var buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
                var filled = 0;
                try
                {
                    while (filled < ChunkSize)
                    {
                        var read = await source.ReadAsync(
                            buffer.AsMemory(filled, ChunkSize - filled),
                            cancellationToken);
                        if (read == 0)
                        {
                            break;
                        }

                        filled += read;
                        total += read;
                        if (total > maxBytes)
                        {
                            ArrayPool<byte>.Shared.Return(buffer);
                            ReturnAll(chunks);
                            return (null, true);
                        }
                    }
                }
                catch
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                    throw;
                }

                if (filled == 0)
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                    break;
                }

                chunks.Add(buffer);
                if (filled < ChunkSize)
                {
                    break;
                }
            }

            return (new PooledChunkedReadStream(chunks, total), false);
        }
        catch
        {
            ReturnAll(chunks);
            throw;
        }
    }

    public override bool CanRead => !this.disposed;
    public override bool CanSeek => !this.disposed;
    public override bool CanWrite => false;
    public override long Length => this.length;

    public override long Position
    {
        get => this.position;
        set
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);
            if (value < 0 || value > this.length)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            this.position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        if (buffer.IsEmpty || this.position >= this.length)
        {
            return 0;
        }

        var remaining = (int)Math.Min(buffer.Length, this.length - this.position);
        var copied = 0;
        while (copied < remaining)
        {
            var chunkIndex = (int)(this.position / ChunkSize);
            var chunkOffset = (int)(this.position % ChunkSize);
            var toCopy = Math.Min(remaining - copied, ChunkSize - chunkOffset);

            this.chunks[chunkIndex].AsSpan(chunkOffset, toCopy).CopyTo(buffer.Slice(copied, toCopy));
            this.position += toCopy;
            copied += toCopy;
        }

        return copied;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Read(buffer, offset, count));
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        var next = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => this.position + offset,
            SeekOrigin.End => this.length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };

        Position = next;
        return this.position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (!this.disposed)
        {
            this.disposed = true;
            if (disposing)
            {
                ReturnAll(this.chunks);
            }
        }

        base.Dispose(disposing);
    }

    private static void ReturnAll(List<byte[]> chunks)
    {
        for (var index = 0; index < chunks.Count; index++)
        {
            ArrayPool<byte>.Shared.Return(chunks[index]);
        }

        chunks.Clear();
    }
}
