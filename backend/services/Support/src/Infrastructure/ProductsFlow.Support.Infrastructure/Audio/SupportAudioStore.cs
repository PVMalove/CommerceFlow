using Microsoft.Extensions.Configuration;
using System.Net;
using Amazon.S3;
using Amazon.S3.Model;

namespace ProductsFlow.Support.Infrastructure.Audio;

internal sealed class SupportAudioStore
{
    private readonly IAmazonS3 s3;
    private readonly string bucket;

    public SupportAudioStore(IAmazonS3 s3, IConfiguration settings)
    {
        this.s3 = s3;
        this.bucket = settings["Audio:Bucket"] ?? "support-voice";
    }

    public async Task PrepareAsync(CancellationToken cancellationToken)
    {
        try
        {
            await this.s3.PutBucketAsync(new PutBucketRequest { BucketName = this.bucket }, cancellationToken);
        }
        catch (AmazonS3Exception exception) when (exception.ErrorCode == "BucketAlreadyOwnedByYou")
        {
            // Бакет создал предыдущий запуск настройки.
        }

        List<LifecycleRule> rules;
        try
        {
            var existing = await this.s3.GetLifecycleConfigurationAsync(this.bucket, cancellationToken);
            rules = existing.Configuration?.Rules ?? [];
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound
                                                  && exception.ErrorCode == "NoSuchLifecycleConfiguration")
        {
            rules = [];
        }

        const string id = "productsflow-support-voice-retention";
        if (rules.Any(rule => rule.Id == id))
        {
            return;
        }

        rules.Add(new LifecycleRule
        {
            Id = id,
            Status = LifecycleRuleStatus.Enabled,
            Filter = new LifecycleFilter { Prefix = "intakes/" },
            Expiration = new LifecycleRuleExpiration { Days = 1 }
        });
        await this.s3.PutLifecycleConfigurationAsync(new PutLifecycleConfigurationRequest
        {
            BucketName = this.bucket,
            Configuration = new LifecycleConfiguration { Rules = rules }
        }, cancellationToken);
    }

    public async Task PutAsync(string key, Stream audio, CancellationToken cancellationToken)
    {
        await this.s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = this.bucket,
            Key = key,
            InputStream = audio,
            AutoCloseStream = false,
            ContentType = "application/octet-stream"
        }, cancellationToken);
    }

    public Task<GetObjectResponse> GetAsync(string key, CancellationToken cancellationToken)
    {
        return this.s3.GetObjectAsync(this.bucket, key, cancellationToken);
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        return this.s3.DeleteObjectAsync(this.bucket, key, cancellationToken);
    }
}
