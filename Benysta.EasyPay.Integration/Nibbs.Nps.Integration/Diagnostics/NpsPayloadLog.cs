using System.Xml;
using Nibbs.Nps.Integration.Constants;
using Nibbs.Nps.Integration.Serialization;

namespace Nibbs.Nps.Integration.Diagnostics;

/// <summary>
/// Helpers for logging NPS payloads exactly as they cross the wire, tagged with the
/// message's unique request id (the ISO 20022 <c>MsgId</c>).
/// </summary>
/// <remarks>
/// A payload is logged verbatim only when everything readable in it is protocol framing:
/// element tags, the XMLDSIG signature and xenc:EncryptedData blocks. Any text, attribute
/// value or comment outside those blocks could be customer data (an account number, a
/// name), so such a payload (protection disabled, a plain error body, a partly encrypted
/// document) is logged by length only.
/// </remarks>
public static class NpsPayloadLog
{
    /// <summary>Request id logged when the payload could not be read (for example, undecryptable).</summary>
    public const string UnknownRequestId = "(unknown)";

    /// <summary>
    /// Payloads longer than this are logged by length only. Real NPS messages are a few KB;
    /// the cap stops an unauthenticated caller filling the log through the webhook.
    /// </summary>
    public const int MaxLoggedPayloadChars = 256 * 1024;

    /// <summary>ISO 20022 MsgId is Max35Text.</summary>
    private const int MaxMessageIdChars = 35;

    /// <summary>
    /// Returns the first <c>MsgId</c> in the document (<c>GrpHdr/MsgId</c> for pacs and pain,
    /// <c>Assgnmt/MsgId</c> for acmt), or null when there is none. The value is made safe for
    /// a log line: at most 35 characters, with anything but printable ASCII replaced by '?'.
    /// </summary>
    public static string FindMessageId(XmlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        foreach (XmlElement element in document.GetElementsByTagName("*"))
        {
            if (element.LocalName == "MsgId")
                return Sanitize(element.InnerText);
        }

        return null;
    }

    /// <summary>Parses <paramref name="xml"/> and returns its <c>MsgId</c>, or null when it has none or is not XML.</summary>
    public static string FindMessageId(string xml)
        => TryLoad(xml) is { } document ? FindMessageId(document) : null;

    /// <summary>
    /// Returns the payload to write to the log: the payload itself when it is fully
    /// protected (see the class remarks), otherwise a placeholder giving only its length.
    /// </summary>
    public static string Describe(string payload)
    {
        if (string.IsNullOrEmpty(payload))
            return "(empty)";

        if (payload.Length > MaxLoggedPayloadChars)
            return $"(not logged: {payload.Length} chars, over the {MaxLoggedPayloadChars}-char limit)";

        var document = TryLoad(payload);
        if (document is not null && IsFullyProtected(document))
            return payload;

        return $"(not logged: {payload.Length} chars, not fully encrypted)";
    }

    private static string Sanitize(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0)
            return null;

        var chars = trimmed.Length > MaxMessageIdChars
            ? trimmed[..MaxMessageIdChars].ToCharArray()
            : trimmed.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] is < '!' or > '~')
                chars[i] = '?';
        }

        return new string(chars);
    }

    /// <summary>True when the document holds at least one EncryptedData block and nothing readable outside the framing.</summary>
    private static bool IsFullyProtected(XmlDocument document)
    {
        if (document.DocumentElement is not { } root)
            return false;

        var sawEncryptedData = false;
        return IsFraming(root, ref sawEncryptedData) && sawEncryptedData;
    }

    private static bool IsFraming(XmlElement element, ref bool sawEncryptedData)
    {
        foreach (XmlAttribute attribute in element.Attributes)
        {
            // Namespace declarations are framing; any other attribute value could be data.
            if (attribute.Prefix != "xmlns" && attribute.LocalName != "xmlns")
                return false;
        }

        foreach (XmlNode child in element.ChildNodes)
        {
            switch (child)
            {
                case XmlElement { LocalName: "EncryptedData", NamespaceURI: NpsXmlNamespaces.XmlEnc }:
                    sawEncryptedData = true;
                    break;
                case XmlElement { LocalName: "Signature", NamespaceURI: NpsXmlNamespaces.XmlDsig }:
                    break;
                case XmlElement nested:
                    if (!IsFraming(nested, ref sawEncryptedData))
                        return false;
                    break;
                case XmlWhitespace or XmlSignificantWhitespace:
                    break;
                case XmlCharacterData text when string.IsNullOrWhiteSpace(text.Value) && child is not XmlComment:
                    break;
                default:
                    // Text, CDATA, comments, processing instructions: possibly data.
                    return false;
            }
        }

        return true;
    }

    private static XmlDocument TryLoad(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml) || !xml.TrimStart().StartsWith('<'))
            return null;

        try
        {
            return NpsXmlSerializer.LoadXml(xml);
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
