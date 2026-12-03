using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nibbs.Nps.Integration.Abstractions;
using Nibbs.Nps.Integration.Configuration;
using Nibbs.Nps.Integration.Constants;
using Nibbs.Nps.Integration.Diagnostics;
using Nibbs.Nps.Integration.Exceptions;
using Nibbs.Nps.Integration.Messages.Acmt;
using Nibbs.Nps.Integration.Messages.Admi;
using Nibbs.Nps.Integration.Messages.Pacs;
using Nibbs.Nps.Integration.Messages.Pain;
using Nibbs.Nps.Integration.Serialization;

namespace Nibbs.Nps.Integration.Client;

public class NpsApiClient : INpsApiClient
{
    private readonly HttpClient _httpClient;
    private readonly INpsMessageProtector _protector;
    private readonly NpsOptions _options;
    private readonly ILogger<NpsApiClient> _logger;

    public NpsApiClient(
        HttpClient httpClient,
        INpsMessageProtector protector,
        IOptions<NpsOptions> options,
        ILogger<NpsApiClient> logger)
    {
        _httpClient = httpClient;
        _protector = protector;
        _options = options.Value;
        _logger = logger;
    }

    public Task<NpsResponse> SendCreditTransferAsync(Pacs008Document message, CancellationToken cancellationToken = default)
        => SendAsync(message, cancellationToken);

    public Task<NpsResponse> SendPaymentStatusReportAsync(Pacs002Document message, CancellationToken cancellationToken = default)
        => SendAsync(message, cancellationToken);

    public Task<NpsResponse> SendPaymentStatusRequestAsync(Pacs028Document message, CancellationToken cancellationToken = default)
        => SendAsync(message, cancellationToken);

    public Task<NpsResponse> SendIdVerificationRequestAsync(Acmt023Document message, CancellationToken cancellationToken = default)
        => SendAsync(message, cancellationToken);

    public Task<NpsResponse> SendIdVerificationReportAsync(Acmt024Document message, CancellationToken cancellationToken = default)
        => SendAsync(message, cancellationToken);

    public Task<NpsResponse> SendCreditTransferInitiationAsync(Pain001Document message, CancellationToken cancellationToken = default)
        => SendAsync(message, cancellationToken);

    public Task<NpsResponse> SendCustomerPaymentStatusReportAsync(Pain002Document message, CancellationToken cancellationToken = default)
        => SendAsync(message, cancellationToken);

    public Task<NpsResponse> SendAsync<TDocument>(TDocument message, CancellationToken cancellationToken = default)
        where TDocument : INpsDocument
    {
        ArgumentNullException.ThrowIfNull(message);
        return SendRawAsync(message.MessageType, NpsXmlSerializer.Serialize(message), cancellationToken);
    }

    public async Task<NpsResponse> SendRawAsync(NpsMessageType messageType, string plainXml, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plainXml);

        var info = NpsMessageTypeInfo.For(messageType);
        var requestId = NpsPayloadLog.FindMessageId(plainXml) ?? NpsPayloadLog.UnknownRequestId;

        // Logged before signing and encryption, so a request that fails to protect is on record too.
        if (_options.LogMaskedPlainRequests)
        {
            _logger.LogInformation(
                "NPS outbound {MessageType} request {RequestId} before encryption (personal data masked): {MaskedPlainRequest}",
                messageType, requestId, NpsPayloadLog.MaskPersonalData(plainXml));
        }

        var payload = _options.ProtectOutboundMessages ? _protector.Protect(plainXml) : plainXml;
        var uri = BuildUri(info.EndpointFamily);

        if (_options.LogEncryptedPayloads)
        {
            _logger.LogInformation(
                "NPS outbound {MessageType} request {RequestId} to {Endpoint}: {EncryptedRequest}",
                messageType, requestId, uri.AbsolutePath, NpsPayloadLog.Describe(payload));
        }

        var startedAt = Stopwatch.GetTimestamp();
        using var content = new StringContent(payload, Encoding.UTF8, "application/xml");
        HttpResponseMessage httpResponse;
        try
        {
            httpResponse = await _httpClient.PostAsync(uri, content, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // Close the request/response pair in the log, then let the caller handle the failure.
            LogNoResponse(ex, messageType, requestId, startedAt);
            throw;
        }

        using (httpResponse)
        {
            var rawBody = await httpResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            // Logged before any parsing, so a malformed reply (a proxy's HTML error page, a
            // broken signature) is still on record when the parse below throws.
            if (_options.LogEncryptedPayloads)
            {
                _logger.LogInformation(
                    "NPS outbound {MessageType} response {RequestId}: HTTP {StatusCode} after {ElapsedMs} ms: {EncryptedResponse}",
                    messageType, requestId, (int)httpResponse.StatusCode,
                    (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
                    NpsPayloadLog.Describe(rawBody));
            }

            return BuildResponse(httpResponse, rawBody);
        }
    }

    private void LogNoResponse(Exception exception, NpsMessageType messageType, string requestId, long startedAt)
    {
        if (!_options.LogEncryptedPayloads)
            return;

        _logger.LogWarning(
            "NPS outbound {MessageType} response {RequestId}: no response after {ElapsedMs} ms ({ErrorType})",
            messageType, requestId,
            (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
            exception.GetType().Name);
    }

    public async Task<string> GetParticipantsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .GetAsync(BuildUri(NpsEndpoints.GetParticipants), cancellationToken)
            .ConfigureAwait(false);

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new NpsIntegrationException($"Get participants failed with HTTP {(int)response.StatusCode}: {body}");

        return body;
    }

    private Uri BuildUri(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(_options.BaseUrl))
            throw new NpsIntegrationException("NpsOptions.BaseUrl is not configured.");
        return new Uri($"{_options.BaseUrl.TrimEnd('/')}/{relativePath}", UriKind.Absolute);
    }

    private NpsResponse BuildResponse(HttpResponseMessage response, string rawBody)
    {
        string plainBody = null;
        Admi002Document? rejection = null;

        if (!string.IsNullOrWhiteSpace(rawBody) && rawBody.TrimStart().StartsWith('<'))
        {
            plainBody = TryUnprotect(rawBody);
            if (plainBody is not null &&
                NpsXmlSerializer.DetectMessageType(plainBody) == NpsMessageType.Admi002)
            {
                rejection = NpsXmlSerializer.Deserialize<Admi002Document>(plainBody);
            }
        }

        return new NpsResponse
        {
            StatusCode = response.StatusCode,
            IsSuccess = response.IsSuccessStatusCode,
            RawBody = rawBody,
            PlainBody = plainBody,
            Rejection = rejection,
        };
    }

    private string TryUnprotect(string body)
    {
        try
        {
            return _protector.Unprotect(body);
        }
        catch (NpsIntegrationException)
        {
            // Body was not a protected NPS message (e.g. plain error XML); surface the raw body only.
            return null;
        }
    }
}
