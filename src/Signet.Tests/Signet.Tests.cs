using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using MailKit;
using MimeKit;
using Signet.Server.AI;
using Signet.Server.Configuration;
using Signet.Server.Data.Entities;
using Signet.Server.Endpoints;
using Signet.Server.Providers;
using Signet.Server.Security;
using Signet.Server.Services;
using Signet.Server.Storage;
using Signet.Server.Workers;
using Xunit;

namespace Signet.Tests;

public sealed class SignetCoreTests
{
    [Fact]
    public void MimeParser_BlocksTrackingPixels_SanitizesScripts_AndExtractsAttachments()
    {
        var mime = new MimeMessage();
        mime.MessageId = "msg-123@example.com";
        mime.InReplyTo = "msg-122@example.com";
        mime.References.Add("msg-121@example.com");
        mime.References.Add("msg-122@example.com");
        mime.From.Add(new MailboxAddress("Alice", "alice@example.com"));
        mime.To.Add(new MailboxAddress("Bob", "bob@example.com"));
        mime.Subject = "Re: Fwd: Quarterly Invoice";
        mime.Headers.Add("List-Unsubscribe", "<mailto:unsub@example.com>");

        var builder = new BodyBuilder
        {
            HtmlBody = """
                <html><body>
                  <p>Hello Bob</p>
                  <script>alert('xss')</script>
                  <img src="https://tracker.example.com/pixel.gif" width="1" height="1" />
                </body></html>
                """
        };
        builder.Attachments.Add("invoice.txt", Encoding.UTF8.GetBytes("Amount: $42.00"), new ContentType("text", "plain"));
        mime.Body = builder.ToMessageBody();

        var parsed = MimeMessageParser.Parse(mime);

        Assert.Equal("msg-123@example.com", parsed.MessageIdHeader);
        Assert.Equal("msg-122@example.com", parsed.InReplyToHeader);
        Assert.Equal("quarterly invoice", parsed.NormalizedSubject);
        Assert.True(parsed.HasRemoteImages);
        Assert.Contains("data-signet-src=\"https://tracker.example.com/pixel.gif\"", parsed.BodyHtmlSanitized);
        Assert.DoesNotContain(" src=\"https://tracker.example.com/pixel.gif\"", parsed.BodyHtmlSanitized);
        Assert.DoesNotContain("<script", parsed.BodyHtmlSanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Hello Bob", parsed.BodyText);
        Assert.True(parsed.InterestingHeaders.ContainsKey("List-Unsubscribe"));
        Assert.Single(parsed.Attachments);
        Assert.Equal("invoice.txt", parsed.Attachments[0].FileName);
    }

    [Fact]
    public async Task EmlArchiveStore_SavesRawEml_StreamsAttachment_AndBlocksPathTraversal()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"signet-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var opts = Options.Create(new SignetOptions { DataDir = tempDir });
            var store = new EmlArchiveStore(opts);

            var mime = new MimeMessage();
            mime.From.Add(new MailboxAddress("Sender", "sender@example.com"));
            mime.To.Add(new MailboxAddress("Me", "me@example.com"));
            mime.Subject = "Archive Test";
            var builder = new BodyBuilder { TextBody = "Plain body" };
            builder.Attachments.Add("hello.txt", Encoding.UTF8.GetBytes("Signet owns this!"), new ContentType("text", "plain"));
            mime.Body = builder.ToMessageBody();

            using var ms = new MemoryStream();
            await mime.WriteToAsync(ms);
            var rawBytes = ms.ToArray();

            var accountId = Guid.NewGuid();
            var messageId = Guid.NewGuid();
            var saved = await store.SaveAsync(accountId, messageId, new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero), rawBytes);

            Assert.Equal(rawBytes.LongLength, saved.SizeBytes);
            Assert.NotEmpty(saved.Sha256Hex);
            Assert.Contains("/2026/12/", saved.RelativePath);

            var att = await store.OpenAttachmentAsync(saved.RelativePath, 0);
            Assert.NotNull(att);
            using var reader = new StreamReader(att.Value.Content, Encoding.UTF8);
            Assert.Equal("Signet owns this!", await reader.ReadToEndAsync());
            Assert.Equal("hello.txt", att.Value.FileName);

