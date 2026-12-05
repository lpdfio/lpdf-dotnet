namespace Lpdf.Engine;

/// <summary>
/// Thrown when the engine refuses a document, a stamp, an invoice or the file of a merge or a split, saying what to
/// change; a render, a stamp, a merge, a split or the reading of an invoice runs past its timeout or its memory cap; or
/// the engine crashes.
/// </summary>
public sealed class EngineException : Exception
{
    /// <summary>
    /// The message of a call that crashes the engine, the same in every SDK of Lpdf: a stamp, a merge or a split names
    /// itself and asks for its PDFs, and any other call is a render, which asks for the document.
    /// </summary>
    internal static string Crashed(string work)
    {
        var (what, files) = work switch
        {
            "stamp" or "split" => (work, "the PDF"),
            "merge" => (work, "the PDFs"),
            _ => ("render", "the document"),
        };
        return $"The engine crashed during the {what}. This is a bug in Lpdf, or the {what} ran out of memory before " +
            $"its cap stopped it: please report it with {files} at https://github.com/lpdfio/lpdf/issues.";
    }

    /// <summary>An engine error with the message the engine gave.</summary>
    public EngineException(string message) : base(message) { }

    internal EngineException(string message, Exception innerException) : base(message, innerException) { }
}
