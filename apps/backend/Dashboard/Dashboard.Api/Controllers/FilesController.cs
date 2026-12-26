using System.Security.Claims;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Options;
using ERPEZ.Application.Services;
using ERPEZ.Infrastructure.Services;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ERPEZ.Api.Controllers;

public sealed record PublicFileUploadResponse(Guid FileId, string UploadToken, DateTime ExpiresAtUtc);

[Route("files")]
[ApiController]
[Authorize]
public class FilesController(
    IFileStorageService fileStorageService,
    IFileRegistryService fileRegistryService,
    IFileAccessPolicyService fileAccessPolicyService,
    ITenantContextService tenantContextService,
    IOptions<FileRegistryOptions> fileRegistryOptions,
    IStoragePrivacyGuard? storagePrivacyGuard = null,
    IPublicUploadRateLimiter? publicUploadRateLimiter = null) : ControllerBase
{
    /// <summary>
    /// Authenticated upload endpoint for internal application attachments.
    /// Enforces container privacy, streaming magic-byte/MIME/extension content validation,
    /// and binds server-derived TenantId and uploader subject (sub) in StoredFileMetadata.
    /// </summary>
    [HttpPost("upload")]
    [ProducesResponseType(typeof(ApiResponse<Guid>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Upload(IFormFile file, CancellationToken cancellationToken = default)
    {
        if (!fileRegistryOptions.Value.EnforceRegistry)
            return RegistryNotActivatedResult();

        if (!await EnsureStoragePrivacyAsync(cancellationToken))
            return StoragePrivacyFailureResult();

        var activeTenantId = tenantContextService.TenantId;
        var actorSub = ResolveActorSub();
        if (!activeTenantId.HasValue || activeTenantId.Value == Guid.Empty || string.IsNullOrWhiteSpace(actorSub))
            return StatusCode(StatusCodes.Status403Forbidden, ApiResponse<Guid>.Fail("Valid tenant and user context are required to upload files."));

        if (file == null || file.Length == 0)
            return BadRequest(ApiResponse<Guid>.Fail("No file provided."));

        using var stream = file.OpenReadStream();
        var (valid, validationError) = await FileContentValidator.ValidateAsync(
            stream, file.FileName, file.ContentType, file.Length, cancellationToken);
        if (!valid)
            return BadRequest(ApiResponse<Guid>.Fail(validationError ?? "Invalid file content."));

        var contentType = GetContentType(file.FileName);
        var metadata = await fileRegistryService.UploadAuthenticatedTempAsync(
            stream,
            file.FileName,
            contentType,
            file.Length,
            activeTenantId.Value,
            actorSub,
            cancellationToken);

        return Ok(ApiResponse<Guid>.Success(metadata.Id, "File uploaded successfully."));
    }

    /// <summary>
    /// Delete a temporary uploaded file. Enforces strict tenant and original-uploader ownership.
    /// </summary>
    [HttpDelete("temp/{fileId:guid}")]
    [HttpDelete("{fileId:guid}")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> DeleteTempFile(Guid fileId, CancellationToken cancellationToken = default)
    {
        if (!fileRegistryOptions.Value.EnforceRegistry)
            return RegistryNotActivatedResult();

        if (!await EnsureStoragePrivacyAsync(cancellationToken))
            return StoragePrivacyFailureResult();

        var context = new FileAccessContext(
            ActiveTenantId: tenantContextService.TenantId,
            ActorSub: ResolveActorSub(),
            IsAuthenticated: User.Identity?.IsAuthenticated == true);

        var decision = await fileRegistryService.DeleteTempFileAsync(fileId, context, cancellationToken);
        if (!decision.Allowed)
            return StatusCode(decision.HttpStatusCode, ApiResponse<bool>.Fail(decision.Reason));

        return Ok(ApiResponse<bool>.Success(true, "Temporary file deleted successfully."));
    }

    /// <summary>
    /// Public upload endpoint for unauthenticated portal submissions (e.g., BAC supplier applications).
    /// Enforces per-IP/per-project rate limiting, container privacy, project publication/deadline eligibility,
    /// streaming magic-byte content validation, and issues an opaque one-time claim token.
    /// </summary>
    [AllowAnonymous]
    [HttpPost("public/upload")]
    [ProducesResponseType(typeof(ApiResponse<PublicFileUploadResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> PublicUpload(
        IFormFile file,
        [FromForm] Guid projectId,
        CancellationToken cancellationToken = default)
    {
        if (!fileRegistryOptions.Value.EnforceRegistry)
            return RegistryNotActivatedResult();

        if (!await EnsureStoragePrivacyAsync(cancellationToken))
            return StoragePrivacyFailureResult();

        if (projectId == Guid.Empty)
            return BadRequest(ApiResponse<PublicFileUploadResponse>.Fail("A valid projectId is required for public file uploads."));

        // Use server-observed RemoteIpAddress directly (never trust raw client-supplied X-Forwarded-For).
        if (publicUploadRateLimiter != null)
        {
            var clientIp = HttpContext?.Connection?.RemoteIpAddress?.ToString() ?? "unknown";
            var (allowed, retryAfter, reason) = publicUploadRateLimiter.TryAcquire(clientIp, projectId);
            if (!allowed)
            {
                if (Response?.Headers != null)
                {
                    Response.Headers["Retry-After"] = retryAfter.ToString();
                }
                return StatusCode(
                    StatusCodes.Status429TooManyRequests,
                    ApiResponse<PublicFileUploadResponse>.Fail(reason ?? "Too many upload requests. Please try again shortly."));
            }
        }

        if (file == null || file.Length == 0)
            return BadRequest(ApiResponse<PublicFileUploadResponse>.Fail("No file provided."));

        var projectTenantId = await fileRegistryService.ResolvePublicProjectTenantIdAsync(projectId, cancellationToken);
        if (!projectTenantId.HasValue)
            return StatusCode(
                StatusCodes.Status403Forbidden,
                ApiResponse<PublicFileUploadResponse>.Fail("Target procurement project is not published or is no longer accepting public uploads."));

        using var stream = file.OpenReadStream();
        var (valid, validationError) = await FileContentValidator.ValidateAsync(
            stream, file.FileName, file.ContentType, file.Length, cancellationToken);
        if (!valid)
            return BadRequest(ApiResponse<PublicFileUploadResponse>.Fail(validationError ?? "Invalid file content."));

        var contentType = GetContentType(file.FileName);
        var result = await fileRegistryService.UploadPublicTempAsync(
            stream,
            file.FileName,
            contentType,
            file.Length,
            projectId,
            projectTenantId.Value,
            cancellationToken);

        return Ok(ApiResponse<PublicFileUploadResponse>.Success(
            new PublicFileUploadResponse(result.FileId, result.UploadToken, result.ExpiresAtUtc),
            "File uploaded successfully."));
    }

    /// <summary>
    /// WP-0.3: Direct SAS URL generation is retired for all private files.
    /// Clients must use authenticated backend streaming at GET /files/download/{fileId}.
    /// </summary>
    [HttpGet("{fileId}/download-url")]
    [HttpGet("download/{fileId}/url")]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status410Gone)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetDownloadUrl(Guid fileId, [FromQuery] int expiryMinutes = 30, CancellationToken cancellationToken = default)
    {
        if (!fileRegistryOptions.Value.EnforceRegistry)
            return RegistryNotActivatedResult();

        var decision = await fileAccessPolicyService.AuthorizeAsync(
            fileId,
            FileAccessOperation.GenerateDownloadUrl,
            new FileAccessContext(
                ActiveTenantId: tenantContextService.TenantId,
                ActorSub: ResolveActorSub(),
                IsAuthenticated: User.Identity?.IsAuthenticated == true),
            cancellationToken);

        return StatusCode(decision.HttpStatusCode, ApiResponse<object>.Fail(decision.Reason));
    }

    /// <summary>
    /// Authenticated backend streaming download.
    /// Enforces container privacy, StoredFileMetadata registration, tenant ownership, lifecycle status,
    /// quarantine blocking, and WP-0.4 Envelope 2 (Envelope1Result == Passed AND Envelope2Opened == true) sealing.
    /// </summary>
    [HttpGet("download/{fileId}")]
    [HttpGet("{fileId}/download")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Download(Guid fileId, CancellationToken cancellationToken = default) =>
        StreamAuthorizedFileAsync(fileId, FileAccessOperation.Download, cancellationToken);

    /// <summary>
    /// Authenticated backend streaming preview (WP-0.4).
    /// Applies the exact same centralized authorization, Envelope 2 confidentiality guard,
    /// and private/no-store cache headers as Download.
    /// </summary>
    [HttpGet("preview/{fileId}")]
    [HttpGet("{fileId}/preview")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Preview(Guid fileId, CancellationToken cancellationToken = default) =>
        StreamAuthorizedFileAsync(fileId, FileAccessOperation.Preview, cancellationToken);

    private async Task<IActionResult> StreamAuthorizedFileAsync(
        Guid fileId,
        FileAccessOperation operation,
        CancellationToken cancellationToken)
    {
        if (!fileRegistryOptions.Value.EnforceRegistry)
            return RegistryNotActivatedResult();

        if (!await EnsureStoragePrivacyAsync(cancellationToken))
            return StoragePrivacyFailureResult();

        var decision = await fileAccessPolicyService.AuthorizeAsync(
            fileId,
            operation,
            new FileAccessContext(
                ActiveTenantId: tenantContextService.TenantId,
                ActorSub: ResolveActorSub(),
                IsAuthenticated: User.Identity?.IsAuthenticated == true),
            cancellationToken);

        if (!decision.Allowed || decision.Metadata == null)
            return StatusCode(decision.HttpStatusCode, ApiResponse<object>.Fail(decision.Reason));

        var metadata = decision.Metadata;
        var stream = await fileStorageService.GetBlobByPathAsync(metadata.ContainerName, metadata.BlobPath, cancellationToken);
        if (stream == null)
            return NotFound(ApiResponse<object>.Fail("File content could not be retrieved from storage."));

        var safeDisplayName = AzureBlobStorageService.SanitizeFileName(metadata.OriginalFileName);
        var contentType = string.IsNullOrWhiteSpace(metadata.ContentType)
            ? GetContentType(safeDisplayName)
            : metadata.ContentType;

        Response.Headers["Cache-Control"] = "private, no-store, no-cache";
        Response.Headers["Pragma"] = "no-cache";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Disposition"] = $"inline; filename=\"{safeDisplayName}\"";
        Response.Headers["Access-Control-Expose-Headers"] = "Content-Disposition";
        return File(stream, contentType);
    }

    private async Task<bool> EnsureStoragePrivacyAsync(CancellationToken cancellationToken)
    {
        if (storagePrivacyGuard == null)
            return true;

        return await storagePrivacyGuard.EnsureContainersPrivateAsync(cancellationToken);
    }

    private ObjectResult RegistryNotActivatedResult() =>
        StatusCode(
            StatusCodes.Status503ServiceUnavailable,
            ApiResponse<object>.Fail("File storage endpoint is disabled until WP-0.3B migration and WP-0.3C backfill activate StoredFileMetadata enforcement."));

    private ObjectResult StoragePrivacyFailureResult() =>
        StatusCode(
            StatusCodes.Status503ServiceUnavailable,
            ApiResponse<object>.Fail("Storage container privacy verification failed. Protected file operations are blocked."));

    private string? ResolveActorSub() =>
        User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");

    private static string GetContentType(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension switch
        {
            ".pdf" => "application/pdf",
            ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xls" => "application/vnd.ms-excel",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".ppt" => "application/vnd.ms-powerpoint",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".txt" => "text/plain",
            ".jpg" => "image/jpeg",
            ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".zip" => "application/zip",
            _ => "application/octet-stream"
        };
    }
}
