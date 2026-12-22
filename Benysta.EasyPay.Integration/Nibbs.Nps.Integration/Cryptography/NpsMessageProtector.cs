using System.Security.Cryptography;
using System.Security.Cryptography.Xml;
using System.Xml;
using Microsoft.Extensions.Options;
using Nibbs.Nps.Integration.Abstractions;
using Nibbs.Nps.Integration.Configuration;
using Nibbs.Nps.Integration.Constants;
using Nibbs.Nps.Integration.Exceptions;
using Nibbs.Nps.Integration.Serialization;

namespace Nibbs.Nps.Integration.Cryptography;

public sealed class NpsMessageProtector : INpsMessageProtector
{
    private readonly INpsKeyProvider _keys;
    private readonly NpsOptions _options;

    public NpsMessageProtector(INpsKeyProvider keys, IOptions<NpsOptions> options)
    {
        _keys = keys;
        _options = options.Value;
    }

    public string Protect(string plainXml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plainXml);

        // As NIBSS instructs: load the request into an XmlDocument with whitespace preserved,
        // sign it with our private key, encrypt it with the NIBSS public key, then send its OuterXml.
        var document = new XmlDocument { PreserveWhitespace = true };
        using (var reader = new StringReader(plainXml))
        {
            document.Load(reader);
        }

        NpsXmlSigner.Sign(document, _keys.GetInstitutionPrivateKey());

        _ = FindBusinessElement(document)
            ?? throw new NpsSecurityException("Could not locate the business element to encrypt.");
        try
        {
            NpsXmlEncryptor.EncryptContent(document, BusinessElementXPath, _keys.GetNibssPublicKey());
        }
        catch (CryptographicException ex)
        {
            throw new NpsSecurityException("Failed to encrypt the NPS message payload.", ex);
        }

        return document.OuterXml;
    }

    /// <summary>
    /// XPath to the business element (e.g. FIToFICstmrCdtTrf, IdVrfctnReq): the first
    /// child of the ISO Document root that is not the XMLDSIG Signature.
    /// </summary>
    internal const string BusinessElementXPath =
        "/*/*[not(local-name()='Signature' and namespace-uri()='" + SignedXml.XmlDsigNamespaceUrl + "')][1]";

    /// <summary>XPath to every EncryptedData block; the encryptor binds the xenc prefix.</summary>
    internal const string EncryptedDataXPath = "//xenc:EncryptedData";

    /// <summary>
    /// Decrypts every EncryptedData block in place. Returns false when the document
    /// arrived unencrypted; wraps crypto failures in <see cref="NpsSecurityException"/>.
    /// </summary>
    internal static bool DecryptIfEncrypted(XmlDocument document, RSA privateKey)
    {
        if (document.GetElementsByTagName("EncryptedData", EncryptedXml.XmlEncNamespaceUrl).Count == 0)
            return false;

        try
        {
            // NIBSS encrypts its messages with AES-256-GCM (xmlenc11#aes256-gcm, as in the
            // guide's acmt.023/acmt.024 samples), which EncryptedXml — and therefore the
            // guide's DecryptXmlElement — cannot decrypt. Those go to the GCM-capable path;
            // everything else (AES-256-CBC) uses the guide's method.
            return UsesGcm(document)
                ? NpsXmlEncryptor.DecryptDocument(document, privateKey)
                : NpsXmlEncryptor.DecryptXmlElement(document, EncryptedDataXPath, privateKey);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or XmlException)
        {
            throw new NpsSecurityException("Failed to decrypt the NPS message payload.", ex);
        }
    }

    public string Unprotect(string protectedXml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedXml);

        var document = NpsXmlSerializer.LoadXml(protectedXml);

        DecryptIfEncrypted(document, _keys.GetInstitutionPrivateKey());

        if (_options.ValidateInboundSignatures &&
            HasSignature(document) &&
            !NpsXmlSigner.Validate(document, _keys.GetNibssPublicKey()))
        {
            throw new NpsSecurityException("Inbound NPS message signature validation failed.");
        }

        NpsXmlSigner.RemoveSignature(document);
        return NpsXmlSerializer.ToXmlString(document);
    }

    /// <summary>
    /// The business element is the first element child of the ISO Document root that is
    /// not the XMLDSIG Signature (e.g. FIToFICstmrCdtTrf, IdVrfctnReq, MsgRjct).
    /// </summary>
    private static XmlElement FindBusinessElement(XmlDocument document)
        => document.DocumentElement?
            .ChildNodes
            .OfType<XmlElement>()
            .FirstOrDefault(e => e.NamespaceURI != SignedXml.XmlDsigNamespaceUrl);

    private static bool UsesGcm(XmlDocument document)
        => document.GetElementsByTagName("EncryptionMethod", EncryptedXml.XmlEncNamespaceUrl)
            .OfType<XmlElement>()
            .Any(e => e.GetAttribute("Algorithm") == NpsXmlNamespaces.Aes256Gcm);

    private static bool HasSignature(XmlDocument document)
        => document.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl).Count > 0;
}
