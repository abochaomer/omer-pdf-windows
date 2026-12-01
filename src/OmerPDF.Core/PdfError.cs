namespace OmerPDF.Core;

/// <summary>
/// Error codes raised by the rendering and editing engines. The engines never show text to the user:
/// the UI maps each code to a localised string (Err_&lt;Code&gt; in Strings.ar.xaml / Strings.en.xaml).
/// </summary>
public enum PdfError
{
    Unknown,
    FileNotFound,
    InvalidFormat,
    UnsupportedSecurity,
    PageLoadFailed,
    OpenFailed,
    KeepOnePage,
    PageNotFound,
    NothingToMerge,
    NoImages,
    InvalidSplitSize,
    EmptyPassword,
    ImageUnsupported,
    Internal,
}

/// <summary>Common shape of engine exceptions: a code plus optional arguments for the localised message.</summary>
public interface IPdfError
{
    PdfError Code { get; }
    object[] Args { get; }
}
