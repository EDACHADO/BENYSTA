using System.Xml;
using Nibbs.Nps.Integration.Messages;
using Nibbs.Nps.Integration.Messages.Common;
using Nibbs.Nps.Integration.RequestModels;
using Nibbs.Nps.Integration.Serialization;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Nibbs.Nps.Integration.Tests;

/// <summary>
/// Checks the acmt.024 we build against the NPS guide's success and failure samples and the
/// IdType rules of the Test Case and Validation page.
/// </summary>
public class Acmt024ConformanceTests
{
    private const string RequestingBank = "999012";

    private static PartyVerificationInfo Kyc(string designation = "1", string idType = "BVN", string tier = "1") => new()
    {
        AccountDesignation = designation,
        IdType = idType,
        IdValue = "22000000000",
        AccountTier = tier,
    };

    private static NpsIdVerificationReportRequest Success() => new()
    {
        OriginalMessageId = TestData.MessageId,
        OriginalCreationDateTime = "2026-12-03T10:00:00.000Z",
        RequestingAgentId = RequestingBank,
        RequestingPartyName = "Requesting Test Bank",
        Verified = true,
        AccountNumber = TestData.SyntheticAccountNumber,
        AccountName = TestData.SyntheticName,
        AccountHolderInfo = Kyc(),
        RiskRating = "R000000000000000000B9",
    };

    private static NpsIdVerificationReportRequest Failure() => new()
    {
        OriginalMessageId = TestData.MessageId,
        OriginalCreationDateTime = "2026-12-03T10:00:00.000Z",
        RequestingAgentId = RequestingBank,
        RequestingPartyName = "Requesting Test Bank",
        Verified = false,
        AccountNumber = TestData.SyntheticAccountNumber,
        FailureReasonCode = "33",
        FailureReason = "Account number mismatch",
    };

    private static XmlDocument Build(NpsIdVerificationReportRequest request)
    {
        var factory = new NpsMessageFactory(MsOptions.Create(TestData.Options()));
        return NpsXmlSerializer.LoadXml(NpsXmlSerializer.Serialize(factory.CreateIdVerificationReport(request)));
    }

    private static XmlNode Node(XmlDocument document, string path)
    {
        var ns = new XmlNamespaceManager(document.NameTable);
        ns.AddNamespace("d", "urn:iso:std:iso:20022:tech:xsd:acmt.024.001.04");
        return document.SelectSingleNode("/d:Document/IdVrfctnRpt/" + path, ns);
    }

    [Fact]
    public void Success_carries_every_field_the_guide_marks_mandatory()
    {
        var doc = Build(Success());
        var source = TestData.Options().SourceId;

        Assert.Equal(35, Node(doc, "Assgnmt/MsgId").InnerText.Length);
        Assert.Equal(source, Node(doc, "Assgnmt/Assgnr/Agt/FinInstnId/ClrSysMmbId/MmbId").InnerText);
        Assert.Equal("Requesting Test Bank", Node(doc, "Assgnmt/Assgne/Pty/Nm").InnerText);
        Assert.Equal(RequestingBank, Node(doc, "Assgnmt/Assgne/Agt/FinInstnId/ClrSysMmbId/MmbId").InnerText);
        Assert.Equal(TestData.MessageId, Node(doc, "OrgnlAssgnmt/MsgId").InnerText);
        Assert.Equal("2026-12-03T10:00:00.000Z", Node(doc, "OrgnlAssgnmt/CreDtTm").InnerText);
        Assert.Equal(TestData.MessageId, Node(doc, "Rpt/OrgnlId").InnerText);
        Assert.Equal("true", Node(doc, "Rpt/Vrfctn").InnerText);
        Assert.Null(Node(doc, "Rpt/Rsn"));
        Assert.Equal(TestData.SyntheticAccountNumber, Node(doc, "Rpt/OrgnlPtyAndAcctId/Acct/Id/IBAN").InnerText);
        Assert.Equal(TestData.SyntheticName, Node(doc, "Rpt/UpdtdPtyAndAcctId/Pty/Nm").InnerText);
        Assert.Equal("AdditionalVerificationDetails", Node(doc, "SplmtryData/PlcAndNm").InnerText);
        Assert.Equal("BVN", Node(doc, "SplmtryData/Envlp/CustomData/CreditorInfo/IdType").InnerText);
        Assert.Equal("R000000000000000000B9", Node(doc, "SplmtryData/Envlp/CustomData/TransactionInfo/RiskRating").InnerText);
    }

