using MassTransit;
using ProductsFlow.Support.Infrastructure.Audio;

namespace ProductsFlow.Support.Infrastructure.Privacy;

internal sealed class DeleteSupportAudioConsumer : IConsumer<DeleteSupportAudio>
{
    public const string QueueName = "productsflow-support-delete-audio";

    private readonly SupportAudioStore audio;

    public DeleteSupportAudioConsumer(SupportAudioStore audio)
    {
        this.audio = audio;
    }

    public Task Consume(ConsumeContext<DeleteSupportAudio> context)
    {
        return this.audio.DeleteAsync(context.Message.Key, context.CancellationToken);
    }
}
