namespace ERPEZ.Application.Services;

/// <summary>
/// Server-side file content validator checking extension, declared MIME type, file size,
/// and streaming header magic bytes without loading arbitrarily large files into memory.
/// Note: Antivirus/malware scanning is NOT integrated in ERP-EZ; this validator enforces
/// structural format integrity and type-matching only.
/// </summary>
public static class FileContentValidator
{
    public const long maxFileSizeBytes = 25 * 1024 * 1024; // 25 MB

    private static readonly Dictionary<string, HashSet<string>> allowedMimeByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = new(StringComparer.OrdinalIgnoreCase) { "application/pdf", "application/octet-stream" },
        [".doc"] = new(StringComparer.OrdinalIgnoreCase) { "application/msword", "application/octet-stream" },
        [".docx"] = new(StringComparer.OrdinalIgnoreCase) { "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "application/zip", "application/octet-stream" },
        [".xls"] = new(StringComparer.OrdinalIgnoreCase) { "application/vnd.ms-excel", "application/octet-stream" },
        [".xlsx"] = new(StringComparer.OrdinalIgnoreCase) { "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "application/zip", "application/octet-stream" },
        [".ppt"] = new(StringComparer.OrdinalIgnoreCase) { "application/vnd.ms-powerpoint", "application/octet-stream" },
        [".pptx"] = new(StringComparer.OrdinalIgnoreCase) { "application/vnd.openxmlformats-officedocument.presentationml.presentation", "application/zip", "application/octet-stream" },
        [".txt"] = new(StringComparer.OrdinalIgnoreCase) { "text/plain", "application/octet-stream" },
        [".jpg"] = new(StringComparer.OrdinalIgnoreCase) { "image/jpeg", "image/pjpeg", "application/octet-stream" },
        [".jpeg"] = new(StringComparer.OrdinalIgnoreCase) { "image/jpeg", "image/pjpeg", "application/octet-stream" },
        [".png"] = new(StringComparer.OrdinalIgnoreCase) { "image/png", "application/octet-stream" },
        [".gif"] = new(StringComparer.OrdinalIgnoreCase) { "image/gif", "application/octet-stream" },
        [".zip"] = new(StringComparer.OrdinalIgnoreCase) { "application/zip", "application/x-zip-compressed", "application/octet-stream" }
    };

    public static async Task<(bool Valid, string? Error)> ValidateAsync(
        Stream stream,
        string? fileName,
        string? declaredContentType,
        long fileLength,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileLength <= 0)
        {
            return (false, "No file provided.");
        }

        if (fileLength > maxFileSizeBytes)
        {
            return (false, $"File size exceeds the maximum limit of {maxFileSizeBytes / (1024 * 1024)}MB.");
        }

        var extension = Path.GetExtension(fileName);
        if (string.IsNullOrWhiteSpace(extension) || !allowedMimeByExtension.TryGetValue(extension, out var allowedMimes))
        {
            return (false, "Unsupported file type.");
        }

        if (!string.IsNullOrWhiteSpace(declaredContentType))
        {
            var normalizedMime = declaredContentType.Split(';')[0].Trim();
            if (!allowedMimes.Contains(normalizedMime))
            {
                return (false, $"Declared MIME type '{normalizedMime}' does not match file extension '{extension}'.");
            }
        }

        // Read ONLY the small header needed for signature inspection (never buffers full 25 MB file).
        var sampleSize = extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) ? 512 : 16;
        var header = new byte[sampleSize];
        var bytesRead = await ReadHeaderAsync(stream, header, cancellationToken);
        if (bytesRead == 0)
        {
            return (false, "Uploaded file is empty.");
        }

        if (!MatchesMagicBytes(extension.ToLowerInvariant(), header.AsSpan(0, bytesRead)))
        {
            return (false, $"File content signature does not match the declared '{extension}' file type.");
        }

        return (true, null);
    }

    private static async Task<int> ReadHeaderAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var totalRead = 0;
        while (totalRead < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), cancellationToken);
            if (read == 0)
            {
                break;
            }
            totalRead += read;
        }

        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        return totalRead;
    }

    private static bool MatchesMagicBytes(string lowerExt, ReadOnlySpan<byte> header)
    {
        return lowerExt switch
        {
            // %PDF-
            ".pdf" => header.Length >= 5 &&
                      header[0] == 0x25 && header[1] == 0x50 && header[2] == 0x44 && header[3] == 0x46 && header[4] == 0x2D,

            // PNG signature: 89 50 4E 47 0D 0A 1A 0A
            ".png" => header.Length >= 8 &&
                      header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
                      header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A,

            // JPEG SOI: FF D8 FF
            ".jpg" or ".jpeg" => header.Length >= 3 &&
                                 header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,

            // GIF87a or GIF89a
            ".gif" => header.Length >= 6 &&
                      header[0] == 0x47 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x38 &&
                      (header[4] == 0x37 || header[4] == 0x39) && header[5] == 0x61,

            // ZIP / OOXML (DOCX, XLSX, PPTX): PK\x03\x04 or empty archive PK\x05\x06
            ".zip" or ".docx" or ".xlsx" or ".pptx" => header.Length >= 4 &&
                      header[0] == 0x50 && header[1] == 0x4B &&
                      ((header[2] == 0x03 && header[3] == 0x04) || (header[2] == 0x05 && header[3] == 0x06)),

            // Legacy MS Office OLE2 Compound Document: D0 CF 11 E0 A1 B1 1A E1
            ".doc" or ".xls" or ".ppt" => header.Length >= 8 &&
                      header[0] == 0xD0 && header[1] == 0xCF && header[2] == 0x11 && header[3] == 0xE0 &&
                      header[4] == 0xA1 && header[5] == 0xB1 && header[6] == 0x1A && header[7] == 0xE1,

            // Plain text: reject binary NUL bytes
            ".txt" => !header.Contains((byte)0x00),

            _ => false
        };
    }
}