    [Fact]
    public void Failure_carries_the_reason_and_an_empty_supplementary_block()
    {
        var doc = Build(Failure());

        Assert.Equal("false", Node(doc, "Rpt/Vrfctn").InnerText);
        Assert.Equal("33", Node(doc, "Rpt/Rsn/Cd").InnerText);
        Assert.Equal("Account number mismatch", Node(doc, "Rpt/Rsn/Prtry").InnerText);
        Assert.Null(Node(doc, "Rpt/UpdtdPtyAndAcctId"));

        // Rsn sits between Vrfctn and OrgnlPtyAndAcctId, as in the guide's sample.
        var rpt = Node(doc, "Rpt").ChildNodes.OfType<XmlElement>().Select(e => e.LocalName).ToList();
        Assert.Equal(["OrgnlId", "Vrfctn", "Rsn", "OrgnlPtyAndAcctId"], rpt);

        foreach (var field in new[] { "AccountDesignation", "IdType", "IdValue", "AccountTier" })
        {
            var node = Node(doc, $"SplmtryData/Envlp/CustomData/CreditorInfo/{field}");
            Assert.NotNull(node);
            Assert.Equal(string.Empty, node.InnerText);
        }
        Assert.NotNull(Node(doc, "SplmtryData/Envlp/CustomData/TransactionInfo/RiskRating"));
    }

    [Fact]
    public void Failure_without_a_reason_omits_rsn()
    {
        var request = Failure();
        request.FailureReasonCode = null;
        request.FailureReason = null;

        Assert.Null(Node(Build(request), "Rpt/Rsn"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Success_refuses_to_build_without_the_account_name(string accountName)
    {
        var request = Success();
        request.AccountName = accountName;

        Assert.ThrowsAny<ArgumentException>(() => Build(request));
    }

    [Fact]
    public void Success_refuses_to_build_without_the_kyc_block()
    {
        var request = Success();
        request.AccountHolderInfo = null;

        Assert.ThrowsAny<ArgumentException>(() => Build(request));
    }

    [Theory]
    [InlineData("1", "PASSPORT", "1")]   // IdType outside BVN, NIN, JTBTIN, FIRSTIN, RC Number
    [InlineData("1", "NIN", "2")]        // NIN must be tier 1
    [InlineData("1", "JTBTIN", "3")]     // corporate id types must be designation 2
    [InlineData("1", "FIRSTIN", "3")]
    [InlineData("1", "RC Number", "3")]
    public void Success_refuses_kyc_that_breaks_the_guides_id_type_rules(string designation, string idType, string tier)
    {
        var request = Success();
        request.AccountHolderInfo = Kyc(designation, idType, tier);

        Assert.ThrowsAny<ArgumentException>(() => Build(request));
    }

    [Theory]
    [InlineData("1", "bvn", "2")]        // the guide's own samples use lower-case "bvn"
    [InlineData("1", "NIN", "1")]
    [InlineData("2", "RC Number", "3")]
    [InlineData("2", "JTBTIN", "3")]
    public void Success_accepts_kyc_that_follows_the_guides_id_type_rules(string designation, string idType, string tier)
    {
        var request = Success();
        request.AccountHolderInfo = Kyc(designation, idType, tier);

        Assert.Equal("true", Node(Build(request), "Rpt/Vrfctn").InnerText);
    }
}
