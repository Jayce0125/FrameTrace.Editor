using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FrameTrace.Editor.Domain;

namespace FrameTrace.Editor.Services;

public sealed class DuplicateAssetDetector
{
    private const string RecordVariable = "window.FRAME_TRACE_RECORD =";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = new SnakeCaseNamingPolicy()
    };

    public DuplicateCheckResult Check(string sourceVideoPath, string sourceDisplayName, string assetsDirectory, string? categoryPath = null)
    {
        var sourceHash = CalculateHash(sourceVideoPath);
        var sourceLength = new FileInfo(sourceVideoPath).Length;
        DuplicateCheckResult? sharedVideo = null;
        if (!Directory.Exists(assetsDirectory))
        {
            return DuplicateCheckResult.Unique(sourceHash);
        }

        foreach (var recordPath in Directory.EnumerateFiles(assetsDirectory, "record.js", SearchOption.AllDirectories))
        {
            var storedRecord = TryReadRecord(recordPath);
            if (storedRecord is null)
            {
                continue;
            }

            var record = storedRecord.Record;
            var existingVideoPath = ResolveVideoPath(recordPath, record.LocalPath, assetsDirectory);
            if (!File.Exists(existingVideoPath) || new FileInfo(existingVideoPath).Length != sourceLength)
            {
                continue;
            }

            var existingHash = record.ContentHash;
            if (string.IsNullOrWhiteSpace(existingHash))
            {
                existingHash = CalculateHash(existingVideoPath);
                storedRecord.Json["content_hash"] = existingHash;
                WriteRecordFile(recordPath, storedRecord.Json);
            }

            if (string.Equals(sourceHash, existingHash, StringComparison.OrdinalIgnoreCase) &&
                FilesEqual(sourceVideoPath, existingVideoPath))
            {
                var sameRecord = categoryPath is not null &&
                    string.Equals(NormalizeCategory(categoryPath), NormalizeCategory(record.FolderName), StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(sourceDisplayName, record.DisplayName, StringComparison.OrdinalIgnoreCase);
                var match = new DuplicateCheckResult(sameRecord, sourceHash, record.DisplayName, existingVideoPath);
                if (sameRecord)
                {
                    return match;
                }

                sharedVideo ??= match;
            }
        }

        return sharedVideo ?? DuplicateCheckResult.Unique(sourceHash);
    }

    internal static string ResolveVideoPath(string recordPath, string localPath, string assetsDirectory)
    {
        var normalizedPath = localPath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var recordDirectory = Path.GetDirectoryName(recordPath)!;
        var relativeToRecordPath = Path.GetFullPath(Path.Combine(recordDirectory, normalizedPath));
        if (File.Exists(relativeToRecordPath))
        {
            return relativeToRecordPath;
        }

        const string webViewerAssetsPrefix = "../assets/";
        if (localPath.StartsWith(webViewerAssetsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath(Path.Combine(
                assetsDirectory,
                localPath[webViewerAssetsPrefix.Length..]
                    .Replace('/', Path.DirectorySeparatorChar)
                    .Replace('\\', Path.DirectorySeparatorChar)));
        }

        return relativeToRecordPath;
    }

    private static StoredAssetRecord? TryReadRecord(string recordPath)
    {
        var script = File.ReadAllText(recordPath);
        var start = script.IndexOf(RecordVariable, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var json = script[(start + RecordVariable.Length)..].Trim().TrimEnd(';');
        if (JsonNode.Parse(json) is not JsonObject recordJson)
        {
            return null;
        }

        var record = recordJson.Deserialize<AssetRecord>(JsonOptions);
        return record is null ? null : new StoredAssetRecord(record, recordJson);
    }

    private static void WriteRecordFile(string recordPath, JsonObject recordJson)
    {
        var content = $"{RecordVariable} {JsonSerializer.Serialize(recordJson, JsonOptions)};{Environment.NewLine}";
        File.WriteAllText(recordPath, content, new UTF8Encoding(false));
    }

    private static string CalculateHash(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        using var md5 = MD5.Create();
        return Convert.ToHexString(md5.ComputeHash(stream));
    }

    private static string NormalizeCategory(string path) =>
        string.Join("/", path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static bool FilesEqual(string firstPath, string secondPath)
    {
        using var first = File.OpenRead(firstPath);
        using var second = File.OpenRead(secondPath);
        var firstBuffer = new byte[81920];
        var secondBuffer = new byte[firstBuffer.Length];
        int count;
        while ((count = first.Read(firstBuffer, 0, firstBuffer.Length)) > 0)
        {
            var read = 0;
            while (read < count)
            {
                var next = second.Read(secondBuffer, read, count - read);
                if (next == 0) return false;
                read += next;
            }
            if (!firstBuffer.AsSpan(0, count).SequenceEqual(secondBuffer.AsSpan(0, count))) return false;
        }
        return second.ReadByte() == -1;
    }

    private sealed record StoredAssetRecord(AssetRecord Record, JsonObject Json);
}

public sealed record DuplicateCheckResult(bool IsDuplicate, string ContentHash, string? ExistingDisplayName, string? ExistingVideoPath)
{
    public static DuplicateCheckResult Unique(string contentHash) => new(false, contentHash, null, null);
}