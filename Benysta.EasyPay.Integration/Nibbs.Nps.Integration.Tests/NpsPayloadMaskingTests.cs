using Nibbs.Nps.Integration.Diagnostics;
using Nibbs.Nps.Integration.Messages;
using Nibbs.Nps.Integration.Messages.Common;
using Nibbs.Nps.Integration.RequestModels;
using Nibbs.Nps.Integration.Serialization;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Nibbs.Nps.Integration.Tests;

public class NpsPayloadMaskingTests
{
    private const string SyntheticBvn = "22222222222";
    private const string SyntheticNarration = "School fees for Ada";

    private static string FullPacs008() => $"""
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:pacs.008.001.12">
          <FIToFICstmrCdtTrf>
            <GrpHdr><MsgId>{TestData.MessageId}</MsgId><CreDtTm>2026-12-03T10:00:00</CreDtTm><NbOfTxs>1</NbOfTxs></GrpHdr>
            <CdtTrfTxInf>
              <PmtId><TxId>TX0001</TxId></PmtId>
              <IntrBkSttlmAmt Ccy="NGN">1500.00</IntrBkSttlmAmt>
              <Dbtr><Nm>{TestData.SyntheticName}</Nm></Dbtr>
              <DbtrAcct><Id><Othr><Id>{TestData.SyntheticAccountNumber}</Id></Othr></Id></DbtrAcct>
              <DbtrAgt><FinInstnId><ClrSysMmbId><MmbId>999999</MmbId></ClrSysMmbId></FinInstnId></DbtrAgt>
              <RmtInf><Ustrd>{SyntheticNarration}</Ustrd></RmtInf>
              <SplmtryData><Envlp><CustomData><DebtorInfo><IdType>BVN</IdType><IdValue>{SyntheticBvn}</IdValue></DebtorInfo></CustomData></Envlp></SplmtryData>
            </CdtTrfTxInf>
          </FIToFICstmrCdtTrf>
        </Document>
        """;

    [Fact]
    public void Masks_personal_data()
    {
        var masked = NpsPayloadLog.MaskPersonalData(FullPacs008());

        Assert.DoesNotContain(TestData.SyntheticName, masked);
        Assert.DoesNotContain(TestData.SyntheticAccountNumber, masked);
        Assert.DoesNotContain(SyntheticBvn, masked);
        Assert.DoesNotContain(SyntheticNarration, masked);
    }

    [Fact]
    public void Keeps_identifiers_amounts_and_codes()
    {
        var masked = NpsPayloadLog.MaskPersonalData(FullPacs008());

        Assert.Contains($"<MsgId>{TestData.MessageId}</MsgId>", masked);
        Assert.Contains("<TxId>TX0001</TxId>", masked);
        Assert.Contains("Ccy=\"NGN\"", masked);
        Assert.Contains(">1500.00<", masked);
        Assert.Contains("<MmbId>999999</MmbId>", masked);
        Assert.Contains("<IdType>BVN</IdType>", masked);
    }

    [Fact]
    public void Masks_unknown_attributes_and_comments()
    {
        var xml = $"<Document><Biz Acct=\"{TestData.SyntheticAccountNumber}\"><!-- {TestData.SyntheticName} --></Biz></Document>";

        var masked = NpsPayloadLog.MaskPersonalData(xml);

        Assert.DoesNotContain(TestData.SyntheticAccountNumber, masked);
        Assert.DoesNotContain(TestData.SyntheticName, masked);
    }

    // --- Messages as the app really builds them (catches drift between models and allowlist) ---

    private static readonly string[] Sentinels =
    [
        "PIIDEBTORNAME", "PIIDEBTORACCT", "PIIDEBTORACCTNAME",
        "PIICREDITORNAME", "PIICREDITORACCT", "PIICREDITORACCTNAME",
        "PIINARRATION", "PIILOCATION", "PIIBVNVALUE", "PIIPARTYNAME", "PIIINITIATOR", "PIIMANDATE",
    ];

    private static PartyVerificationInfo Party() => new()
    {
        AccountDesignation = "1",
        IdType = "BVN",
        IdValue = "PIIBVNVALUE",
        AccountTier = "1",
    };

    private static NpsMessageFactory Factory()
        => new(MsOptions.Create(TestData.Options()));

