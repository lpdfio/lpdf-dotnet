using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lpdf.Engine;
using Lpdf.Kit;
using Lpdf.Shared;

namespace Lpdf;

/// <summary>
/// Stateful lpdf renderer.
/// Create via <see cref="L.Engine"/>; call <see cref="Render(string, RenderOptions?)"/>
/// or <see cref="Render(PdfDocument, RenderOptions?)"/> as many times as needed.
/// </summary>
public sealed class PdfEngine : IDisposable
{
    /// <summary>Bytes of entropy sent with a request that has a password: one 256-bit key's worth.</summary>
    private const int EntropyBytes = 32;

    private          string         _licenseKey = string.Empty;
    private readonly EngineOptions  _engineOpts;
    private readonly WasmRunner     _wasm;
    private readonly Dictionary<string, byte[]> _fonts  = new();
    private readonly Dictionary<string, byte[]> _images = new();
    private readonly Dictionary<string, byte[]> _files  = new();
    private readonly Dictionary<string, byte[]> _profiles = new();
    private readonly Dictionary<string, string> _markdownStyles = new();
    private          bool           _disposed;

    /// <param name="options">Engine-level options (e.g. <c>SrcFallback</c>, <c>Timeout</c>, <c>MaxMemoryMb</c>).</param>
    public PdfEngine(EngineOptions? options = null)
    {
        _engineOpts = options ?? new EngineOptions();
        _wasm       = new WasmRunner(_engineOpts.Timeout, _engineOpts.MaxMemoryMb);
    }

    /// <summary>An engine that runs <paramref name="wasm"/> in place of the engine's own, for the tests.</summary>
    internal PdfEngine(EngineOptions options, WasmRunner wasm)
    {
        _engineOpts = options;
        _wasm       = wasm;
    }

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>
    /// Set the license key and return <c>this</c> for fluent chaining.
    /// Pass an empty string to render in evaluation mode (produces a visible watermark).
    /// </summary>
    public PdfEngine SetLicenseKey(string key)
    {
        ThrowIfDisposed();
        _licenseKey = key ?? throw new ArgumentNullException(nameof(key));
        return this;
    }

    /// <summary>
    /// Ask the engine what a license key is: valid, expired, on a build released after its paid
    /// term, for another product, and which license and key it is.
    /// </summary>
    /// <param name="key">
    /// The key to check, or <see langword="null"/> to check the one set on this engine.
    /// </param>
    /// <remarks>
    /// This is the engine's own verdict, reached by the same code a render runs — so
    /// <see cref="LicenseCheck.IsLicensed"/> means PDFs will come out without the attribution
    /// line here. A key the portal considers perfectly good still reads <c>unknown_key</c> in a
    /// build that does not trust the key it was signed with, which is the answer worth having.
    /// </remarks>
    public LicenseCheck CheckLicenseKey(string? key = null)
    {
        ThrowIfDisposed();
        var json = _wasm.CheckLicense(key ?? _licenseKey);
        return JsonSerializer.Deserialize<LicenseCheck>(json)
            ?? throw new InvalidOperationException("The engine returned no license report.");
    }

