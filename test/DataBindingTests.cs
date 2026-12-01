using Lpdf;
using Lpdf.Engine;
using Xunit;

namespace Lpdf.Tests;

/// <summary>
/// Integration tests for data binding via <c>data-*</c> XML attributes.
/// These tests pass a data object to <see cref="LpdfEngine.RenderPdf(string, RenderOptions?)"/>
/// and verify the output is a valid PDF byte stream.
/// </summary>
public class DataBindingTests
{
    private static string Doc(string body) =>
        $"""<lpdf version="1"><document><section><layout>{body}</layout></section></document></lpdf>""";

    [Fact]
    public void DataValue_SubstitutesScalar()
    {
        var xml = Doc("""<text data-value="name">Fallback</text>""");
        using var engine = L.Engine().SetLicenseKey("test-key");
        var bytes = engine.Render(xml, new RenderOptions
        {
            Data = new { name = "Acme Inc" },
        });
        Assert.StartsWith("%PDF-", System.Text.Encoding.Latin1.GetString(bytes[..5]));
    }

    [Fact]
    public void DataSource_ExpandsArray()
    {
        var xml = Doc("""
            <column data-source="items" gap="xs">
              <text data-value="label">Fallback item</text>
            </column>
            """);
        using var engine = L.Engine().SetLicenseKey("test-key");
        var bytes = engine.Render(xml, new RenderOptions
        {
            Data = new
            {
                items = new[]
                {
                    new { label = "Alpha" },
                    new { label = "Beta" },
                    new { label = "Gamma" },
                },
            },
        });
        Assert.StartsWith("%PDF-", System.Text.Encoding.Latin1.GetString(bytes[..5]));
    }

    [Fact]
    public void DataIf_HidesNodeWhenFalse()
    {
        var xml = Doc("""
            <text data-if="isPremium">Premium only</text>
            <text>Always visible</text>
            """);
        using var engine = L.Engine().SetLicenseKey("test-key");
        var bytes = engine.Render(xml, new RenderOptions
        {
            Data = new { isPremium = false },
        });
        Assert.StartsWith("%PDF-", System.Text.Encoding.Latin1.GetString(bytes[..5]));
    }

    /// <summary>Data whose objects and arrays nest <paramref name="depth"/> levels, the outermost included.</summary>
    private static Dictionary<string, object> Nested(int depth)
    {
        object inner = "x";
        for (var level = 2; level < depth; level++) inner = new[] { inner };
        return new Dictionary<string, object> { ["name"] = "Acme Inc", ["deep"] = new[] { inner } };
    }

    [Fact]
    public void Data_NestsAsDeepAsTheEngineReadsIt()
    {
        var xml = Doc("""<text data-value="name">Fallback</text>""");
        using var engine = L.Engine().SetLicenseKey("test-key");
        var bytes = engine.Render(xml, new RenderOptions { Data = Nested(126) });
        Assert.StartsWith("%PDF-", System.Text.Encoding.Latin1.GetString(bytes[..5]));
    }

    [Fact]
    public void Data_NestedDeeperThanTheEngineReads_IsRefusedWithTheLimit()
    {
        var xml = Doc("""<text data-value="name">Fallback</text>""");
        using var engine = L.Engine().SetLicenseKey("test-key");
        var error = Assert.Throws<ArgumentException>(() => engine.Render(xml, new RenderOptions { Data = Nested(127) }));
        Assert.Contains("more than 126 levels deep", error.Message);
    }

    [Fact]
    public void NoDataOption_RendersWithFallbackContent()
    {
        var xml = Doc("""<text data-value="name">Inline fallback</text>""");
        using var engine = L.Engine().SetLicenseKey("test-key");
        var bytes = engine.Render(xml);
        Assert.StartsWith("%PDF-", System.Text.Encoding.Latin1.GetString(bytes[..5]));
    }
}