            Assert.Throws<InvalidOperationException>(() => store.ResolveAbsolutePath("../../etc/passwd"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SecretProtector_RoundTripsCredentials()
    {
        var provider = new EphemeralDataProtectionProvider();
        var protector = new SecretProtector(provider);

        var secret = """{"Username":"me@gmail.com","AppPassword":"abcd efgh ijkl mnop"}""";
        var cipher = protector.Protect(secret);

        Assert.NotEqual(secret, cipher);
        Assert.DoesNotContain("abcd", cipher);
        Assert.Equal(secret, protector.Unprotect(cipher));
    }

    [Fact]
    public void PrivacyGate_DetectsSensitiveDomainsAndKeywords()
    {
        var settings = new AiSettings
        {
            SensitiveDomainsJson = """["bank.no","paypal.com"]""",
            SensitiveKeywordsJson = """["verification code","2fa"]"""
        };

        var bankMsg = new EmailMessage
        {
            EmlPath = "a.eml",
            FromAddress = "alerts@mybank.no",
            Subject = "Monthly statement"
        };
        var otpMsg = new EmailMessage
        {
            EmlPath = "b.eml",
            FromAddress = "no-reply@github.com",
            Subject = "Your verification code is 123456"
        };
        var normalMsg = new EmailMessage
        {
            EmlPath = "c.eml",
            FromAddress = "friend@example.com",
            Subject = "Coffee tomorrow?"
        };

        Assert.Equal("sensitive", AiModelRouter.EvaluateSensitivity(bankMsg, settings).Tier);
        Assert.Equal("sensitive", AiModelRouter.EvaluateSensitivity(otpMsg, settings).Tier);
        Assert.Equal("standard", AiModelRouter.EvaluateSensitivity(normalMsg, settings).Tier);
    }

    [Fact]
    public void TriageParser_HandlesCodeFencedJson_AndHeuristicClassifiesNewsletters()
    {
        var raw = """
            ```json
            {"category":"Receipt","priorityScore":62,"summary":"Receipt for domain renewal.","suggestedTags":["Receipts","Important"]}
            ```
            """;
        var parsed = EmailTriageService.ParseTriageJson(raw, "fallback");

        Assert.Equal("receipt", parsed.Category);
        Assert.Equal(62, parsed.PriorityScore);
        Assert.Equal("Receipt for domain renewal.", parsed.Summary);
        Assert.Contains("receipts", parsed.SuggestedTags);

        var newsletter = new EmailMessage
        {
            EmlPath = "n.eml",
            FromAddress = "digest@weekly.dev",
            Subject = "Issue #42",
            HeadersJson = """{"List-Unsubscribe":"<mailto:u@weekly.dev>"}""",
            Snippet = "Top links this week"
        };
        var heuristic = EmailTriageService.RunHeuristicTriage(newsletter);
        Assert.Equal("newsletter", heuristic.Category);
    }

    [Fact]
    public void RuleEngine_EvaluatesDeterministicPredicatesAccurately()
    {
        var msg = new EmailMessage
        {
            EmlPath = "r.eml",
            Direction = "inbound",
            FromName = "Stripe Billing",
            FromAddress = "billing@stripe.com",
            Subject = "Invoice #98765 for Signet",
            BodyText = "Your payment of $12.00 was received.",
            HeadersJson = """{"List-Unsubscribe":"<https://stripe.com/unsub>"}""",
            AiMetadata = new MessageAiMetadata { Category = "receipt", PriorityScore = 58 }
        };

        var matchingCond = new RuleConditions(
            FromContains: "stripe.com",
            SubjectRegex: @"Invoice\s+#\d+",
            HasListUnsubscribe: true,
            AiCategory: "receipt",
            MinPriority: 50,
            MaxPriority: 80);

        var nonMatchingCond = new RuleConditions(
            FromContains: "stripe.com",
            MinPriority: 90);

        Assert.True(RuleEngineService.EvaluateDeterministicConditions(matchingCond, msg).Matched);
        Assert.False(RuleEngineService.EvaluateDeterministicConditions(nonMatchingCond, msg).Matched);
    }

    [Fact]
    public void AttachmentExtractor_ExtractsDocxAndCsv_AndSkipsImages()
    {
        Assert.True(AttachmentExtractorService.IsSupported("invoice.pdf", "application/pdf"));
        Assert.True(AttachmentExtractorService.IsSupported("notes.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document"));
        Assert.True(AttachmentExtractorService.IsSupported("export.csv", "text/csv"));
        Assert.False(AttachmentExtractorService.IsSupported("photo.png", "image/png"));

        // Create an authentic in-memory DOCX and extract its text
        using var docxStream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(docxStream, WordprocessingDocumentType.Document, true))
        {
            var mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document(
                new Body(
                    new Paragraph(new Run(new Text("Quarterly Contract Renewal"))),
                    new Paragraph(new Run(new Text("Total Due: 4,900 NOK")))
                ));
            mainPart.Document.Save();
        }
        docxStream.Position = 0;

        var extracted = AttachmentExtractorService.ExtractTextFromStream(
            docxStream,
            "contract.docx",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document");

        Assert.Contains("Quarterly Contract Renewal", extracted);
        Assert.Contains("4,900 NOK", extracted);
    }

    [Fact]
    public void TextChunker_AndVectorFormatter_ProduceContextualChunksAndPgvectorLiteral()
    {
        var attId = Guid.NewGuid();
        var longBody = string.Join("\n\n", Enumerable.Range(1, 25).Select(i => $"Paragraph {i}: " + new string('x', 80)));

        var chunks = TextChunker.BuildMessageChunks(
            "Alice <alice@example.com>",
            "Project Proposal",
            new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero),
            longBody,
            [(attId, "budget.pdf", "Approved budget is 25,000 USD for Q1.")]);

        Assert.True(chunks.Count >= 3);
        Assert.All(chunks, c => Assert.StartsWith("From: Alice <alice@example.com> | Subject: Project Proposal", c.Content));
        Assert.Contains(chunks, c => c.AttachmentId == attId && c.Content.Contains("[Attachment: budget.pdf]"));

        var literal = EmbeddingService.FormatVectorLiteral([0.125f, -0.5f, 1.0f]);
        Assert.Equal("[0.125,-0.5,1]", literal);
    }

    [Fact]
    public void CustomDomainProvider_BuildsThreadedReplyMime_AndSyntheticEml()
    {
        var cmd = new SendEmailCommand(
            To: ["alice@example.com"],
            Cc: [],
            Bcc: [],
            Subject: "Re: Hello",
            BodyText: "Sounds good!",
            InReplyToMessageId: "orig-1@example.com",
            ReferencesHeader: "<root-0@example.com>");

        var mime = CustomDomainProvider.BuildMimeMessage("Jane", "jane@mydomain.com", cmd);
        Assert.Equal("orig-1@example.com", mime.InReplyTo);
        Assert.Contains("root-0@example.com", mime.References);
        Assert.Contains("orig-1@example.com", mime.References);

        var syntheticBytes = CustomDomainProvider.BuildSyntheticEmlFromJson(
            "sender@external.com", "jane@mydomain.com", "Webhook Test", "Hi via Cloudflare!", null);
        using var ms = new MemoryStream(syntheticBytes);
        var loaded = MimeMessage.Load(ms);
        Assert.Equal("Webhook Test", loaded.Subject);
        Assert.Contains("Hi via Cloudflare!", loaded.TextBody);
    }

    [Fact]
    public void InsightsExtractor_ParsesJsonItems_AndHeuristicMoneyExtraction()
    {
        var raw = """
            {"items":[{"recordType":"receipt","title":"Domain Renewal","vendorOrParty":"Cloudflare","amount":10.44,"currency":"USD","dueOrEventDate":"2026-12-10","details":{"orderId":"CF-99"}}]}
            """;
        var parsed = AiDraftAndInsightsService.ParseExtractedItemsJson(raw);
        Assert.Single(parsed);
        Assert.Equal("receipt", parsed[0].RecordType);
        Assert.Equal(10.44m, parsed[0].Amount);
        Assert.Equal("USD", parsed[0].Currency);

        var (nokAmount, nokCur) = AiDraftAndInsightsService.TryExtractMoney("Total faktura: 499,50 NOK inkl. mva");
        Assert.Equal(499.50m, nokAmount);
        Assert.Equal("NOK", nokCur);
    }

    [Fact]
    public void MimeParser_NeverSplitsEmojiSurrogatePairs_AndStripsNulBytes()
    {
        // Place a 2-char UTF-16 surrogate pair emoji (🤯 = \uD83E\uDD2F) right across index 219-220!
        var text = new string('a', 219) + "🤯" + " trailing text";
        var snippet = MimeMessageParser.BuildSnippet(text);

        // Must encode cleanly as strict UTF-8 without throwing EncoderFallbackException
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var bytes = strictUtf8.GetBytes(snippet);
        Assert.True(bytes.Length > 0);
        Assert.DoesNotContain("\uD83E", snippet);

        // Also strips NUL bytes and replaces lone surrogates
        var dirty = "Hello\0World" + '\uD83E' + "Test";
        var clean = MimeMessageParser.SanitizeForPostgres(dirty);
        Assert.DoesNotContain('\0', clean);
        Assert.NotEmpty(strictUtf8.GetBytes(clean));
    }

    [Fact]
    public void SettingsEndpoints_EvaluatesSenderTrustAndNormalizesDomains()
    {
        Assert.Equal("github.com", SettingsEndpoints.NormalizeDomain(" Notifications@GitHub.COM "));
        Assert.Equal("stripe.com", SettingsEndpoints.NormalizeDomain(".stripe.com"));

        var trustedDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "github.com" };
        var repliedAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "colleague@company.no" };

