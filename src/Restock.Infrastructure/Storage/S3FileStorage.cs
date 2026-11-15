using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Restock.Application.Abstractions;

namespace Restock.Infrastructure.Storage;

/// <summary>Settings of S3-compatible file storage (configuration section <c>Storage</c>).</summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>S3 endpoint the API talks to, e.g. http://localhost:9000 (RustFS). Empty: uploads disabled.</summary>
    public string? ServiceUrl { get; init; }

    /// <summary>Base URL browsers load files from. Differs from ServiceUrl inside docker compose.</summary>
    public string? PublicBaseUrl { get; init; }

    public string? AccessKey { get; init; }
    public string? SecretKey { get; init; }
    public string Bucket { get; init; } = "restock-media";
    public string Region { get; init; } = "us-east-1";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ServiceUrl) && !string.IsNullOrWhiteSpace(AccessKey) && !string.IsNullOrWhiteSpace(SecretKey);
}

/// <summary>
/// S3-compatible storage (RustFS, MinIO, AWS S3, Cloudflare R2). The bucket is created on first use
/// with a policy that lets anyone READ objects - product images are public by nature - while
/// writing always requires the API's credentials. Keys are unique (UUIDv7), so objects never
/// change and are served with a one-year cache lifetime.
/// </summary>
internal sealed class S3FileStorage : IFileStorage, IDisposable
{
    private readonly StorageOptions _options;
    private readonly AmazonS3Client _s3;
    private readonly ILogger<S3FileStorage> _log;
    private readonly SemaphoreSlim _init = new(1, 1);
    private bool _ready;

    public S3FileStorage(IOptions<StorageOptions> options, ILogger<S3FileStorage> log)
    {
        _options = options.Value;
        _log = log;
        _s3 = new AmazonS3Client(new BasicAWSCredentials(_options.AccessKey, _options.SecretKey), new AmazonS3Config
        {
            ServiceURL = _options.ServiceUrl,
            AuthenticationRegion = _options.Region,
            ForcePathStyle = true,   // RustFS (and most S3-compatible servers) only route path-style URLs
            // SDK v4 sends streaming checksums by default, which S3-compatible servers often reject.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        });
    }

    public bool IsConfigured => true;

    public async Task<string> UploadAsync(string key, Stream content, string contentType, CancellationToken ct = default)
    {
        await EnsureBucketAsync(ct);
        var request = new PutObjectRequest
        {
            BucketName = _options.Bucket,
            Key = key,
            InputStream = content,
            ContentType = contentType,
            AutoCloseStream = false,
            UseChunkEncoding = false,
        };
        request.Headers.CacheControl = "public, max-age=31536000, immutable";
        await _s3.PutObjectAsync(request, ct);
        return PublicUrl(key);
    }

    public async Task DeleteAsync(string key, CancellationToken ct = default) =>
        await _s3.DeleteObjectAsync(_options.Bucket, key, ct);

    public string? KeyFromUrl(string url)
    {
        var prefix = PublicUrl("");
        return url.StartsWith(prefix, StringComparison.Ordinal) && url.Length > prefix.Length ? url[prefix.Length..] : null;
    }

    /// <summary>For the health check: whether the bucket is reachable with the configured credentials.</summary>
    internal async Task PingAsync(CancellationToken ct) => await _s3.ListObjectsV2Async(
        new ListObjectsV2Request { BucketName = _options.Bucket, MaxKeys = 1 }, ct);

    private string PublicUrl(string key) =>
        $"{(_options.PublicBaseUrl ?? _options.ServiceUrl)!.TrimEnd('/')}/{_options.Bucket}/{key}";

    /// <summary>Creates the bucket and its public-read policy the first time storage is used.</summary>
    private async Task EnsureBucketAsync(CancellationToken ct)
    {
        if (_ready) return;
        await _init.WaitAsync(ct);
        try
        {
            if (_ready) return;
            var buckets = await _s3.ListBucketsAsync(ct);
            if (buckets.Buckets?.Any(b => b.BucketName == _options.Bucket) != true)
            {
                await _s3.PutBucketAsync(_options.Bucket, ct);
                _log.LogInformation("Created storage bucket {Bucket}", _options.Bucket);
            }
            await _s3.PutBucketPolicyAsync(_options.Bucket, $$"""
                {
                  "Version": "2012-10-17",
                  "Statement": [{
                    "Effect": "Allow",
                    "Principal": { "AWS": ["*"] },
                    "Action": ["s3:GetObject"],
                    "Resource": ["arn:aws:s3:::{{_options.Bucket}}/*"]
                  }]
                }
                """, ct);
            _ready = true;
        }
        finally
        {
            _init.Release();
        }
    }

    public void Dispose()
    {
        _s3.Dispose();
        _init.Dispose();
    }
}

/// <summary>Registered when no storage is configured: uploads answer with a clear error, nothing crashes.</summary>
internal sealed class UnconfiguredFileStorage : IFileStorage
{
    public bool IsConfigured => false;
    public Task<string> UploadAsync(string key, Stream content, string contentType, CancellationToken ct = default) =>
        throw new InvalidOperationException("File storage is not configured.");
    public Task DeleteAsync(string key, CancellationToken ct = default) => Task.CompletedTask;
    public string? KeyFromUrl(string url) => null;
}

/// <summary>Degraded (not Unhealthy) when storage is unreachable: only uploads are affected.</summary>
internal sealed class StorageHealthCheck(IFileStorage storage) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        if (storage is not S3FileStorage s3) return HealthCheckResult.Healthy("Storage not configured.");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            await s3.PingAsync(timeout.Token);
            return HealthCheckResult.Healthy();
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchBucket")
        {
            return HealthCheckResult.Healthy("Bucket is created on the first upload.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Degraded("File storage unreachable; uploads will fail.", ex);
        }
    }
}
