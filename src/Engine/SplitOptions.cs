namespace Lpdf.Engine;

/// <summary>What <see cref="PdfEngine.Split"/> and <see cref="PdfEngine.SplitEvery"/> do beyond their defaults. Each option is off by default.</summary>
public sealed record SplitOptions
{
    /// <summary>
    /// Split a file that is signed. A signature covers the bytes of its own file, so it is lost in the pieces, and what
    /// it looked like still prints. Without it, a signed file is an error that names the file.
    /// </summary>
    public bool AllowSigned { get; init; }

    /// <summary>
    /// Split a file whose owner password restricts printing or copying, which opens without a password. Without it,
    /// such a file is an error that names the file.
    /// </summary>
    public bool AllowRestricted { get; init; }
}
