using System.Text.RegularExpressions;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using ERPEZ.Application.Interfaces;
using ERPEZ.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ERPEZ.Infrastructure.Services;

public partial class AzureBlobStorageService : IFileStorageService
{
    public const string tempContainerName = "temp";
    public const string permanentContainerName = "permanent";

    private readonly BlobServiceClient blobServiceClient;
    private readonly ILogger<AzureBlobStorageService> logger;

    public AzureBlobStorageService(IOptions<AzureBlobStorageOptions> options, ILogger<AzureBlobStorageService> logger)
    {
        var connectionString = options.Value.ConnectionString;
        blobServiceClient = new BlobServiceClient(connectionString);
        this.logger = logger;
    }

    /// <summary>
    /// Sanitizes an uploaded filename to prevent path injection, slashes, control characters,
    /// and excessive length while preserving a safe extension.
    /// </summary>
    public static string SanitizeFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return "file.bin";
        }

        // Strip any directory components regardless of OS separator
        var leaf = fileName.Replace('\\', '/').Split('/').LastOrDefault() ?? "file.bin";
        var ext = Path.GetExtension(leaf);
        var baseName = Path.GetFileNameWithoutExtension(leaf);

        baseName = InvalidFileCharsRegex().Replace(baseName, "_").Trim('.', '_', ' ');
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "file";
        }

        if (baseName.Length > 120)
        {
            baseName = baseName[..120];
        }

        ext = InvalidExtensionCharsRegex().Replace(ext ?? string.Empty, string.Empty);
        if (ext.Length > 16)
        {
            ext = ext[..16];
        }

        return $"{baseName}{ext}";
    }

    /// <summary>
    /// Builds a tenant-isolated blob key for new uploads without renaming legacy blobs.
    /// </summary>
    public static string BuildTenantBlobPath(Guid? tenantId, Guid fileId, string fileName, bool isPublicTemp = false)
    {
        var safeName = SanitizeFileName(fileName);
        if (isPublicTemp)
        {
            return $"public-temp/{fileId:N}/{safeName}";
        }

        var scopePrefix = tenantId.HasValue && tenantId.Value != Guid.Empty
            ? tenantId.Value.ToString("N")
            : "global";

        return $"{scopePrefix}/{fileId:N}/{safeName}";
    }

    public async Task<Guid> UploadTempAsync(Stream stream, string fileName, CancellationToken cancellationToken = default)
    {
        var fileId = Guid.NewGuid();
        var sanitized = SanitizeFileName(fileName);
        var blobName = $"{fileId}_{sanitized}";

        await UploadTempToPathAsync(stream, blobName, contentType: null, cancellationToken);
        return fileId;
    }

    public async Task UploadTempToPathAsync(Stream stream, string blobPath, string? contentType = null, CancellationToken cancellationToken = default)
    {
        var containerClient = blobServiceClient.GetBlobContainerClient(tempContainerName);
        var blobClient = containerClient.GetBlobClient(blobPath);

        var uploadOptions = new BlobUploadOptions
        {
            HttpHeaders = string.IsNullOrWhiteSpace(contentType)
                ? null
                : new BlobHttpHeaders { ContentType = contentType }
        };

        await blobClient.UploadAsync(stream, uploadOptions, cancellationToken);
        logger.LogInformation("Blob uploaded to temp path: {BlobPath}", blobPath);
    }

    public async Task<(string Url, string OriginalFileName)> PromoteFileAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        var tempContainerClient = blobServiceClient.GetBlobContainerClient(tempContainerName);
        var permanentContainerClient = blobServiceClient.GetBlobContainerClient(permanentContainerName);

        var blobs = tempContainerClient.GetBlobsAsync(prefix: fileId.ToString(), cancellationToken: cancellationToken);
        await foreach (var blobItem in blobs.WithCancellation(cancellationToken))
        {
            var blobName = blobItem.Name;
            await PromoteBlobByPathAsync(blobName, blobName, cancellationToken);

            var prefix = $"{fileId}_";
            var originalFileName = blobName.StartsWith(prefix, StringComparison.Ordinal)
                ? blobName[prefix.Length..]
                : blobName;

            return ($"/files/download/{fileId}", originalFileName);
        }

        var permanentBlobs = permanentContainerClient.GetBlobsAsync(prefix: fileId.ToString(), cancellationToken: cancellationToken);
        await foreach (var blobItem in permanentBlobs.WithCancellation(cancellationToken))
        {
            var prefix = $"{fileId}_";
            var originalFileName = blobItem.Name.StartsWith(prefix, StringComparison.Ordinal)
                ? blobItem.Name[prefix.Length..]
                : blobItem.Name;

            return ($"/files/download/{fileId}", originalFileName);
        }

        throw new FileNotFoundException($"Temp blob with ID {fileId} not found.");
    }

    public async Task PromoteBlobByPathAsync(string sourceBlobPath, string targetBlobPath, CancellationToken cancellationToken = default)
    {
        await CopyTempToPermanentAsync(sourceBlobPath, targetBlobPath, cancellationToken);
        await DeleteBlobByPathAsync(tempContainerName, sourceBlobPath, cancellationToken);
        logger.LogInformation("Blob promoted from temp/{SourcePath} to permanent/{TargetPath}", sourceBlobPath, targetBlobPath);
    }

    public async Task CopyTempToPermanentAsync(string sourceBlobPath, string targetBlobPath, CancellationToken cancellationToken = default)
    {
        var tempContainerClient = blobServiceClient.GetBlobContainerClient(tempContainerName);
        var permanentContainerClient = blobServiceClient.GetBlobContainerClient(permanentContainerName);

        var tempBlobClient = tempContainerClient.GetBlobClient(sourceBlobPath);
        var permanentBlobClient = permanentContainerClient.GetBlobClient(targetBlobPath);

        if (!await tempBlobClient.ExistsAsync(cancellationToken))
        {
            if (await permanentBlobClient.ExistsAsync(cancellationToken))
            {
                return;
            }

            throw new FileNotFoundException($"Temp blob '{sourceBlobPath}' not found.");
        }

        var copyOperation = await permanentBlobClient.StartCopyFromUriAsync(tempBlobClient.Uri, cancellationToken: cancellationToken);
        await copyOperation.WaitForCompletionAsync(cancellationToken);
    }

    public async Task DeleteExpiredTempFilesAsync(TimeSpan retentionPeriod, CancellationToken cancellationToken = default)
    {
        var containerClient = blobServiceClient.GetBlobContainerClient(tempContainerName);
        var expirationTime = DateTimeOffset.UtcNow.Subtract(retentionPeriod);

        var blobs = containerClient.GetBlobsAsync(cancellationToken: cancellationToken);
        await foreach (var blobItem in blobs.WithCancellation(cancellationToken))
        {
            if (blobItem.Properties.LastModified < expirationTime)
            {
                var blobClient = containerClient.GetBlobClient(blobItem.Name);
                await blobClient.DeleteIfExistsAsync(cancellationToken: cancellationToken);
                logger.LogInformation("Deleted expired temp blob: {BlobName}", blobItem.Name);
            }
        }
    }

    public Task<bool> MigrateFileAsync(Guid fileId, StorageProviderEnum fromProvider, StorageProviderEnum toProvider, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(false);
    }

    public async Task<(string fileName, Stream stream)?> GetFileAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        var permanentResult = await GetPermanentFileAsync(fileId, cancellationToken);
        if (permanentResult != null) return permanentResult;

        var containerClient = blobServiceClient.GetBlobContainerClient(tempContainerName);
        var blobs = containerClient.GetBlobsAsync(prefix: fileId.ToString(), cancellationToken: cancellationToken);
        await foreach (var blobItem in blobs.WithCancellation(cancellationToken))
        {
            var blobClient = containerClient.GetBlobClient(blobItem.Name);
            var downloadResponse = await blobClient.DownloadAsync(cancellationToken);
            return (blobItem.Name, downloadResponse.Value.Content);
        }

        return null;
    }

    public async Task<(string fileName, Stream stream)?> GetPermanentFileAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        var containerClient = blobServiceClient.GetBlobContainerClient(permanentContainerName);
        var blobs = containerClient.GetBlobsAsync(prefix: fileId.ToString(), cancellationToken: cancellationToken);
        await foreach (var blobItem in blobs.WithCancellation(cancellationToken))
        {
            var blobClient = containerClient.GetBlobClient(blobItem.Name);
            var downloadResponse = await blobClient.DownloadAsync(cancellationToken);
            return (blobItem.Name, downloadResponse.Value.Content);
        }
        return null;
    }

    public async Task<Stream?> GetBlobByPathAsync(string containerName, string blobPath, CancellationToken cancellationToken = default)
    {
        var containerClient = blobServiceClient.GetBlobContainerClient(containerName);
        var blobClient = containerClient.GetBlobClient(blobPath);

        if (!await blobClient.ExistsAsync(cancellationToken))
        {
            return null;
        }

        var response = await blobClient.DownloadStreamingAsync(cancellationToken: cancellationToken);
        return response.Value.Content;
    }

    public async Task UploadPermanentAsync(string fileName, Stream stream, CancellationToken cancellationToken = default)
    {
        var containerClient = blobServiceClient.GetBlobContainerClient(permanentContainerName);
        var blobClient = containerClient.GetBlobClient(fileName);
        await blobClient.UploadAsync(stream, overwrite: true, cancellationToken);
    }

    /// <summary>
    /// WP-0.3: Raw SAS URL generation is retired for all private files.
    /// Always returns the authenticated backend streaming proxy path so every download is authorized at request time.
    /// </summary>
    public Task<string> GetDownloadUrlAsync(Guid fileId, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
    {
        logger.LogWarning(
            "Direct SAS URL generation is retired (WP-0.3); returning authenticated backend proxy path for FileId={FileId}.",
            fileId);
        return Task.FromResult($"/files/download/{fileId}");
    }

    public async Task DeletePermanentAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        var containerClient = blobServiceClient.GetBlobContainerClient(permanentContainerName);
        var blobs = containerClient.GetBlobsAsync(prefix: fileId.ToString(), cancellationToken: cancellationToken);
        await foreach (var blobItem in blobs.WithCancellation(cancellationToken))
        {
            var blobClient = containerClient.GetBlobClient(blobItem.Name);
            await blobClient.DeleteIfExistsAsync(cancellationToken: cancellationToken);
        }
    }

    public async Task DeleteTempFileAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        var containerClient = blobServiceClient.GetBlobContainerClient(tempContainerName);
        var blobs = containerClient.GetBlobsAsync(prefix: fileId.ToString(), cancellationToken: cancellationToken);
        await foreach (var blobItem in blobs.WithCancellation(cancellationToken))
        {
            var blobClient = containerClient.GetBlobClient(blobItem.Name);
            await blobClient.DeleteIfExistsAsync(cancellationToken: cancellationToken);
            logger.LogInformation("Deleted temp blob: {BlobName}", blobItem.Name);
        }
    }

    public async Task DeleteBlobByPathAsync(string containerName, string blobPath, CancellationToken cancellationToken = default)
    {
        var containerClient = blobServiceClient.GetBlobContainerClient(containerName);
        var blobClient = containerClient.GetBlobClient(blobPath);
        await blobClient.DeleteIfExistsAsync(cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Read-only diagnostic check confirming both temp and permanent containers remain private (PublicAccessType.None).
    /// </summary>
    public async Task<bool> VerifyContainersPrivateAsync(CancellationToken cancellationToken = default)
    {
        foreach (var name in new[] { tempContainerName, permanentContainerName })
        {
            var containerClient = blobServiceClient.GetBlobContainerClient(name);
            if (!await containerClient.ExistsAsync(cancellationToken))
            {
                continue;
            }

            var props = await containerClient.GetPropertiesAsync(cancellationToken: cancellationToken);
            var access = props.Value.PublicAccess ?? PublicAccessType.None;
            if (access != PublicAccessType.None)
            {
                logger.LogError(
                    "Storage privacy violation: container '{ContainerName}' has PublicAccess={PublicAccess} instead of None.",
                    name,
                    access);
                return false;
            }
        }

        return true;
    }

    [GeneratedRegex(@"[^a-zA-Z0-9._\-\s()]+", RegexOptions.Compiled)]
    private static partial Regex InvalidFileCharsRegex();

    [GeneratedRegex(@"[^a-zA-Z0-9.]+", RegexOptions.Compiled)]
    private static partial Regex InvalidExtensionCharsRegex();
}
