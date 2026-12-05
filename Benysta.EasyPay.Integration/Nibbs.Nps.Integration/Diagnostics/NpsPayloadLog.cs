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

    /// <summary>The value written in place of a masked element text or attribute value.</summary>
    public const string Mask = "***";

    /// <summary>
    /// Leaf elements whose values carry no personal data: message and transaction ids,
    /// timestamps, amounts, counts, status and reason codes, and institution (bank) codes.
    /// Every other element value is masked, so a new or unexpected field is masked by default.
    /// </summary>
    private static readonly HashSet<string> UnmaskedElements = new(StringComparer.Ordinal)
    {
        // Message and transaction identifiers.
        "MsgId", "OrgnlMsgId", "OrgnlMsgNmId", "NameEnquiryMsgId", "Ref", "StsReqId",
        "InstrId", "EndToEndId", "TxId", "PmtInfId", "OrgnlId",
        "OrgnlInstrId", "OrgnlEndToEndId", "OrgnlTxId", "OrgnlPmtInfId",
        // Timestamps and dates.
        "CreDtTm", "OrgnlCreDtTm", "IntrBkSttlmDt", "ReqdExctnDt", "Dt", "RjctnDtTm",
        // Amounts and counts.
        "IntrBkSttlmAmt", "InstdAmt", "Amt", "CtrlSum", "NbOfTxs", "FixedCollectionAmount",
        // Settlement, payment-type and status codes.
        "SttlmMtd", "ClrChanl", "BtchBookg", "PmtMtd", "ChrgBr", "Cd", "Prtry",
        "GrpSts", "TxSts", "StsId", "RjctgPtyRsn",
        "ChannelCode", "AccountDesignation", "AccountTier", "RiskRating", "IdType", "PlcAndNm",
        // Institution (not customer) identifiers.
        "MmbId", "BICFI",
    };

    /// <summary>The only elements whose Ccy attribute is kept.</summary>
    private static readonly HashSet<string> AmountElements = new(StringComparer.Ordinal)
    {
        "IntrBkSttlmAmt", "InstdAmt", "CtrlSum",
    };

    /// <summary>
    /// Returns <paramref name="plainXml"/> with every value that could identify a customer
    /// replaced by <see cref="Mask"/>: names, account numbers, BVN/NIN, narration, free text
    /// and any unknown attribute. Structure, ids, amounts and codes are kept, which is what a
    /// schema or routing problem needs. Anything that cannot be masked safely (not XML, a
    /// DOCTYPE, a processing instruction) is logged by length only. Never throws: a logging
    /// problem must not stop the message being sent.
    /// </summary>
    public static string MaskPersonalData(string plainXml)
    {
        if (string.IsNullOrEmpty(plainXml))
            return "(empty)";

        if (plainXml.Length > MaxLoggedPayloadChars)
            return $"(not logged: {plainXml.Length} chars, over the {MaxLoggedPayloadChars}-char limit)";

        if (TryLoad(plainXml) is not { } document || document.DocumentElement is null)
            return $"(not logged: {plainXml.Length} chars, not XML)";

        // A DOCTYPE can define entities and attribute defaults that carry data, and a processing
        // instruction is free text; NPS messages use neither, so refuse rather than try to mask.
        if (document.DocumentType is not null || document.SelectSingleNode("//processing-instruction()") is not null)
            return $"(not logged: {plainXml.Length} chars, contains a DOCTYPE or processing instruction)";

        // A namespace URI is free text the writer re-emits from the element itself, so it cannot
        // be masked; a document using one NPS does not is withheld instead.
        if (HasUnexpectedNamespace(document))
            return $"(not logged: {plainXml.Length} chars, uses an unexpected XML namespace)";

        try
        {
            foreach (XmlNode node in document.ChildNodes)
            {
                if (node is XmlComment comment)
                    comment.Value = Mask;
            }

            MaskElement(document.DocumentElement, maskAll: false);
            return NpsXmlSerializer.ToXmlString(document);
        }
        catch (Exception ex) when (ex is XmlException or ArgumentException or InvalidOperationException)
        {
            return $"(not logged: {plainXml.Length} chars, could not be masked: {ex.GetType().Name})";
        }
    }

    private static void MaskElement(XmlElement element, bool maskAll)
    {
        // The SplmtryData party metadata blocks are free-form ([XmlAnyElement]): an element
        // name there says nothing about its content, so everything beneath them is masked.
        maskAll |= element.LocalName.EndsWith("Metadata", StringComparison.Ordinal);

        foreach (XmlAttribute attribute in element.Attributes)
        {
            if (!IsSafeAttribute(attribute, element))
                attribute.Value = Mask;
        }

        var keepText = !maskAll && (UnmaskedElements.Contains(element.LocalName) || IsVerificationId(element) || IsInstitutionName(element));
        foreach (XmlNode child in element.ChildNodes)
        {
            switch (child)
            {
                case XmlElement nested:
                    MaskElement(nested, maskAll);
                    break;
                case XmlComment comment:
                    comment.Value = Mask;
                    break;
                case XmlCharacterData text when !keepText && !string.IsNullOrWhiteSpace(text.Value):
                    text.Value = Mask;
                    break;
            }
        }
    }

    /// <summary>
    /// acmt.023 Vrfctn/Id repeats the MsgId. Id is otherwise masked because the same name
    /// carries account numbers (Acct/Id) and party identifiers, so only this parent is let through.
    /// </summary>
    private static bool IsVerificationId(XmlElement element)
        => element.LocalName == "Id" && element.ParentNode is XmlElement { LocalName: "Vrfctn" };

    /// <summary>
    /// acmt Assgnmt/(Cretr|Assgnr|Assgne)/Pty/Nm names the participating bank, not a customer.
    /// Nm elsewhere (debtor, creditor, the party being verified) stays masked.
    /// </summary>
    private static bool IsInstitutionName(XmlElement element)
        => element.LocalName == "Nm"
            && element.ParentNode is XmlElement { LocalName: "Pty" } party
            && party.ParentNode is XmlElement { LocalName: "Cretr" or "Assgnr" or "Assgne" } role
            && role.ParentNode is XmlElement { LocalName: "Assgnmt" };

    private static bool IsSafeAttribute(XmlAttribute attribute, XmlElement owner)
    {
        // xml:space / xml:lang hold fixed vocabulary, and overwriting them makes the DOM throw.
        if (attribute.Prefix == "xml")
            return true;

        // Namespace declarations: their URIs were checked by HasUnexpectedNamespace.
        if (attribute.Prefix == "xmlns" || attribute.LocalName == "xmlns")
            return true;

        return attribute.LocalName == "Ccy" && AmountElements.Contains(owner.LocalName);
    }

    private static bool HasUnexpectedNamespace(XmlDocument document)
    {
        foreach (XmlElement element in document.GetElementsByTagName("*"))
        {
            if (!IsKnownNamespace(element.NamespaceURI))
                return true;

            foreach (XmlAttribute attribute in element.Attributes)
            {
                var isDeclaration = attribute.Prefix == "xmlns" || attribute.LocalName == "xmlns";
                var uri = isDeclaration ? attribute.Value : attribute.NamespaceURI;
                if (!IsKnownNamespace(uri))
                    return true;
            }
        }

        return false;
    }

    private static bool IsKnownNamespace(string uri)
        => uri.Length == 0
            || uri.StartsWith("urn:iso:std:iso:20022:", StringComparison.Ordinal)
            || uri.StartsWith("http://www.w3.org/", StringComparison.Ordinal);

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