    /// <summary>
    /// Register raw TTF/OTF bytes for a font name referenced via <c>fonts src="…"</c>.
    /// Call before <see cref="Render(string, RenderOptions?)"/>. Returns <c>this</c>.
    /// </summary>
    public PdfEngine LoadFont(string name, byte[] bytes)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(bytes);
        _fonts[name] = bytes;
        return this;
    }

    /// <summary>
    /// Register raw image bytes (JPEG, PNG, WebP, GIF, TIFF, BMP or SVG) for an image name referenced via <c>&lt;img name="…"&gt;</c>.
    /// Call before <see cref="Render(string, RenderOptions?)"/>. Returns <c>this</c>.
    /// </summary>
    public PdfEngine LoadImage(string name, byte[] bytes)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(bytes);
        _images[name] = bytes;
        return this;
    }

    /// <summary>
    /// Register the bytes of a file the document carries, for the <c>&lt;file&gt;</c> of its <c>&lt;attachments&gt;</c>
    /// whose <c>ref</c>, or with no ref whose name, is <paramref name="name"/>. The PDF carries them as they are.
    /// Call before <see cref="Render(string, RenderOptions?)"/>. Returns <c>this</c>.
    /// </summary>
    public PdfEngine LoadFile(string name, byte[] bytes)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(bytes);
        _files[name] = bytes;
        return this;
    }

    /// <summary>
    /// Register the bytes of an ICC color profile, for the <c>&lt;profile&gt;</c> of the document's <c>&lt;assets&gt;</c>
    /// whose <c>ref</c>, or with no ref whose name, is <paramref name="name"/>: the press profile a PDF/X document names
    /// in its output. Call before <see cref="Render(string, RenderOptions?)"/>. Returns <c>this</c>.
    /// </summary>
    public PdfEngine LoadProfile(string name, byte[] bytes)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(bytes);
        _profiles[name] = bytes;
        return this;
    }

    /// <summary>
    /// Register the text of a file of Markdown rules, the root of which is a <c>&lt;markdown-styles&gt;</c>, for the
    /// <c>src</c> that names it in <c>&lt;markdown-styles src="…"&gt;</c>. Call before
    /// <see cref="Render(string, RenderOptions?)"/>. Returns <c>this</c>.
    /// </summary>
    public PdfEngine LoadMarkdownStyles(string src, string text)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(src);
        ArgumentNullException.ThrowIfNull(text);
        _markdownStyles[src] = text;
        return this;
    }

    /// <summary>
    /// Render an lpdf XML string to PDF bytes, on the caller's thread. To render on another thread, write
    /// <c>await Task.Run(() =&gt; engine.Render(xml))</c>.
    /// </summary>
    /// <param name="xml">Full lpdf XML document string.</param>
    /// <param name="callOptions">Per-call options (data, timestamp, passwords).</param>
    /// <exception cref="EngineException">
    /// The engine refused the document, the render ran past <see cref="EngineOptions.Timeout"/> or needed more than
    /// <see cref="EngineOptions.MaxMemoryMb"/>, or the engine crashed.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <see cref="RenderOptions.Data"/> nests its objects and arrays more than 126 levels deep, or holds itself.
    /// </exception>
    public byte[] Render(string xml, RenderOptions? callOptions = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(xml);
        var fonts  = _fonts.Count > 0 ? (IReadOnlyDictionary<string, byte[]>)_fonts : null;
        var images = _images.Count > 0 ? (IReadOnlyDictionary<string, byte[]>)_images : null;
        var encryption = BuildEncryption(callOptions);
        var data       = BuildData(callOptions?.Data);
        var styles = _markdownStyles.Count > 0 ? _markdownStyles : null;
        return _wasm.RenderPdf(xml, _licenseKey, fonts, images,
            _engineOpts.SrcFallback, encryption, callOptions?.CreatedOn, data, styles, _files, _profiles);
    }

    /// <summary>
    /// Render a <see cref="PdfDocument"/> tree to PDF bytes, on the caller's thread. To render on another thread,
    /// write <c>await Task.Run(() =&gt; engine.Render(document))</c>.
    /// </summary>
    /// <param name="document">Document tree produced by <c>Pdf.Document(…)</c>.</param>
    /// <param name="callOptions">Per-call options (timestamp, passwords).</param>
    /// <exception cref="EngineException">
    /// The engine refused the document, the render ran past <see cref="EngineOptions.Timeout"/> or needed more than
    /// <see cref="EngineOptions.MaxMemoryMb"/>, or the engine crashed.
    /// </exception>
    public byte[] Render(PdfDocument document, RenderOptions? callOptions = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(document);
        var json = JsonSerializer.Serialize(document, DocumentJson.Options);
        var fonts  = _fonts.Count > 0 ? (IReadOnlyDictionary<string, byte[]>)_fonts : null;
        var images = _images.Count > 0 ? (IReadOnlyDictionary<string, byte[]>)_images : null;
        var encryption = BuildEncryption(callOptions);
        var styles = _markdownStyles.Count > 0 ? _markdownStyles : null;
        return _wasm.RenderTreePdf(json, _licenseKey, fonts, images,
            _engineOpts.SrcFallback, encryption, callOptions?.CreatedOn, styles, _files, _profiles);
    }

    /// <summary>
    /// Draw PNG images over the pages of an existing PDF, and return the PDF with them, on the caller's thread. Nothing
    /// is laid out: each image is drawn in its stamp's box, over the pages its <see cref="StampAttr.Page"/> names.
    /// </summary>
    /// <remarks>
    /// The output is the input, byte for byte, with an incremental update after it, so an owner password and its
    /// permissions stay. A signed file is an error unless <see cref="StampOptions.AllowSigned"/> is set: the bytes its
    /// signature covers stay, but Acrobat shows the signature as invalid, since the stamp changes a page after signing.
    /// A PDF/A file stays PDF/A. Without a license key each stamped page gets the attribution line in its top-right
    /// corner. A stamp covers what is under it and does not remove it: the text under an image can still be selected
    /// and found, so a stamp is not a redaction.
    /// </remarks>
    /// <param name="pdf">The bytes of the PDF to stamp.</param>
    /// <param name="stamps">The stamps, drawn in this order.</param>
    /// <param name="options">What the stamp does beyond its defaults, or <see langword="null"/> for none of it.</param>
    /// <exception cref="EngineException">
    /// The input is not a PDF, needs a password to open, is signed and <see cref="StampOptions.AllowSigned"/> is not
    /// set, or doesn't have a page a stamp names; an image is not a PNG or a stamp's options are wrong; or the stamp ran
    /// past <see cref="EngineOptions.Timeout"/> or needed more than <see cref="EngineOptions.MaxMemoryMb"/>, or the
    /// engine crashed.
    /// </exception>
    public byte[] Stamp(byte[] pdf, IEnumerable<StampAttr> stamps, StampOptions? options = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(pdf);
        ArgumentNullException.ThrowIfNull(stamps);
        return _wasm.Stamp(pdf, stamps.ToList(), options ?? new StampOptions(), _licenseKey);
    }

    /// <summary>
    /// Merge existing PDFs into one PDF made for printing, and return it, on the caller's thread. Nothing is laid out:
    /// each source page is drawn on a page of the size it has as a viewer shows it, in the order of the sources, with the
    /// annotations that print flattened from their stored appearances, so forms, links and bookmarks are gone and what
    /// prints is what the page looked like. Layers cross over, each on or off by default as it prints in its source. The
    /// output is made for printing, not for reading on screen, and its version is the highest among the sources'.
    /// </summary>
    /// <remarks>
    /// Each source opens without a password. Without a license key each merged page gets the attribution line in its
    /// top-right corner, with no link.
    /// </remarks>
    /// <param name="sources">The files to merge, in the order of their pages.</param>
    /// <param name="options">What the merge does beyond its defaults, or <see langword="null"/> for none of it.</param>
    /// <exception cref="EngineException">
    /// No file was given; a file is not a PDF, can't be read, or needs a password to open; a file's owner password
    /// restricts printing or copying and <see cref="MergeOptions.AllowRestricted"/> is not set; a file is signed and
    /// <see cref="MergeOptions.AllowSigned"/> is not set; a form field has a value and no stored appearance, which
    /// would print blank, or a value in a form that asks a viewer to redraw its fields (NeedAppearances), which may
    /// print out of date; or the merge ran past <see cref="EngineOptions.Timeout"/> or needed more than
    /// <see cref="EngineOptions.MaxMemoryMb"/>, or the engine crashed. The message of an error about a file names it.
    /// </exception>
    public byte[] Merge(IEnumerable<PdfSource> sources, MergeOptions? options = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(sources);
        return _wasm.Merge(sources.ToList(), options ?? new MergeOptions(), _licenseKey);
    }

    /// <summary>
    /// Split an existing PDF into a PDF for each page scope of <paramref name="pieces"/>, and return them in order, on
    /// the caller's thread. A scope is written as a stamp's <see cref="StampAttr.Page"/> is: <c>3</c>, <c>2-4</c>,
    /// <c>1,3,5-last</c>, <c>last</c>, <c>odd</c>, <c>even</c> or <c>each</c>. A piece holds its scope's pages in the
    /// file's order, each once, and pieces may share pages.
    /// </summary>
    /// <remarks>
    /// Each piece is made as <see cref="Merge"/> makes its pages: each page drawn as it looked, with the annotations that
    /// print flattened, so forms, links and bookmarks are gone. A piece holds only what its pages use, so one page of a
    /// long file comes out small. A split makes 10,000 pieces at most. Without a license key each page of each piece gets
    /// the attribution line in its top-right corner.
    /// </remarks>
    /// <param name="source">The file to split.</param>
    /// <param name="pieces">The page scope of each piece, in the order of the pieces.</param>
    /// <param name="options">What the split does beyond its defaults, or <see langword="null"/> for none of it.</param>
    /// <exception cref="EngineException">
    /// No piece was given, or more than 10,000; a scope can't be read or names a page the file doesn't have, or none; the
    /// file is not a PDF, can't be read, or needs a password to open; its owner password restricts printing or copying
    /// and <see cref="SplitOptions.AllowRestricted"/> is not set; it is signed and
    /// <see cref="SplitOptions.AllowSigned"/> is not set; a form field on a piece's page has a value and no stored
    /// appearance, which would print blank, or a value in a form that asks a viewer to redraw its fields
    /// (NeedAppearances), which may print out of date; or the split ran past <see cref="EngineOptions.Timeout"/> or
    /// needed more than <see cref="EngineOptions.MaxMemoryMb"/>, or the engine crashed. The message names the file, and
    /// the piece and its scope when it is about one: <c>contract.pdf: piece 2 (4-9): the PDF has no page 9: it has 5
    /// pages</c>.
    /// </exception>
    public IReadOnlyList<byte[]> Split(PdfSource source, IEnumerable<string> pieces, SplitOptions? options = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(pieces);
        return _wasm.Split(source, pieces.ToList(), null, options ?? new SplitOptions(), _licenseKey);
    }

    /// <summary>
    /// Split an existing PDF into pieces of <paramref name="pages"/> pages each, the last one shorter when they don't
    /// divide, and return them in order, on the caller's thread: <c>SplitEvery(source, 1)</c> is a PDF for each page. It
    /// makes and refuses pieces as <see cref="Split"/> does.
    /// </summary>
    /// <param name="source">The file to split.</param>
    /// <param name="pages">The pages of each piece, 1 or more.</param>
    /// <param name="options">What the split does beyond its defaults, or <see langword="null"/> for none of it.</param>
    /// <exception cref="EngineException">
    /// <paramref name="pages"/> is less than 1, or makes more than 10,000 pieces; the file is refused as
    /// <see cref="Split"/> refuses it; or the split ran past <see cref="EngineOptions.Timeout"/> or needed more than
    /// <see cref="EngineOptions.MaxMemoryMb"/>, or the engine crashed. A refusal's message names the file.
    /// </exception>
    public IReadOnlyList<byte[]> SplitEvery(PdfSource source, int pages, SplitOptions? options = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(source);
        return _wasm.Split(source, null, pages, options ?? new SplitOptions(), _licenseKey);
    }

    // ── Internals ─────────────────────────────────────────────────────────────

    /// <summary>
    /// The engine's answer to <c>extract_invoice_data</c> for the invoice of
    /// <see cref="LCrossIndustryInvoice.GeneratePdf(PdfEngine, string, GeneratePdfOptions)"/>, read under this engine's
    /// timeout and memory cap, which the caller set for the whole call.
    /// </summary>
    internal string ExtractInvoiceData(byte[] invoiceXml, string? invoiceMap)
    {
        ThrowIfDisposed();
        return _wasm.ExtractInvoiceData(invoiceXml, invoiceMap);
    }

    /// <summary><see cref="LCrossIndustryInvoice.GeneratePdf(PdfEngine, string, GeneratePdfOptions)"/>: a render of a template with an invoice.</summary>
    internal byte[] RenderInvoice(string template, byte[] invoiceXml, string? invoiceMap, string invoiceData, object? data, string createdOn)
    {
        ThrowIfDisposed();
        var fonts  = _fonts.Count > 0 ? (IReadOnlyDictionary<string, byte[]>)_fonts : null;
        var images = _images.Count > 0 ? (IReadOnlyDictionary<string, byte[]>)_images : null;
        var styles = _markdownStyles.Count > 0 ? _markdownStyles : null;
        return _wasm.RenderInvoicePdf(template, _licenseKey, fonts, images, _engineOpts.SrcFallback, createdOn,
            BuildData(data), invoiceXml, invoiceMap, invoiceData, styles, _files, _profiles);
    }

    /// <summary><see cref="LCrossIndustryInvoice.GeneratePdf(PdfEngine, PdfDocument, GeneratePdfOptions)"/>: a render of a document built in code with an invoice.</summary>
    internal byte[] RenderInvoice(PdfDocument document, byte[] invoiceXml, string createdOn)
    {
        ThrowIfDisposed();
        var json = JsonSerializer.Serialize(document, DocumentJson.Options);
        var fonts  = _fonts.Count > 0 ? (IReadOnlyDictionary<string, byte[]>)_fonts : null;
        var images = _images.Count > 0 ? (IReadOnlyDictionary<string, byte[]>)_images : null;
        var styles = _markdownStyles.Count > 0 ? _markdownStyles : null;
        return _wasm.RenderInvoiceTreePdf(json, _licenseKey, fonts, images, _engineOpts.SrcFallback, createdOn, invoiceXml,
            styles, _files, _profiles);
    }

    /// <summary>
    /// The passwords and <c>skip_encryption</c> of the render, as given, and with a password, entropy for AES-256:
    /// random bytes the engine does not make, from the operating system's secure generator, fresh for each render.
    /// </summary>
    private static EncryptionRequest BuildEncryption(RenderOptions? options)
    {
        var hasPassword = options?.UserPassword is not null || options?.OwnerPassword is not null;
        var entropy = hasPassword ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(EntropyBytes)) : null;
        return new EncryptionRequest(options?.UserPassword, options?.OwnerPassword, options?.SkipEncryption ?? false, entropy);
    }

    /// <summary>The data of a render as the request carries it, nested <see cref="DataJson.MaxDepth"/> levels at most.</summary>
    /// <exception cref="ArgumentException">The data nests deeper than the engine reads, or holds itself.</exception>
    private static JsonNode? BuildData(object? data)
    {
        if (data is null) return null;
        try
        {
            // The serializer refuses a value inside the level past the data's, and reading it back refuses an object or
            // an array that opens there: an empty one, or one of data given as a JsonNode or a JsonElement.
            return JsonNode.Parse(JsonSerializer.Serialize(data, DataJson.Options), documentOptions: DataJson.Read);
        }
        catch (JsonException e)
        {
            throw new ArgumentException(
                $"The data nests its objects and arrays more than {DataJson.MaxDepth} levels deep, past what the " +
                "engine reads, or holds itself.", nameof(RenderOptions.Data), e);
        }
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(_disposed, this);

    /// <summary>Releases the WASM runtime resources held by this engine.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wasm.Dispose();
    }
}
