namespace ProductsFlow.Catalog.Storage;

/// <summary>
/// Поток-обёртка без аллокаций в LOH: сначала отдаёт уже прочитанный 12-байтный заголовок (magic bytes),
/// затем прозрачно читает хвост исходного (даже non-seekable) потока и жёстко ограничивает максимальное число байт,
/// защищая сервис от подмены заголовка <c>Content-Length</c> и OOM.
/// </summary>
public sealed class PrefixedBoundedReadStream : Stream
{
    private readonly byte[] prefix;
    private readonly int prefixLength;
    private readonly Stream inner;
    private readonly long maxBytes;
    private readonly long? declaredLength;
    private int prefixOffset;
    private long totalRead;

    /// <summary>
    /// Создаёт ограниченный поток поверх предварительно считанного префикса и основного потока.
    /// </summary>
    /// <param name="prefix">Буфер с первыми прочитанными байтами заголовка.</param>
    /// <param name="prefixLength">Количество валидных байт в <paramref name="prefix"/>.</param>
    /// <param name="inner">Исходный поток данных (не закрывается при освобождении обёртки).</param>
    /// <param name="maxBytes">Жёсткий верхний предел байт, разрешённых к чтению.</param>
    /// <param name="declaredLength">Опциональная ожидаемая длина потока (для S3 <c>Content-Length</c>).</param>
    public PrefixedBoundedReadStream(
        byte[] prefix,
        int prefixLength,
        Stream inner,
        long maxBytes,
        long? declaredLength = null)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentOutOfRangeException.ThrowIfNegative(prefixLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(prefixLength, prefix.Length);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1);

        this.prefix = prefix;
        this.prefixLength = prefixLength;
        this.inner = inner;
        this.maxBytes = maxBytes;
        this.declaredLength = declaredLength;
    }

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => this.declaredLength ?? throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => this.totalRead;
        set => throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        return Read(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        if (buffer.Length == 0)
        {
            return 0;
        }

        if (this.prefixOffset < this.prefixLength)
        {
            var remainingPrefix = this.prefixLength - this.prefixOffset;
            var toCopy = Math.Min(remainingPrefix, buffer.Length);
            this.prefix.AsSpan(this.prefixOffset, toCopy).CopyTo(buffer);
            this.prefixOffset += toCopy;
            AdvanceAndValidateLimit(toCopy);
            return toCopy;
        }

        var read = this.inner.Read(buffer);
        AdvanceAndValidateLimit(read);
        return read;
    }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 0)
        {
            return 0;
        }

        if (this.prefixOffset < this.prefixLength)
        {
            var remainingPrefix = this.prefixLength - this.prefixOffset;
            var toCopy = Math.Min(remainingPrefix, buffer.Length);
            this.prefix.AsSpan(this.prefixOffset, toCopy).CopyTo(buffer.Span);
            this.prefixOffset += toCopy;
            AdvanceAndValidateLimit(toCopy);
            return toCopy;
        }

        var read = await this.inner.ReadAsync(buffer, cancellationToken);
        AdvanceAndValidateLimit(read);
        return read;
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc />
    public override void Flush()
    {
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private void AdvanceAndValidateLimit(int bytesRead)
    {
        if (bytesRead <= 0)
        {
            return;
        }

        this.totalRead += bytesRead;
        if (this.totalRead > this.maxBytes)
        {
            throw new InvalidDataException($"Image stream exceeded maximum allowed size of {this.maxBytes} bytes.");
        }
    }
}