    public static TheoryData<string, string> RealMessages()
    {
        var factory = Factory();
        return new TheoryData<string, string>
        {
            { "pacs.008", NpsXmlSerializer.Serialize(factory.CreateCreditTransfer(new NpsCreditTransferRequest
            {
                Amount = 1500m,
                CreditorAgentId = "999998",
                DebtorName = "PIIDEBTORNAME",
                DebtorAccountNumber = "PIIDEBTORACCT",
                DebtorAccountName = "PIIDEBTORACCTNAME",
                CreditorName = "PIICREDITORNAME",
                CreditorAccountNumber = "PIICREDITORACCT",
                CreditorAccountName = "PIICREDITORACCTNAME",
                Narration = "PIINARRATION",
                DebtorInfo = Party(),
                CreditorInfo = Party(),
                TransactionLocation = "PIILOCATION",
                ChannelCode = "3",
            })) },
            { "acmt.023", NpsXmlSerializer.Serialize(factory.CreateIdVerificationRequest(new NpsIdVerificationRequest
            {
                AccountAgentId = "999998",
                AccountNumber = "PIICREDITORACCT",
                PartyName = "PIIPARTYNAME",
            })) },
            { "acmt.024", NpsXmlSerializer.Serialize(factory.CreateIdVerificationReport(new NpsIdVerificationReportRequest
            {
                OriginalMessageId = TestData.MessageId,
                OriginalCreationDateTime = "2026-12-03T10:00:00",
                RequestingAgentId = "999998",
                RequestingPartyName = "Requesting Test Bank", // an institution, shown in the log
                Verified = true,
                AccountNumber = "PIICREDITORACCT",
                AccountName = "PIICREDITORACCTNAME",
                AccountHolderInfo = Party(),
            })) },
            { "pain.001", NpsXmlSerializer.Serialize(factory.CreateCreditTransferInitiation(new NpsCreditTransferInitiationRequest
            {
                Amount = 1500m,
                InitiatingPartyName = "PIIINITIATOR",
                DebtorName = "PIIDEBTORNAME",
                DebtorAccountNumber = "PIIDEBTORACCT",
                DebtorAccountName = "PIIDEBTORACCTNAME",
                CreditorAgentId = "999998",
                CreditorName = "PIICREDITORNAME",
                CreditorAccountNumber = "PIICREDITORACCT",
                CreditorAccountName = "PIICREDITORACCTNAME",
                Narration = "PIINARRATION",
                CreditorInfo = Party(),
                TransactionLocation = "PIILOCATION",
                MandateCode = "PIIMANDATE",
            })) },
        };
    }

    [Theory]
    [MemberData(nameof(RealMessages))]
    public void Masks_every_personal_field_of_a_real_message(string messageType, string plainXml)
    {
        Assert.Contains(Sentinels, plainXml.Contains); // the fixture really carries personal data

        var masked = NpsPayloadLog.MaskPersonalData(plainXml);

        Assert.StartsWith("<", masked);
        foreach (var sentinel in Sentinels)
            Assert.False(masked.Contains(sentinel, StringComparison.Ordinal), $"{messageType} leaked {sentinel}");
    }

    // --- Node types that could smuggle data past the element walk ---

    [Theory]
    [InlineData("<!DOCTYPE D [<!ENTITY e \"PIISECRET\">]><D><Nm>&e;</Nm></D>")]
    [InlineData("<!DOCTYPE D [<!ATTLIST Nm v CDATA \"PIISECRET\">]><D><Nm/></D>")]
    [InlineData("<D><Nm><?x PIISECRET?></Nm></D>")]
    [InlineData("<?x PIISECRET?><D/>")]
    [InlineData("<!-- PIISECRET --><D/>")]
    [InlineData("<D xmlns:p=\"urn:PIISECRET\"><p:Nm/></D>")]
    [InlineData("<D><Nm Ccy=\"PIISECRET\"/></D>")]
    [InlineData("<D><DebtorMetadata><Ref>PIISECRET</Ref><Prtry>PIISECRET</Prtry></DebtorMetadata></D>")]
    public void Never_lets_data_through_other_node_types(string xml)
    {
        Assert.DoesNotContain("PIISECRET", NpsPayloadLog.MaskPersonalData(xml));
    }

    [Fact]
    public void Does_not_throw_on_xml_space_and_keeps_it_valid()
    {
        var masked = NpsPayloadLog.MaskPersonalData($"<D xml:space=\"preserve\"><Nm>{TestData.SyntheticName}</Nm></D>");

        Assert.DoesNotContain(TestData.SyntheticName, masked);
        Assert.Contains("xml:space=\"preserve\"", masked);
    }

    [Fact]
    public void Withholds_input_that_is_not_xml()
    {
        var masked = NpsPayloadLog.MaskPersonalData($"account {TestData.SyntheticAccountNumber}");

        Assert.StartsWith("(not logged:", masked);
    }
}
