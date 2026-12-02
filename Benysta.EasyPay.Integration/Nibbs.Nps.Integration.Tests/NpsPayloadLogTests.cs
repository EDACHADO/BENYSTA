using Nibbs.Nps.Integration.Diagnostics;

namespace Nibbs.Nps.Integration.Tests;

public class NpsPayloadLogTests
{
    [Fact]
    public void FindMessageId_returns_the_group_header_MsgId()
    {
        Assert.Equal(TestData.MessageId, NpsPayloadLog.FindMessageId(TestData.PlainPacs008()));
    }

    [Fact]
    public void FindMessageId_returns_null_for_xml_without_a_MsgId()
    {
        Assert.Null(NpsPayloadLog.FindMessageId("<Document><Other/></Document>"));
    }

    [Fact]
    public void FindMessageId_returns_null_for_malformed_input()
    {
        Assert.Null(NpsPayloadLog.FindMessageId("not xml"));
    }

    [Fact]
    public void Describe_returns_an_encrypted_payload_verbatim()
    {
        using var keys = new SingleKeyPairProvider();
        var encrypted = TestData.Protector(keys).Protect(TestData.PlainPacs008());

        Assert.Equal(encrypted, NpsPayloadLog.Describe(encrypted));
    }

    [Fact]
    public void Describe_withholds_a_plaintext_payload()
    {
        var plain = TestData.PlainPacs008();

        var described = NpsPayloadLog.Describe(plain);

        Assert.DoesNotContain(TestData.SyntheticAccountNumber, described);
        Assert.DoesNotContain(TestData.SyntheticName, described);
        Assert.Contains(plain.Length.ToString(), described);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Describe_marks_an_empty_body(string body)
    {
        Assert.Equal("(empty)", NpsPayloadLog.Describe(body));
    }

    [Fact]
    public void Describe_withholds_a_document_with_plaintext_beside_the_encrypted_block()
    {
        var mixed = $"""
            <Document><FIToFICstmrCdtTrf><xenc:EncryptedData xmlns:xenc="http://www.w3.org/2001/04/xmlenc#"/></FIToFICstmrCdtTrf>
            <SplmtryData><Nm>{TestData.SyntheticName}</Nm><Id>{TestData.SyntheticAccountNumber}</Id></SplmtryData></Document>
            """;

        var described = NpsPayloadLog.Describe(mixed);

        Assert.DoesNotContain(TestData.SyntheticAccountNumber, described);
        Assert.DoesNotContain(TestData.SyntheticName, described);
    }

    [Fact]
    public void Describe_withholds_a_document_with_a_comment_beside_the_encrypted_block()
    {
        var withComment = $"""
            <Document><!-- {TestData.SyntheticAccountNumber} --><Biz><xenc:EncryptedData xmlns:xenc="http://www.w3.org/2001/04/xmlenc#"/></Biz></Document>
            """;

        Assert.DoesNotContain(TestData.SyntheticAccountNumber, NpsPayloadLog.Describe(withComment));
    }

    [Fact]
    public void Describe_withholds_a_document_with_a_data_attribute_outside_the_encrypted_block()
    {
        var withAttribute = $"""
            <Document><Biz Acct="{TestData.SyntheticAccountNumber}"><xenc:EncryptedData xmlns:xenc="http://www.w3.org/2001/04/xmlenc#"/></Biz></Document>
            """;

        Assert.DoesNotContain(TestData.SyntheticAccountNumber, NpsPayloadLog.Describe(withAttribute));
    }

    [Fact]
    public void Describe_withholds_an_oversized_payload()
    {
        var huge = "<Document>" + new string(' ', NpsPayloadLog.MaxLoggedPayloadChars) + "</Document>";

        Assert.StartsWith("(not logged:", NpsPayloadLog.Describe(huge));
    }

    [Fact]
    public void FindMessageId_neutralises_control_characters_and_caps_length()
    {
        var id = NpsPayloadLog.FindMessageId(
            "<Document><GrpHdr><MsgId>abc&#10;FAKE LOG LINE AND A LOT MORE PADDING TEXT</MsgId></GrpHdr></Document>");

        Assert.DoesNotContain('\n', id);
        Assert.DoesNotContain(' ', id);
        Assert.Equal(35, id.Length);
    }

    [Fact]
    public void Describe_withholds_a_non_xml_body()
    {
        var described = NpsPayloadLog.Describe($"Internal error for account {TestData.SyntheticAccountNumber}");

        Assert.DoesNotContain(TestData.SyntheticAccountNumber, described);
    }
}
