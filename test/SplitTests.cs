using System.Text;
using System.Text.RegularExpressions;
using Lpdf.Engine;
using Xunit;

namespace Lpdf.Tests;

/// <summary>Split: an existing PDF cut into pieces, each a PDF made for printing, through the engine's <c>split</c> request.</summary>
public class SplitTests
{
    /// <summary>A PDF of <paramref name="pages"/> pages, rendered by the engine with the <c>output</c> and the options given.</summary>
    private static byte[] Pdf(int pages = 1, string output = "", RenderOptions? options = null)
    {
        var sections = string.Concat(Enumerable.Range(1, pages).Select(i => $"<section><layout><text>Page {i}</text></layout></section>"));
        using var engine = L.Engine();
        return engine.Render($"<lpdf version=\"1\"><document>{output}{sections}</document></lpdf>", options);
    }

    /// <summary>The text of a piece, which writes its page objects uncompressed.</summary>
    private static string Text(byte[] pdf) => Encoding.Latin1.GetString(pdf);

    /// <summary>How many pages a piece has: its page objects.</summary>
    private static int PageCount(byte[] pdf) => Regex.Matches(Text(pdf), @"/Type\s*/Page(?![s\w])").Count;

    [Fact]
    public void A_split_returns_a_pdf_for_each_page_scope_in_order_with_the_pages_it_names()
    {
        using var engine = L.Engine();
        var pieces = engine.Split(new PdfSource { Name = "five.pdf", Pdf = Pdf(5) }, ["1", "2-4", "5-last", "odd"]);
        Assert.StartsWith("%PDF-", Text(pieces[0]));
        Assert.Equal(new[] { 1, 3, 1, 3 }, pieces.Select(PageCount));
    }

    [Fact]
    public void Split_every_cuts_a_piece_for_each_so_many_pages_the_last_one_shorter()
    {
        var five = new PdfSource { Name = "five.pdf", Pdf = Pdf(5) };
        using var engine = L.Engine();
        Assert.Equal(new[] { 2, 2, 1 }, engine.SplitEvery(five, 2).Select(PageCount));
        Assert.Equal(new[] { 1, 1, 1, 1, 1 }, engine.SplitEvery(five, 1).Select(PageCount));
    }

    [Fact]
    public void A_page_the_pdf_does_not_have_is_an_engine_error_that_names_the_file_and_the_piece()
    {
        using var engine = L.Engine();
        var error = Assert.Throws<EngineException>(() => engine.Split(new PdfSource { Name = "contract.pdf", Pdf = Pdf(5) }, ["1-3", "4-9"]));
        Assert.Equal("contract.pdf: piece 2 (4-9): the PDF has no page 9: it has 5 pages", error.Message);
    }

    [Fact]
    public void A_file_whose_owner_restricts_printing_is_refused_unless_allow_restricted_is_set()
    {
        var limited = new PdfSource
        {
            Name = "limited.pdf",
            Pdf = Pdf(2, "<output encrypt=\"aes-256\" allow=\"print\"/>", new RenderOptions { OwnerPassword = "owner" }),
        };
        using var engine = L.Engine();
        var error = Assert.Throws<EngineException>(() => engine.SplitEvery(limited, 1));
        Assert.Equal(
            "limited.pdf: the owner restricts printing or copying: set the allow-restricted option to split it anyway",
            error.Message);

        var pieces = engine.SplitEvery(limited, 1, new SplitOptions { AllowRestricted = true });
        Assert.Equal(new[] { 1, 1 }, pieces.Select(PageCount));
        Assert.All(pieces, piece => Assert.DoesNotContain("/Encrypt", Text(piece)));
    }

    [Fact]
    public void A_signed_file_is_refused_unless_allow_signed_is_set()
    {
        var signed = new PdfSource { Name = "signed.pdf", Pdf = StampTests.CertifiedPdf() };
        using var engine = L.Engine();
        var error = Assert.Throws<EngineException>(() => engine.Split(signed, ["1"]));
        Assert.StartsWith("signed.pdf: the file is signed", error.Message);
        Assert.EndsWith("set the allow-signed option to split it without the signature", error.Message);

        Assert.Equal(new[] { 1 }, engine.Split(signed, ["1"], new SplitOptions { AllowSigned = true }).Select(PageCount));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_count_of_pages_under_1_is_an_engine_error_that_names_the_file(int pages)
    {
        using var engine = L.Engine();
        var error = Assert.Throws<EngineException>(() => engine.SplitEvery(new PdfSource { Name = "one.pdf", Pdf = Pdf() }, pages));
        Assert.Equal($"one.pdf: a piece holds a whole number of pages, 1 or more, not {pages}", error.Message);
    }

    [Fact]
    public void No_pieces_is_an_engine_error()
    {
        using var engine = L.Engine();
        var error = Assert.Throws<EngineException>(() => engine.Split(new PdfSource { Name = "one.pdf", Pdf = Pdf() }, []));
        Assert.Equal("one.pdf: no pieces were given: give split at least one page scope", error.Message);
    }

    [Fact]
    public void A_source_or_pieces_that_are_null_are_an_argument_error()
    {
        using var engine = L.Engine();
        var one = new PdfSource { Name = "one.pdf", Pdf = Pdf() };
        Assert.Throws<ArgumentNullException>(() => engine.Split(null!, ["1"]));
        Assert.Throws<ArgumentNullException>(() => engine.Split(one, null!));
        Assert.Throws<ArgumentNullException>(() => engine.SplitEvery(null!, 1));
        var error = Assert.Throws<ArgumentException>(() => engine.Split(new PdfSource { Name = "a.pdf", Pdf = null! }, ["1"]));
        Assert.StartsWith("the source (a.pdf): Pdf must be the PDF's bytes.", error.Message);
        error = Assert.Throws<ArgumentException>(() => engine.Split(one, ["1", null!]));
        Assert.StartsWith("piece 2 is null: give it a page scope, such as \"2-4\".", error.Message);
    }
}
