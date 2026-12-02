using Microsoft.Extensions.DependencyInjection;
using Nibbs.Nps.Integration.Diagnostics;
using Nibbs.Nps.Integration.Exceptions;
using Nibbs.Nps.Integration.Inbound;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Nibbs.Nps.Integration.Tests;

public class NpsWebhookProcessorLoggingTests
{
    private static (NpsWebhookProcessor Processor, ListLogger<NpsWebhookProcessor> Logger) CreateProcessor(
        SingleKeyPairProvider keys, bool logPayloads = true)
    {
        var logger = new ListLogger<NpsWebhookProcessor>();
        var processor = new NpsWebhookProcessor(
            keys,
            MsOptions.Create(TestData.Options(logPayloads)),
            new ServiceCollection().BuildServiceProvider(),
            logger);
        return (processor, logger);
    }

    [Fact]
    public async Task Logs_the_encrypted_body_as_received_with_the_request_id()
    {
        using var keys = new SingleKeyPairProvider();
        var encrypted = TestData.Protector(keys).Protect(TestData.PlainPacs008());
        var (processor, logger) = CreateProcessor(keys);

        var result = await processor.ProcessAsync(encrypted);

        var entry = Assert.Single(logger.Entries, e => e.State.ContainsKey("EncryptedRequest"));
        Assert.Equal(TestData.MessageId, entry.State["RequestId"]);
        Assert.Equal(encrypted, entry.State["EncryptedRequest"]);
        Assert.Equal(TestData.MessageId, result.MessageId);
    }

    [Fact]
    public async Task Logs_an_undecryptable_body_before_rejecting_it()
    {
        using var keys = new SingleKeyPairProvider();
        using var otherKeys = new SingleKeyPairProvider();
        var encryptedForSomeoneElse = TestData.Protector(otherKeys).Protect(TestData.PlainPacs008());
        var (processor, logger) = CreateProcessor(keys);

        await Assert.ThrowsAsync<NpsSecurityException>(() => processor.ProcessAsync(encryptedForSomeoneElse));

        var entry = Assert.Single(logger.Entries, e => e.State.ContainsKey("EncryptedRequest"));
        Assert.Equal(NpsPayloadLog.UnknownRequestId, entry.State["RequestId"]);
        Assert.Equal(encryptedForSomeoneElse, entry.State["EncryptedRequest"]);
    }

    [Fact]
    public async Task Never_logs_a_plaintext_body()
    {
        using var keys = new SingleKeyPairProvider();
        var (processor, logger) = CreateProcessor(keys);

        await processor.ProcessAsync(TestData.PlainPacs008());

        Assert.NotEmpty(logger.Entries);
        Assert.All(logger.Entries, e =>
        {
            Assert.DoesNotContain(TestData.SyntheticAccountNumber, e.Message);
            Assert.DoesNotContain(TestData.SyntheticName, e.Message);
        });
    }

    [Fact]
    public async Task Logs_a_malformed_body_once_with_an_unknown_request_id()
    {
        using var keys = new SingleKeyPairProvider();
        var (processor, logger) = CreateProcessor(keys);

        await Assert.ThrowsAsync<NpsSecurityException>(() => processor.ProcessAsync("<Document><unclosed>"));

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(NpsPayloadLog.UnknownRequestId, entry.State["RequestId"]);
    }

    [Fact]
    public async Task Logs_a_body_with_a_bad_signature_once_before_rejecting_it()
    {
        using var keys = new SingleKeyPairProvider();
        var encrypted = TestData.Protector(keys).Protect(TestData.PlainPacs008());
        var tampered = encrypted.Replace("<SignatureValue>", "<SignatureValue>AAAA", StringComparison.Ordinal);
        var (processor, logger) = CreateProcessor(keys);

        await Assert.ThrowsAnyAsync<Exception>(() => processor.ProcessAsync(tampered));

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(TestData.MessageId, entry.State["RequestId"]);
    }

    [Fact]
    public async Task Logs_nothing_when_payload_logging_is_disabled()
    {
        using var keys = new SingleKeyPairProvider();
        var encrypted = TestData.Protector(keys).Protect(TestData.PlainPacs008());
        var (processor, logger) = CreateProcessor(keys, logPayloads: false);

        await processor.ProcessAsync(encrypted);

        Assert.Empty(logger.Entries);
    }
}
