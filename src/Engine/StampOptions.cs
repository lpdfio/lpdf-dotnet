namespace Lpdf.Engine;

/// <summary>What <see cref="PdfEngine.Stamp"/> does beyond its defaults. Each option is off by default.</summary>
public sealed record StampOptions
{
    /// <summary>
    /// Stamp a file that is signed. The bytes its signature covers stay as they were, but Acrobat shows the signature
    /// as invalid, since the stamp changes a page after signing. Without it, a signed file is an error.
    /// </summary>
    public bool AllowSigned { get; init; }
}
