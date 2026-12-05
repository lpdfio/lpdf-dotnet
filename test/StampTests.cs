using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Lpdf.Engine;
using Xunit;

namespace Lpdf.Tests;

/// <summary>Stamps: PNG images drawn over the pages of an existing PDF, through the engine's <c>stamp</c> request.</summary>
public class StampTests
{
    /// <summary>A PNG chunk; the decoder doesn't check the CRC, which is left 0.</summary>
    private static byte[] Chunk(string tag, byte[] data)
    {
        var length = BitConverter.GetBytes(data.Length);
        if (BitConverter.IsLittleEndian) Array.Reverse(length);
        return [.. length, .. Encoding.ASCII.GetBytes(tag), .. data, 0, 0, 0, 0];
    }

    /// <summary>An RGB PNG of <paramref name="width"/> by <paramref name="height"/> pixels, all red.</summary>
    private static byte[] Png(int width, int height)
    {
        byte[] header = [0, 0, (byte)(width >> 8), (byte)width, 0, 0, (byte)(height >> 8), (byte)height, 8, 2, 0, 0, 0];
        var raw = new List<byte>();
        for (var y = 0; y < height; y++)
        {
            raw.Add(0);
            for (var x = 0; x < width; x++) raw.AddRange([200, 40, 40]);
        }
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal)) zlib.Write(raw.ToArray());
        return [
            .. Convert.FromHexString("89504e470d0a1a0a"), .. Chunk("IHDR", header), .. Chunk("IDAT", packed.ToArray()),
            .. Chunk("IEND", []),
        ];
    }

    /// <summary>A PDF of <paramref name="pages"/> pages, rendered by the engine.</summary>
    private static byte[] Pdf(int pages = 2)
    {
        var sections = string.Concat(Enumerable.Range(1, pages).Select(i => $"<section><layout><text>Page {i}</text></layout></section>"));
        using var engine = L.Engine();
        return engine.Render($"<lpdf version=\"1\"><document>{sections}</document></lpdf>");
    }

    /// <summary>
    /// A PDF of one blank page that is certified: its catalog's <c>/Perms</c> holds a <c>/DocMDP</c> signature, so the
    /// engine counts it as signed.
    /// </summary>
    internal static byte[] CertifiedPdf()
    {
        string[] objects = [
            "<< /Type /Catalog /Pages 2 0 R /Perms << /DocMDP << /Type /Sig >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
        ];
        var text = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(text.Length);
            text.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = text.Length;
        text.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) text.Append($"{offset:D10} 00000 n \n");
        text.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    /// <summary>The text of what a stamp appended to <paramref name="input"/>.</summary>
    private static string Update(byte[] input, byte[] output) => Encoding.Latin1.GetString(output, input.Length, output.Length - input.Length);

    [Fact]
    public void A_stamp_returns_the_input_with_an_update_after_it_that_draws_the_image()
    {
        var input = Pdf();
        using var engine = L.Engine();
        var output = engine.Stamp(input, [
            new StampAttr { Image = Png(60, 30), Page = "last", X = "72pt", Y = "72pt", Width = "144pt", Height = "36pt", Justify = "end" },
        ]);
        Assert.True(output.Length > input.Length);
        Assert.Equal(input, output[..input.Length]);
        Assert.Contains("/LpdfStamp0 Do", Update(input, output));
    }

    [Fact]
    public void An_image_given_to_several_stamps_is_embedded_once()
    {
        var input = Pdf(3);
        var seal = Png(40, 40);
        using var engine = L.Engine();
        var output = engine.Stamp(input, [
            new StampAttr { Image = seal, Page = "each", Anchor = "top-right", X = "-36pt", Y = "36pt", Width = "40pt", Height = "40pt" },
            new StampAttr { Image = seal, Page = "1", Anchor = "center", Width = "40pt", Height = "40pt", MaxGrow = 2 },
            new StampAttr { Image = Png(20, 10), Page = "2-3", X = "1in", Y = "1in", Width = "1in", Height = "1in" },
        ]);
        Assert.Equal(2, Regex.Matches(Update(input, output), @"/Subtype\s*/Image").Count);
    }

    [Fact]
    public void Without_a_license_key_each_stamped_page_gets_the_attribution_line_linked_to_lpdf_io()
    {
        var input = Pdf(1);
        using var engine = L.Engine();
        var output = engine.Stamp(input, [new StampAttr { Image = Png(10, 10), Page = "1", Anchor = "center", Width = "50pt", Height = "50pt" }]);
        Assert.Contains("(https://lpdf.io)", Update(input, output));
    }

    [Fact]
    public void A_page_the_pdf_does_not_have_and_a_box_with_no_position_are_engine_errors()
    {
        var input = Pdf(2);
        using var engine = L.Engine();
        var past = Assert.Throws<EngineException>(() => engine.Stamp(input, [
            new StampAttr { Image = Png(10, 10), Page = "3", X = "0pt", Y = "0pt", Width = "10pt", Height = "10pt" },
        ]));
        Assert.Equal("stamp 1: the PDF has no page 3: it has 2 pages", past.Message);
        var nowhere = Assert.Throws<EngineException>(() => engine.Stamp(input, [
            new StampAttr { Image = Png(10, 10), Page = "1", Width = "10pt", Height = "10pt" },
        ]));
        Assert.Equal("stamp 1: has no position: give it x and y, or an anchor", nowhere.Message);
        var jpeg = Assert.Throws<EngineException>(() => engine.Stamp(input, [
            new StampAttr { Image = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0], Page = "1", X = "0pt", Y = "0pt", Width = "10pt", Height = "10pt" },
        ]));
        Assert.Contains("the image is a JPEG, and a stamp takes a PNG", jpeg.Message);
    }

    [Fact]
    public void A_signed_pdf_is_an_engine_error_unless_allow_signed_is_set()
    {
        var input = CertifiedPdf();
        StampAttr[] stamps = [new StampAttr { Image = Png(10, 10), Page = "1", Anchor = "center", Width = "50pt", Height = "50pt" }];
        using var engine = L.Engine();
        var signed = Assert.Throws<EngineException>(() => engine.Stamp(input, stamps));
        Assert.Equal(
            "the PDF is signed, and Acrobat shows a signature as invalid once a stamp has changed a page after signing: "
                + "set the allow-signed option to stamp it anyway",
            signed.Message);
        var output = engine.Stamp(input, stamps, new StampOptions { AllowSigned = true });
        Assert.Equal(input, output[..input.Length]);
        Assert.Contains("/LpdfStamp0 Do", Update(input, output));
    }
}
