namespace ProductsFlow.Support.Application.Intakes;

/// <summary>
/// Ограничивает размер аудиофайла до передачи на хранение и распознавание.
/// </summary>
public static class SupportAudioUpload
{
    /// <summary>
    /// Предельное число байтов одного аудиофайла.
    /// </summary>
    public const int MaxBytes = 8 * 1024 * 1024;

    /// <summary>Буферизует поток до предельного размера, возвращая <c>null</c> при его превышении.</summary>
    public static async Task<MemoryStream?> ReadAsync(Stream input, CancellationToken cancellationToken)
    {
        var result = new MemoryStream();
        try
        {
            var buffer = new byte[64 * 1024];
            while (true)
            {
                var count = await input.ReadAsync(buffer, cancellationToken);
                if (result.Length + count > MaxBytes)
                {
                    await result.DisposeAsync();
                    return null;
                }

                if (count == 0)
                {
                    result.Position = 0;
                    return result;
                }

                result.Write(buffer, 0, count);
            }
        }
        catch
        {
            await result.DisposeAsync();
            throw;
        }
    }
}
