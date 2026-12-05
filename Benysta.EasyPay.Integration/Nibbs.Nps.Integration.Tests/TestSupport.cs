using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Nibbs.Nps.Integration.Abstractions;
using Nibbs.Nps.Integration.Configuration;
using Nibbs.Nps.Integration.Cryptography;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Nibbs.Nps.Integration.Tests;

/// <summary>Synthetic test data only, no real customer details.</summary>
internal static class TestData
{
    /// <summary>35 characters, the NPS MsgId length.</summary>
    public const string MessageId = "99999920261202000000000000000000001";
    public const string SyntheticAccountNumber = "1234567890";
    public const string SyntheticName = "Test Customer";

    public static string PlainPacs008() => $"""
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:pacs.008.001.12">
          <FIToFICstmrCdtTrf>
            <GrpHdr><MsgId>{MessageId}</MsgId><NbOfTxs>1</NbOfTxs></GrpHdr>
            <CdtTrfTxInf>
              <Dbtr><Nm>{SyntheticName}</Nm></Dbtr>
              <DbtrAcct><Id><Othr><Id>{SyntheticAccountNumber}</Id></Othr></Id></DbtrAcct>
            </CdtTrfTxInf>
          </FIToFICstmrCdtTrf>
        </Document>
        """;

    public static NpsOptions Options(bool logPayloads = true) => new()
    {
        BaseUrl = "https://nps.example.test/nps",
        SourceId = "999999",
        InstitutionName = "Test Bank",
        LogEncryptedPayloads = logPayloads,
    };

    public static NpsMessageProtector Protector(INpsKeyProvider keys)
        => new(keys, MsOptions.Create(Options()));
}

/// <summary>
/// One key pair plays both roles, so a message protected for NIBSS can be opened with our
/// private key: enough to exercise encrypt, sign, decrypt and verify end to end.
/// </summary>
internal sealed class SingleKeyPairProvider : INpsKeyProvider, IDisposable
{
    private readonly RSA _rsa = RSA.Create(2048);

    public RSA GetInstitutionPrivateKey() => _rsa;

    public RSA GetNibssPublicKey() => _rsa;

    public void Dispose() => _rsa.Dispose();
}

internal sealed record LogEntry(LogLevel Level, string Message, IReadOnlyDictionary<string, object> State);

internal sealed class ListLogger<T> : ILogger<T>
{
    public List<LogEntry> Entries { get; } = [];

    public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception exception,
        Func<TState, Exception, string> formatter)
    {
        var values = state is IEnumerable<KeyValuePair<string, object>> pairs
            ? pairs.ToDictionary(p => p.Key, p => p.Value)
            : [];
        Entries.Add(new LogEntry(logLevel, formatter(state, exception), values));
    }
}

internal sealed class StubHandler(HttpStatusCode statusCode, string responseBody) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(responseBody ?? string.Empty),
        });
}
