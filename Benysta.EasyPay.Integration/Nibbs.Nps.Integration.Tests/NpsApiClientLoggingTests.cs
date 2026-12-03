using System.Net;
using Microsoft.Extensions.Logging;
using Nibbs.Nps.Integration.Client;
using Nibbs.Nps.Integration.Constants;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Nibbs.Nps.Integration.Tests;

public class NpsApiClientLoggingTests
{
    private static (NpsApiClient Client, ListLogger<NpsApiClient> Logger) CreateClient(
        SingleKeyPairProvider keys,
        string responseBody,
        bool logPayloads = true,
        HttpStatusCode statusCode = HttpStatusCode.OK,
        HttpMessageHandler handler = null,
        bool protect = true,
        bool logMaskedPlain = false)
    {
        var options = TestData.Options(logPayloads);
        options.ProtectOutboundMessages = protect;
        options.LogMaskedPlainRequests = logMaskedPlain;
        var logger = new ListLogger<NpsApiClient>();
        var client = new NpsApiClient(
            new HttpClient(handler ?? new StubHandler(statusCode, responseBody)),
            TestData.Protector(keys),
            MsOptions.Create(options),
            logger);
        return (client, logger);
    }

    [Fact]
    public async Task Logs_a_malformed_reply_before_the_parse_fails()
    {
        using var keys = new SingleKeyPairProvider();
        var (client, logger) = CreateClient(
            keys, "<html><body><hr><center>nginx</center></body></html>", statusCode: HttpStatusCode.BadGateway);

        await Assert.ThrowsAnyAsync<Exception>(() => client.SendRawAsync(NpsMessageType.Pacs008, TestData.PlainPacs008()));

        var response = Assert.Single(logger.Entries, e => e.State.ContainsKey("EncryptedResponse"));
        Assert.Equal(TestData.MessageId, response.State["RequestId"]);
        Assert.Equal(502, response.State["StatusCode"]);
    }

    [Fact]
    public async Task Logs_a_transport_failure_and_rethrows_it()
    {
        using var keys = new SingleKeyPairProvider();
        var (client, logger) = CreateClient(keys, null, handler: new ThrowingHandler());

        await Assert.ThrowsAsync<HttpRequestException>(
            () => client.SendRawAsync(NpsMessageType.Pacs008, TestData.PlainPacs008()));

        var failure = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Equal(TestData.MessageId, failure.State["RequestId"]);
        Assert.Equal(nameof(HttpRequestException), failure.State["ErrorType"]);
    }

    [Fact]
    public async Task Withholds_the_request_body_when_outbound_protection_is_off()
    {
        using var keys = new SingleKeyPairProvider();
        var (client, logger) = CreateClient(keys, string.Empty, protect: false);

        await client.SendRawAsync(NpsMessageType.Pacs008, TestData.PlainPacs008());

        var request = Assert.Single(logger.Entries, e => e.State.ContainsKey("EncryptedRequest"));
        Assert.StartsWith("(not logged:", (string)request.State["EncryptedRequest"]);
        Assert.Equal(TestData.MessageId, request.State["RequestId"]);
    }

    [Fact]
    public async Task Logs_the_masked_plain_request_before_the_encrypted_one()
    {
        using var keys = new SingleKeyPairProvider();
        var (client, logger) = CreateClient(keys, string.Empty, logMaskedPlain: true);

        await client.SendRawAsync(NpsMessageType.Pacs008, TestData.PlainPacs008());

        var plainIndex = logger.Entries.FindIndex(e => e.State.ContainsKey("MaskedPlainRequest"));
        var encryptedIndex = logger.Entries.FindIndex(e => e.State.ContainsKey("EncryptedRequest"));
        Assert.True(plainIndex >= 0 && plainIndex < encryptedIndex);

        var plain = logger.Entries[plainIndex];
        Assert.Equal(TestData.MessageId, plain.State["RequestId"]);
        var body = (string)plain.State["MaskedPlainRequest"];
        Assert.Contains(TestData.MessageId, body);
        Assert.DoesNotContain(TestData.SyntheticAccountNumber, body);
        Assert.DoesNotContain(TestData.SyntheticName, body);
    }

    [Fact]
    public async Task Does_not_log_the_plain_request_unless_enabled()
    {
        using var keys = new SingleKeyPairProvider();
        var (client, logger) = CreateClient(keys, string.Empty);

        await client.SendRawAsync(NpsMessageType.Pacs008, TestData.PlainPacs008());

        Assert.DoesNotContain(logger.Entries, e => e.State.ContainsKey("MaskedPlainRequest"));
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("connection refused");
    }

    [Fact]
    public async Task Logs_the_encrypted_request_and_response_with_the_request_id()
    {
        using var keys = new SingleKeyPairProvider();
        var encryptedReply = TestData.Protector(keys).Protect(TestData.PlainPacs008());
        var (client, logger) = CreateClient(keys, encryptedReply);

        await client.SendRawAsync(NpsMessageType.Pacs008, TestData.PlainPacs008());

        var request = Assert.Single(logger.Entries, e => e.State.ContainsKey("EncryptedRequest"));
        Assert.Equal(TestData.MessageId, request.State["RequestId"]);
        Assert.Contains("EncryptedData", (string)request.State["EncryptedRequest"]);

        var response = Assert.Single(logger.Entries, e => e.State.ContainsKey("EncryptedResponse"));
        Assert.Equal(TestData.MessageId, response.State["RequestId"]);
        Assert.Equal(200, response.State["StatusCode"]);
        Assert.Equal(encryptedReply, response.State["EncryptedResponse"]);
    }

    [Fact]
    public async Task Never_logs_plaintext_business_content()
    {
        using var keys = new SingleKeyPairProvider();
        var (client, logger) = CreateClient(keys, $"<Plain>account {TestData.SyntheticAccountNumber}</Plain>");

        await client.SendRawAsync(NpsMessageType.Pacs008, TestData.PlainPacs008());

        Assert.NotEmpty(logger.Entries);
        Assert.All(logger.Entries, e =>
        {
            Assert.DoesNotContain(TestData.SyntheticAccountNumber, e.Message);
            Assert.DoesNotContain(TestData.SyntheticName, e.Message);
        });
    }

    [Fact]
    public async Task Logs_nothing_when_payload_logging_is_disabled()
    {
        using var keys = new SingleKeyPairProvider();
        var (client, logger) = CreateClient(keys, string.Empty, logPayloads: false);

        await client.SendRawAsync(NpsMessageType.Pacs008, TestData.PlainPacs008());

        Assert.Empty(logger.Entries);
    }
}
