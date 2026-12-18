using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Rosterithm.AI.Models;

public static class ModelCatalog
{
    public const string FileName = "Qwen3.5-9B-Q4_K_M.gguf";
    public const string SourceUrl =
        "https://huggingface.co/unsloth/Qwen3.5-9B-GGUF/resolve/3885219b6810b007914f3a7950a8d1b469d598a5/Qwen3.5-9B-Q4_K_M.gguf";
    public const long FileSize = 5680522464;
    public const string Sha256 = "03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8";
    public const string SourceRevision = "3885219b6810b007914f3a7950a8d1b469d598a5";
}

public enum ModelDownloadPhase
{
    Downloading,
    Verifying,
}

public sealed record ModelDownloadProgress(long Bytes, long TotalBytes, ModelDownloadPhase Phase);

public enum ModelDownloadErrorCode
{
    InsufficientSpace,
    HttpError,
    ChecksumMismatch,
    ExistingFileMismatch,
    IoError,
}

public sealed class ModelDownloadException : Exception
{
    public ModelDownloadException(ModelDownloadErrorCode code, string? detail = null, Exception? innerException = null)
        : base(detail is null ? code.ToString() : $"{code}: {detail}", innerException)
    {
        Code = code;
        Detail = detail;
    }

    public ModelDownloadErrorCode Code { get; }

    public string? Detail { get; }
}

public sealed class ModelDownloadService
{
    private const int BufferSize = 1024 * 1024;
    private static readonly HttpClient HttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<string> DownloadAsync(
        string directory,
        IProgress<ModelDownloadProgress>? progress,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ModelDownloadException(ModelDownloadErrorCode.IoError, "directory_empty");
        }

        var fullDirectory = Path.GetFullPath(directory.Trim());
        Directory.CreateDirectory(fullDirectory);
        var targetPath = Path.Combine(fullDirectory, ModelCatalog.FileName);

        if (File.Exists(targetPath))
        {
            var existingInfo = new FileInfo(targetPath);
            if (existingInfo.Length == ModelCatalog.FileSize)
            {
                var existingHash = await ComputeHashAsync(targetPath, progress, cancellationToken)
                    .ConfigureAwait(false);
                if (string.Equals(existingHash, ModelCatalog.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return targetPath;
                }
            }

            throw new ModelDownloadException(ModelDownloadErrorCode.ExistingFileMismatch, targetPath);
        }

        var partPath = targetPath + ".part";
        long existingLength = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        if (existingLength > ModelCatalog.FileSize)
        {
            File.Delete(partPath);
            existingLength = 0;
        }

        try
        {
            var root = Path.GetPathRoot(fullDirectory);
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady && drive.AvailableFreeSpace < ModelCatalog.FileSize - existingLength)
                {
                    throw new ModelDownloadException(ModelDownloadErrorCode.InsufficientSpace, fullDirectory);
                }
            }
        }
        catch (ArgumentException)
        {
            // Drive space check is skipped for unusual paths.
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ModelCatalog.SourceUrl);
            if (existingLength > 0)
            {
                request.Headers.Range = new RangeHeaderValue(existingLength, null);
            }

            using var response = await HttpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (
                response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable
                && existingLength == ModelCatalog.FileSize
            )
            {
                // Already fully downloaded to .part; continue to verification.
            }
            else if (!response.IsSuccessStatusCode)
            {
                throw new ModelDownloadException(
                    ModelDownloadErrorCode.HttpError,
                    ((int)response.StatusCode).ToString()
                );
            }
            else
            {
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    existingLength = 0;
                }
                else if (response.StatusCode != HttpStatusCode.PartialContent)
                {
                    throw new ModelDownloadException(
                        ModelDownloadErrorCode.HttpError,
                        ((int)response.StatusCode).ToString()
                    );
                }

                await using var input = await response
                    .Content.ReadAsStreamAsync(cancellationToken)
                    .ConfigureAwait(false);
                var fileMode = existingLength > 0 ? FileMode.Append : FileMode.Create;
                await using var output = new FileStream(
                    partPath,
                    fileMode,
                    FileAccess.Write,
                    FileShare.None,
                    BufferSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan
                );

                var buffer = new byte[BufferSize];
                var received = existingLength;
                var lastReported = received;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    received += read;
                    if (received - lastReported >= 4 * 1024 * 1024 || received == ModelCatalog.FileSize)
                    {
                        lastReported = received;
                        progress?.Report(
                            new ModelDownloadProgress(received, ModelCatalog.FileSize, ModelDownloadPhase.Downloading)
                        );
                    }
                }

                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }

            if (new FileInfo(partPath).Length != ModelCatalog.FileSize)
            {
                throw new ModelDownloadException(ModelDownloadErrorCode.HttpError, "size_mismatch");
            }

            var hash = await ComputeHashAsync(partPath, progress, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(hash, ModelCatalog.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partPath);
                throw new ModelDownloadException(ModelDownloadErrorCode.ChecksumMismatch, hash);
            }

            File.Move(partPath, targetPath);
            return targetPath;
        }
        catch (ModelDownloadException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (IOException ex)
        {
            throw new ModelDownloadException(ModelDownloadErrorCode.IoError, ex.Message, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new ModelDownloadException(ModelDownloadErrorCode.HttpError, ex.Message, ex);
        }
    }

    private static async Task<string> ComputeHashAsync(
        string path,
        IProgress<ModelDownloadProgress>? progress,
        CancellationToken cancellationToken
    )
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long total = 0;
        var lastReported = 0L;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hasher.AppendData(buffer, 0, read);
            total += read;
            if (total - lastReported >= 8 * 1024 * 1024 || total == ModelCatalog.FileSize)
            {
                lastReported = total;
                progress?.Report(new ModelDownloadProgress(total, ModelCatalog.FileSize, ModelDownloadPhase.Verifying));
            }
        }

        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }
}
