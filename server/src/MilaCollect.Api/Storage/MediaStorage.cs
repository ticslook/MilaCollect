using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace MilaCollect.Api.Storage;

/// <summary>Backblaze B2 pela API compatível com S3. Chaves por variável de ambiente (B2__KeyId, B2__ApplicationKey).</summary>
public class B2Options
{
    public const string Section = "B2";
    public string ServiceUrl { get; set; } = "https://s3.us-east-005.backblazeb2.com";
    public string Region { get; set; } = "us-east-005";
    public string Bucket { get; set; } = "milacollect";
    public string? KeyId { get; set; }
    public string? ApplicationKey { get; set; }
    /// <summary>Validade dos links pré-assinados.</summary>
    public int PresignMinutes { get; set; } = 15;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(KeyId) && !string.IsNullOrWhiteSpace(ApplicationKey);
}

/// <summary>
/// Armazenamento de fotos e áudios. O app e o navegador enviam a mídia direto para o bucket com uma URL
/// pré-assinada (PUT), sem passar pelo servidor; o download também usa URL pré-assinada (GET).
/// </summary>
public interface IMediaStorage
{
    bool IsConfigured { get; }
    string GetUploadUrl(string objectKey, string contentType, TimeSpan? validFor = null);
    string GetDownloadUrl(string objectKey, string? downloadFileName = null, TimeSpan? validFor = null);
    Task<bool> ExistsAsync(string objectKey, CancellationToken ct = default);
    /// <summary>Tamanho do arquivo no bucket, ou null se não existe.</summary>
    Task<long?> GetSizeAsync(string objectKey, CancellationToken ct = default);
    Task DeleteAsync(IEnumerable<string> objectKeys, CancellationToken ct = default);
    /// <summary>Envio pelo servidor (respostas do link: o navegador manda ao site, que repassa ao bucket).</summary>
    Task UploadAsync(string objectKey, Stream content, string contentType, CancellationToken ct = default);

    /// <summary>Chave padrão: forms/{formId}/responses/{responseUid}/{arquivo}.</summary>
    static string KeyFor(Guid formId, Guid responseUid, string fileName) =>
        $"forms/{formId:N}/responses/{responseUid:N}/{SafeFileName(fileName)}";

    static string SafeFileName(string name)
    {
        var file = Path.GetFileName(name ?? "");
        var clean = new string(file.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-').ToArray());
        return string.IsNullOrEmpty(clean) || clean.StartsWith('.') ? "arquivo" + clean : clean;
    }
}

public sealed class B2MediaStorage : IMediaStorage, IDisposable
{
    private readonly B2Options _opt;
    private readonly Lazy<AmazonS3Client> _client;

    public B2MediaStorage(IOptions<B2Options> options)
    {
        _opt = options.Value;
        _client = new Lazy<AmazonS3Client>(() =>
        {
            if (!_opt.IsConfigured)
                throw new InvalidOperationException("Armazenamento de mídia não configurado (defina B2__KeyId e B2__ApplicationKey).");
            return new AmazonS3Client(new BasicAWSCredentials(_opt.KeyId, _opt.ApplicationKey), new AmazonS3Config
            {
                ServiceURL = _opt.ServiceUrl,
                AuthenticationRegion = _opt.Region,
                ForcePathStyle = true,
                // B2 não aceita os checksums CRC novos que o SDK v4 manda por padrão.
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            });
        });
    }

    public bool IsConfigured => _opt.IsConfigured;

    private DateTime Expiry(TimeSpan? validFor) => DateTime.UtcNow.Add(validFor ?? TimeSpan.FromMinutes(_opt.PresignMinutes));

    public string GetUploadUrl(string objectKey, string contentType, TimeSpan? validFor = null) =>
        _client.Value.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _opt.Bucket,
            Key = objectKey,
            Verb = HttpVerb.PUT,
            ContentType = contentType,
            Expires = Expiry(validFor),
            Protocol = Protocol.HTTPS
        });

    public string GetDownloadUrl(string objectKey, string? downloadFileName = null, TimeSpan? validFor = null)
    {
        var request = new GetPreSignedUrlRequest
        {
            BucketName = _opt.Bucket,
            Key = objectKey,
            Verb = HttpVerb.GET,
            Expires = Expiry(validFor),
            Protocol = Protocol.HTTPS
        };
        if (!string.IsNullOrEmpty(downloadFileName))
            request.ResponseHeaderOverrides.ContentDisposition = $"attachment; filename=\"{IMediaStorage.SafeFileName(downloadFileName)}\"";
        return _client.Value.GetPreSignedURL(request);
    }

    public async Task<bool> ExistsAsync(string objectKey, CancellationToken ct = default)
    {
        try
        {
            await _client.Value.GetObjectMetadataAsync(_opt.Bucket, objectKey, ct);
            return true;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public async Task<long?> GetSizeAsync(string objectKey, CancellationToken ct = default)
    {
        try
        {
            var meta = await _client.Value.GetObjectMetadataAsync(_opt.Bucket, objectKey, ct);
            return meta.ContentLength;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task DeleteAsync(IEnumerable<string> objectKeys, CancellationToken ct = default)
    {
        // No B2, apagar sem versionId só "esconde" o arquivo. Para apagar de verdade (LGPD),
        // remove cada versão guardada da chave.
        foreach (var key in objectKeys.Distinct())
        {
            var versions = await _client.Value.ListVersionsAsync(new ListVersionsRequest
            {
                BucketName = _opt.Bucket,
                Prefix = key
            }, ct);
            var exact = versions.Versions?.Where(v => v.Key == key).ToList() ?? new();
            if (exact.Count == 0)
            {
                await _client.Value.DeleteObjectAsync(_opt.Bucket, key, ct);
                continue;
            }
            foreach (var v in exact)
                await _client.Value.DeleteObjectAsync(new DeleteObjectRequest { BucketName = _opt.Bucket, Key = key, VersionId = v.VersionId }, ct);
        }
    }

    public async Task UploadAsync(string objectKey, Stream content, string contentType, CancellationToken ct = default)
    {
        await _client.Value.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _opt.Bucket,
            Key = objectKey,
            InputStream = content,
            ContentType = contentType,
            AutoCloseStream = false,
            UseChunkEncoding = false   // o B2 não aceita o envio em blocos assinados do SDK
        }, ct);
    }

    public void Dispose()
    {
        if (_client.IsValueCreated) _client.Value.Dispose();
    }
}
