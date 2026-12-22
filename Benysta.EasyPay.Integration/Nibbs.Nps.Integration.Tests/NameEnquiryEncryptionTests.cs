using System.Security.Cryptography;
using System.Text;
using System.Xml;
using Nibbs.Nps.Integration.Messages;
using Nibbs.Nps.Integration.RequestModels;
using Nibbs.Nps.Integration.Serialization;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Nibbs.Nps.Integration.Tests;

/// <summary>
/// Name enquiry messages through the encryption profile of the NPS guide: our outbound
/// acmt.023 (the guide's AES-256-CBC EncryptContent sample) and NIBSS's inbound acmt.024,
/// which the guide's samples show encrypted with AES-256-GCM.
/// </summary>
public class NameEnquiryEncryptionTests
{
    private static NpsMessageFactory Factory() => new(MsOptions.Create(TestData.Options()));

    [Fact]
    public void Outbound_acmt023_round_trips_through_sign_encrypt_decrypt_verify()
    {
        using var keys = new SingleKeyPairProvider();
        var plain = NpsXmlSerializer.Serialize(Factory().CreateIdVerificationRequest(new NpsIdVerificationRequest
        {
            AccountAgentId = "999012",
            AccountNumber = TestData.SyntheticAccountNumber,
            PartyName = TestData.SyntheticName,
        }));

        var protectedXml = TestData.Protector(keys).Protect(plain);

        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?><ns2:Document", protectedXml);
        Assert.Contains("<IdVrfctnReq><EncryptedData", protectedXml);
        Assert.Contains("http://www.w3.org/2001/04/xmlenc#aes256-cbc", protectedXml);
        Assert.DoesNotContain(TestData.SyntheticAccountNumber, protectedXml);

        var opened = TestData.Protector(keys).Unprotect(protectedXml);

        Assert.Contains($"<IBAN>{TestData.SyntheticAccountNumber}</IBAN>", opened);
        Assert.DoesNotContain("EncryptedData", opened);
    }

    [Fact]
    public void Inbound_acmt024_encrypted_with_aes256_gcm_like_the_guides_sample_is_decrypted()
    {
        using var keys = new SingleKeyPairProvider();
        var plain = NpsXmlSerializer.Serialize(Factory().CreateIdVerificationReport(new NpsIdVerificationReportRequest
        {
            OriginalMessageId = TestData.MessageId,
            OriginalCreationDateTime = "2026-12-03T10:00:00.000Z",
            RequestingAgentId = "999012",
            RequestingPartyName = "Requesting Test Bank",
            Verified = true,
            AccountNumber = TestData.SyntheticAccountNumber,
            AccountName = TestData.SyntheticName,
            AccountHolderInfo = new() { AccountDesignation = "1", IdType = "BVN", IdValue = "22000000000", AccountTier = "1" },
        }));

        var gcmEncrypted = EncryptLikeNibss(plain, "IdVrfctnRpt", keys.GetNibssPublicKey());
        Assert.Contains("xmlenc11#aes256-gcm", gcmEncrypted);

        var opened = TestData.Protector(keys).Unprotect(gcmEncrypted);

        Assert.Contains($"<Nm>{TestData.SyntheticName}</Nm>", opened);
        Assert.Contains("<Vrfctn>true</Vrfctn>", opened);
        Assert.DoesNotContain("EncryptedData", opened);
    }

    /// <summary>
    /// Replaces the content of <paramref name="businessElement"/> with an xenc:EncryptedData
    /// block shaped like the guide's NIBSS samples: AES-256-GCM (IV || ciphertext || tag) and
    /// an RSA-OAEP-MGF1P wrapped session key, all under the xenc / ds prefixes.
    /// </summary>
    private static string EncryptLikeNibss(string plainXml, string businessElement, RSA recipient)
    {
        var doc = NpsXmlSerializer.LoadXml(plainXml);
        var element = (XmlElement)doc.GetElementsByTagName(businessElement)[0]!;

        var key = RandomNumberGenerator.GetBytes(32);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var content = Encoding.UTF8.GetBytes(element.InnerXml);
        var ciphertext = new byte[content.Length];
        var tag = new byte[16];
        using (var gcm = new AesGcm(key, 16))
            gcm.Encrypt(nonce, content, ciphertext, tag);

        var cipherValue = Convert.ToBase64String([.. nonce, .. ciphertext, .. tag]);
        var wrappedKey = Convert.ToBase64String(recipient.Encrypt(key, RSAEncryptionPadding.OaepSHA1));

        element.InnerXml =
            "<xenc:EncryptedData xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\" Type=\"http://www.w3.org/2001/04/xmlenc#Content\">" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#aes256-gcm\"/>" +
            "<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><xenc:EncryptedKey>" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#rsa-oaep-mgf1p\"/>" +
            $"<xenc:CipherData><xenc:CipherValue>{wrappedKey}</xenc:CipherValue></xenc:CipherData>" +
            "</xenc:EncryptedKey></ds:KeyInfo>" +
            $"<xenc:CipherData><xenc:CipherValue>{cipherValue}</xenc:CipherValue></xenc:CipherData>" +
            "</xenc:EncryptedData>";

        return doc.OuterXml;
    }
}
