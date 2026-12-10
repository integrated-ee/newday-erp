using System.Text;
using System.Xml.Linq;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>Spec N43 and design rule 7: received XML is loaded without DTDs, entities or resolvers, and with a size limit.</summary>
public sealed class EInvoiceXmlTests
{
    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void N43_well_formed_xml_loads()
    {
        // [SCENARIO] N43
        var document = EInvoiceXml.Load(Utf8("<?xml version=\"1.0\" encoding=\"UTF-8\"?><E_Invoice><Header><Version>1.2</Version></Header></E_Invoice>"));

        Assert.Equal("1.2", document.Root!.Element("Header")!.Element("Version")!.Value);
    }

    [Theory]
    [InlineData("<!DOCTYPE E_Invoice><E_Invoice/>")]
    [InlineData("<!DOCTYPE lol [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\">]><lol>&b;</lol>")]
    [InlineData("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><x>&e;</x>")]
    [InlineData("<!DOCTYPE x SYSTEM \"http://127.0.0.1:9/evil.dtd\"><x/>")]
    public void N43_a_DTD_or_entity_is_refused_as_xml_dtd(string xml)
    {
        // [SCENARIO] N43: billion laughs, external entities and external DTDs never expand or fetch.
        var e = Assert.Throws<EInvoiceParseException>(() => EInvoiceXml.Load(Utf8(xml)));

        Assert.Equal(EInvoiceErrors.XmlDtd, e.Code);
        Assert.Null(EInvoiceXml.RootOf(Utf8(xml)));
    }

    [Theory]
    [InlineData("not xml at all")]
    [InlineData("<a><b></a>")]
    [InlineData("")]
    public void N43_malformed_input_is_not_xml(string text)
    {
        // [SCENARIO] N43
        Assert.Equal(EInvoiceErrors.NotXml, Assert.Throws<EInvoiceParseException>(() => EInvoiceXml.Load(Utf8(text))).Code);
    }

    [Fact]
    public void N43_more_than_10_MB_is_too_large_before_anything_is_read()
    {
        // [SCENARIO] N43
        var bytes = new byte[EInvoiceXml.MaxBytes + 1];
        Utf8("<a>").CopyTo(bytes, 0);

        Assert.Equal(EInvoiceErrors.TooLarge, Assert.Throws<EInvoiceParseException>(() => EInvoiceXml.Load(bytes)).Code);
        Assert.Null(EInvoiceXml.RootOf(bytes));
        Assert.Equal(10 * 1024 * 1024, EInvoiceXml.MaxBytes);
    }

    [Fact]
    public void N43_the_root_is_read_without_reading_the_rest()
    {
        // [SCENARIO] N59/N65 detection: a format recognizes a file by its root, which is read without loading the
        // document (so a broken body still says what it is) and never throws.
        Assert.Equal(XName.Get("Invoice", "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"),
            EInvoiceXml.RootOf(Utf8("<?xml version=\"1.0\"?><!-- c --><Invoice xmlns=\"urn:oasis:names:specification:ubl:schema:xsd:Invoice-2\"><unclosed>")));
        Assert.Equal(XName.Get("E_Invoice"), EInvoiceXml.RootOf(Utf8("﻿<E_Invoice><Header/></E_Invoice>")));
        Assert.Null(EInvoiceXml.RootOf(Utf8("{\"testJson\":1}")));
        Assert.Null(EInvoiceXml.RootOf([]));
    }
}
