namespace Signet.Server.AI;

public sealed record TextChunk(int Index, Guid? AttachmentId, string Content);

public static class TextChunker
{
    public const int DefaultChunkSize = 1200;
    public const int DefaultOverlap = 200;
    public const int MaxChunksPerSource = 24;

    public static List<string> SplitText(string text, int chunkSize = DefaultChunkSize, int overlap = DefaultOverlap)
    {
        var cleaned = (text ?? "").Trim();
        if (cleaned.Length == 0) return [];
        if (cleaned.Length <= chunkSize) return [cleaned];

        var chunks = new List<string>();
        var pos = 0;

        while (pos < cleaned.Length && chunks.Count < MaxChunksPerSource)
        {
            var maxEnd = Math.Min(cleaned.Length, pos + chunkSize);
            var end = maxEnd;

            if (end < cleaned.Length)
            {
                // Prefer breaking at paragraph, newline, or sentence boundary
                var breakIdx = cleaned.LastIndexOf("\n\n", end - 1, Math.Min(end - pos, 300), StringComparison.Ordinal);
                if (breakIdx < pos + chunkSize / 2)
                {
                    breakIdx = cleaned.LastIndexOf('\n', end - 1, Math.Min(end - pos, 240));
                }
                if (breakIdx < pos + chunkSize / 2)
                {
                    breakIdx = cleaned.LastIndexOf(". ", end - 1, Math.Min(end - pos, 200), StringComparison.Ordinal);
                    if (breakIdx > 0) breakIdx += 1;
                }
                if (breakIdx >= pos + chunkSize / 2)
                {
                    end = breakIdx;
                }
            }

            var slice = cleaned[pos..end].Trim();
            if (slice.Length > 0)
            {
                chunks.Add(slice);
            }

            if (end >= cleaned.Length) break;
            pos = Math.Max(pos + 1, end - overlap);
        }

        return chunks;
    }

    public static List<TextChunk> BuildMessageChunks(
        string fromLabel,
        string subject,
        DateTimeOffset sentAt,
        string bodyText,
        IEnumerable<(Guid AttachmentId, string FileName, string ExtractedText)> attachments)
    {
        var headerPrefix = $"From: {fromLabel} | Subject: {subject} | Date: {sentAt:yyyy-MM-dd}";
        var result = new List<TextChunk>();
        var idx = 0;

        var bodySlices = SplitText(bodyText);
        if (bodySlices.Count == 0)
        {
            result.Add(new TextChunk(idx++, null, headerPrefix));
        }
        else
        {
            foreach (var slice in bodySlices)
            {
                result.Add(new TextChunk(idx++, null, $"{headerPrefix}\n\n{slice}"));
            }
        }

        foreach (var (attId, fileName, extracted) in attachments)
        {
            if (string.IsNullOrWhiteSpace(extracted)) continue;
            var attSlices = SplitText(extracted);
            foreach (var slice in attSlices)
            {
                result.Add(new TextChunk(idx++, attId, $"{headerPrefix}\n[Attachment: {fileName}]\n\n{slice}"));
            }
        }

        return result;
    }
}
