using System.Xml;
using Nibbs.Nps.Integration.Diagnostics;
using Nibbs.Nps.Integration.Messages;
using Nibbs.Nps.Integration.RequestModels;
using Nibbs.Nps.Integration.Serialization;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Nibbs.Nps.Integration.Tests;

/// <summary>Checks the acmt.023 we build against the NPS guide's sample and its mandatory fields.</summary>
public class Acmt023ConformanceTests
{
    private const string BeneficiaryBank = "999012";

    private static NpsIdVerificationRequest Request() => new()
    {
        AccountAgentId = BeneficiaryBank,
        AccountNumber = TestData.SyntheticAccountNumber,
        PartyName = TestData.SyntheticName,
    };

    private static XmlDocument Build(NpsIdVerificationRequest request)
    {
        var factory = new NpsMessageFactory(MsOptions.Create(TestData.Options()));
        return NpsXmlSerializer.LoadXml(NpsXmlSerializer.Serialize(factory.CreateIdVerificationRequest(request)));
    }

    private static string Text(XmlDocument document, string path)
    {
        var ns = new XmlNamespaceManager(document.NameTable);
        ns.AddNamespace("d", "urn:iso:std:iso:20022:tech:xsd:acmt.023.001.04");
        return document.SelectSingleNode(path, ns)?.InnerText;
    }

    [Fact]
    public void Carries_every_field_the_guide_marks_mandatory()
    {
        var doc = Build(Request());
        var source = TestData.Options().SourceId;
        var msgId = Text(doc, "/d:Document/IdVrfctnReq/Assgnmt/MsgId");

        Assert.Equal(35, msgId.Length);
        Assert.StartsWith(source, msgId);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", Text(doc, "/d:Document/IdVrfctnReq/Assgnmt/CreDtTm"));
        Assert.False(string.IsNullOrEmpty(Text(doc, "/d:Document/IdVrfctnReq/Assgnmt/Cretr/Pty/Nm")));
        Assert.False(string.IsNullOrEmpty(Text(doc, "/d:Document/IdVrfctnReq/Assgnmt/Assgnr/Pty/Nm")));
        Assert.Equal(source, Text(doc, "/d:Document/IdVrfctnReq/Assgnmt/Assgnr/Agt/FinInstnId/BICFI"));
        Assert.Equal(source, Text(doc, "/d:Document/IdVrfctnReq/Assgnmt/Assgnr/Agt/FinInstnId/ClrSysMmbId/MmbId"));
        Assert.Equal(BeneficiaryBank, Text(doc, "/d:Document/IdVrfctnReq/Assgnmt/Assgne/Agt/FinInstnId/BICFI"));
        Assert.Equal(BeneficiaryBank, Text(doc, "/d:Document/IdVrfctnReq/Assgnmt/Assgne/Agt/FinInstnId/ClrSysMmbId/MmbId"));
        Assert.Equal(msgId, Text(doc, "/d:Document/IdVrfctnReq/Vrfctn/Id"));
        Assert.Equal(TestData.SyntheticName, Text(doc, "/d:Document/IdVrfctnReq/Vrfctn/PtyAndAcctId/Pty/Nm"));
        Assert.Equal(TestData.SyntheticAccountNumber, Text(doc, "/d:Document/IdVrfctnReq/Vrfctn/PtyAndAcctId/Acct/Id/IBAN"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Refuses_to_build_without_the_party_name(string partyName)
    {
        var request = Request();
        request.PartyName = partyName;

        Assert.ThrowsAny<ArgumentException>(() => Build(request));
    }

    [Fact]
    public void Masked_log_keeps_the_verification_id_but_not_the_account()
    {
        var doc = Build(Request());
        var msgId = NpsPayloadLog.FindMessageId(doc);

        var masked = NpsPayloadLog.MaskPersonalData(doc.OuterXml);

        Assert.Contains($"<Id>{msgId}</Id>", masked);
        Assert.Contains($"<Nm>{TestData.Options().InstitutionName}</Nm>", masked); // bank names (Cretr, Assgnr) are shown
        Assert.DoesNotContain(TestData.SyntheticAccountNumber, masked);
        Assert.DoesNotContain(TestData.SyntheticName, masked);
    }
}