        var domainTrustedMsg = new EmailMessage { EmlPath = "1.eml", Direction = "inbound", FromAddress = "noreply@github.com" };
        var repliedContactMsg = new EmailMessage { EmlPath = "2.eml", Direction = "inbound", FromAddress = "colleague@company.no" };
        var aiTrustedMsg = new EmailMessage
        {
            EmlPath = "3.eml",
            Direction = "inbound",
            FromAddress = "billing@unknown-vendor.io",
            AiMetadata = new MessageAiMetadata { Category = "receipt", PriorityScore = 62 }
        };
        var untrustedPromoMsg = new EmailMessage
        {
            EmlPath = "4.eml",
            Direction = "inbound",
            FromAddress = "promo@marketing.example",
            AiMetadata = new MessageAiMetadata { Category = "newsletter", PriorityScore = 25 }
        };
        var outboundMsg = new EmailMessage { EmlPath = "5.eml", Direction = "outbound", FromAddress = "me@gmail.com" };

        Assert.True(SettingsEndpoints.EvaluateSenderTrust(domainTrustedMsg, trustedDomains, repliedAddresses));
        Assert.True(SettingsEndpoints.EvaluateSenderTrust(repliedContactMsg, trustedDomains, repliedAddresses));
        Assert.True(SettingsEndpoints.EvaluateSenderTrust(aiTrustedMsg, trustedDomains, repliedAddresses));
        Assert.False(SettingsEndpoints.EvaluateSenderTrust(untrustedPromoMsg, trustedDomains, repliedAddresses));
        Assert.True(SettingsEndpoints.EvaluateSenderTrust(outboundMsg, trustedDomains, repliedAddresses));
    }

    [Fact]
    public void ContiguousWatermarkTracker_AdvancesOnlyAcrossGapFreePrefix()
    {
        var tracker = new ContiguousWatermarkTracker(initialOldestUid: 1000);

        // Batch 1 and 2 finish before batch 0 — watermark MUST NOT jump past the gap!
        var r1 = tracker.MarkBatchCompleted(sequenceIndex: 1, batchMinUid: 900);
        Assert.False(r1.Advanced);
        Assert.Equal(1000u, tracker.OldestContiguousUid);

        var r2 = tracker.MarkBatchCompleted(sequenceIndex: 2, batchMinUid: 850);
        Assert.False(r2.Advanced);
        Assert.Equal(1000u, tracker.OldestContiguousUid);

        // Once batch 0 completes, frontier collapses smoothly across 0, 1, and 2!
        var r0 = tracker.MarkBatchCompleted(sequenceIndex: 0, batchMinUid: 950);
        Assert.True(r0.Advanced);
        Assert.Equal(850u, tracker.OldestContiguousUid);
        Assert.Equal(3, tracker.CompletedContiguousBatches);
    }

    [Fact]
    public void GmailProvider_ByteBudgetedSubBatches_IsolatesLargeMessages()
    {
        var uids = new List<UniqueId> { new(1), new(2), new(3), new(4), new(5) };
        var summaryMap = new Dictionary<UniqueId, IMessageSummary>
        {
            [new(1)] = new FakeMessageSummary(new(1), 50_000),
            [new(2)] = new FakeMessageSummary(new(2), 50_000),
            [new(3)] = new FakeMessageSummary(new(3), 12_000_000), // > 10 MB large attachment email
            [new(4)] = new FakeMessageSummary(new(4), 40_000),
            [new(5)] = new FakeMessageSummary(new(5), 40_000),
        };

        var batches = GmailImapSmtpProvider.BuildByteBudgetedSubBatches(uids, summaryMap, maxMessagesPerFetch: 35, maxBytesPerFetch: 10_000_000);
        Assert.Equal(3, batches.Count);
        Assert.Equal([new(1), new(2)], batches[0]);
        Assert.Equal([new(3)], batches[1]);
        Assert.Equal([new(4), new(5)], batches[2]);
    }

    private sealed class FakeMessageSummary : MessageSummary
    {
        public FakeMessageSummary(UniqueId uid, long size) : base(0)
        {
            UniqueId = uid;
            Size = size;
        }
    }

    [Fact]
    public void SenderEndpoints_ParsesRfc8058OneClickAndMailtoUnsubscribeHeaders()
    {
        var oneClick = SenderEndpoints.ParseListUnsubscribe(
            "<mailto:unsub@news.example.com?subject=unsub>, <https://news.example.com/unsub/abc>",
            "List-Unsubscribe=One-Click");
        Assert.True(oneClick.HasUnsubscribe);
        Assert.True(oneClick.SupportsOneClickPost);
        Assert.Equal("https://news.example.com/unsub/abc", oneClick.HttpUrl);
        Assert.Equal("mailto:unsub@news.example.com?subject=unsub", oneClick.Mailto);

        var mailtoOnly = SenderEndpoints.ParseListUnsubscribe("<mailto:leave@list.org>", null);
        Assert.True(mailtoOnly.HasUnsubscribe);
        Assert.False(mailtoOnly.SupportsOneClickPost);
        Assert.Null(mailtoOnly.HttpUrl);
        Assert.Equal("mailto:leave@list.org", mailtoOnly.Mailto);

        var none = SenderEndpoints.ParseListUnsubscribe(null, null);
        Assert.False(none.HasUnsubscribe);
    }

    [Fact]
    public void AutomationAndMcp_GeneratesHashedApiTokens_AndExposesSafeTools()
    {
        var token = AutomationAndMcpEndpoints.GenerateApiToken();
        Assert.StartsWith("sig_", token);
        Assert.True(token.Length >= 32);

        var hash1 = AutomationAndMcpEndpoints.HashToken(token);
        var hash2 = AutomationAndMcpEndpoints.HashToken($"  {token}  ");
        Assert.Equal(hash1, hash2);
        Assert.Equal(64, hash1.Length);

        var tools = AutomationAndMcpEndpoints.GetMcpToolDefinitions();
        Assert.Equal(6, tools.Length);
        var serialized = System.Text.Json.JsonSerializer.Serialize(tools);
        Assert.Contains("search_emails", serialized);
        Assert.Contains("create_draft", serialized);
        Assert.DoesNotContain("send_email", serialized);
    }

    [Fact]
    public void OutboundAttachments_AreEmbeddedInMimeMessage()
    {
        var cmd = new SendEmailCommand(
            To: ["alice@example.com"],
            Cc: ["carol@example.com"],
            Bcc: [],
            Subject: "Quarterly Report",
            BodyText: "See attached CSV.",
            Attachments:
            [
                new OutboundAttachment("report.csv", "text/csv", Encoding.UTF8.GetBytes("a,b\n1,2\n"))
            ]);

        var mime = CustomDomainProvider.BuildMimeMessage("Jane", "jane@mydomain.com", cmd);
        var parsed = MimeMessageParser.Parse(mime);
        Assert.Single(parsed.Attachments);
        Assert.Equal("report.csv", parsed.Attachments[0].FileName);
    }

    [Fact]
    public void PassphraseHasher_HashesSaltedPbkdf2AndOverridesEnvFallback()
    {
        // Fallback to env passphrase when no custom hash is stored
        Assert.True(PassphraseHasher.Verify("signet-dev-passphrase", null, "signet-dev-passphrase"));
        Assert.False(PassphraseHasher.Verify("wrong-passphrase", null, "signet-dev-passphrase"));

        // Salted PBKDF2-SHA256 hash produces unique values per call and overrides env fallback
        var hash1 = PassphraseHasher.Hash("correct-horse-battery-staple");
        var hash2 = PassphraseHasher.Hash("correct-horse-battery-staple");
        Assert.NotEqual(hash1, hash2);
        Assert.StartsWith("pbkdf2-sha256$", hash1);

        Assert.True(PassphraseHasher.Verify("correct-horse-battery-staple", hash1, "signet-dev-passphrase"));
        Assert.False(PassphraseHasher.Verify("signet-dev-passphrase", hash1, "signet-dev-passphrase"));
        Assert.False(PassphraseHasher.Verify("wrong", hash1, "signet-dev-passphrase"));

        // Malformed stored hashes fail closed without throwing
        Assert.False(PassphraseHasher.Verify("anything", "not-a-valid-hash", "anything"));
    }
}
