using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using MimeKit;
using Signet.Server.Configuration;

namespace Signet.Server.Storage;

public sealed record StoredEmlInfo(string RelativePath, long SizeBytes, string Sha256Hex);

public interface IEmlArchiveStore
{
    Task<StoredEmlInfo> SaveAsync(Guid accountId, Guid messageId, DateTimeOffset timestamp, byte[] rawEmlBytes, CancellationToken ct = default);
    string ResolveAbsolutePath(string relativePath);
    Task<Stream> OpenReadAsync(string relativePath, CancellationToken ct = default);
    Task<(Stream Content, string ContentType, string FileName)?> OpenAttachmentAsync(string relativePath, int partIndex, CancellationToken ct = default);
}

public sealed class EmlArchiveStore(IOptions<SignetOptions> options) : IEmlArchiveStore
{
    private readonly string _baseDir = Path.GetFullPath(options.Value.EmlDir);

    public async Task<StoredEmlInfo> SaveAsync(
        Guid accountId,
        Guid messageId,
        DateTimeOffset timestamp,
        byte[] rawEmlBytes,
        CancellationToken ct = default)
    {
        var utc = timestamp.ToUniversalTime();
        var relDir = Path.Combine(accountId.ToString("N"), utc.ToString("yyyy"), utc.ToString("MM"));
        var relPath = Path.Combine(relDir, $"{messageId:N}.eml").Replace('\\', '/');
        var absPath = ResolveAbsolutePath(relPath);

        Directory.CreateDirectory(Path.GetDirectoryName(absPath)!);

        var tempPath = absPath + ".tmp";
        await File.WriteAllBytesAsync(tempPath, rawEmlBytes, ct);
        File.Move(tempPath, absPath, overwrite: true);

        var hash = Convert.ToHexStringLower(SHA256.HashData(rawEmlBytes));
        return new StoredEmlInfo(relPath, rawEmlBytes.LongLength, hash);
    }

    public string ResolveAbsolutePath(string relativePath)
    {
        var combined = Path.GetFullPath(Path.Combine(_baseDir, relativePath));
        if (!combined.StartsWith(_baseDir, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Invalid archive path outside EML root directory.");
        }
        return combined;
    }

    public Task<Stream> OpenReadAsync(string relativePath, CancellationToken ct = default)
    {
        var absPath = ResolveAbsolutePath(relativePath);
        Stream stream = new FileStream(absPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        return Task.FromResult(stream);
    }

    public async Task<(Stream Content, string ContentType, string FileName)?> OpenAttachmentAsync(
        string relativePath,
        int partIndex,
        CancellationToken ct = default)
    {
        var absPath = ResolveAbsolutePath(relativePath);
        if (!File.Exists(absPath))
        {
            return null;
        }

        var message = await MimeMessage.LoadAsync(absPath, ct);
        var parts = CollectAttachmentParts(message);
        if (partIndex < 0 || partIndex >= parts.Count)
        {
            return null;
        }

        var entity = parts[partIndex];
        var ms = new MemoryStream();
        string fileName = "attachment";
        string contentType = entity.ContentType.MimeType;

        if (entity is MimePart mimePart)
        {
            fileName = mimePart.FileName ?? fileName;
            if (mimePart.Content is not null)
            {
                await mimePart.Content.DecodeToAsync(ms, ct);
            }
        }
        else if (entity is MessagePart msgPart)
        {
            fileName = msgPart.ContentDisposition?.FileName ?? "message.eml";
            if (msgPart.Message is not null)
            {
                await msgPart.Message.WriteToAsync(ms, ct);
            }
        }

        ms.Position = 0;
        return (ms, contentType, fileName);
    }

    public static List<MimeEntity> CollectAttachmentParts(MimeMessage message)
    {
        var list = new List<MimeEntity>();
        foreach (var entity in message.BodyParts)
        {
            var isAttachment = entity.IsAttachment
                || (entity is MimePart mp && !string.IsNullOrWhiteSpace(mp.FileName) && !mp.ContentType.IsMimeType("text", "plain") && !mp.ContentType.IsMimeType("text", "html"))
                || (entity is MimePart inlinePart && !string.IsNullOrEmpty(inlinePart.ContentId) && inlinePart.ContentType.MediaType.Equals("image", StringComparison.OrdinalIgnoreCase));

            if (isAttachment)
            {
                list.Add(entity);
            }
        }
        return list;
    }
}
