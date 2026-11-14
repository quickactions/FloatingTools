using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FloatingTools.App.Services.Pdf.Pdfium;

/// <summary>
/// The small part of the PDFium C API FloatingTools uses (bblanchon.PDFium.Win32 157.0.8086,
/// built without V8/XFA: no JavaScript engine is present). Signatures follow the package's
/// public headers. PDFium is not thread-safe: every call here is made on
/// <see cref="PdfiumThread"/> only, never on the WPF dispatcher.
/// </summary>
internal static unsafe partial class PdfiumNative
{
    private const string Library = "pdfium";

    public const int ErrSuccess = 0;
    public const int ErrUnknown = 1;
    public const int ErrFile = 2;
    public const int ErrFormat = 3;
    public const int ErrPassword = 4;
    public const int ErrSecurity = 5;
    public const int ErrPage = 6;

    public const int RenderAnnotations = 0x01; // FPDF_ANNOT: draw annotation appearances (no actions, no scripts)
    public const int BitmapBgra = 4;           // FPDFBitmap_BGRA
    public const int RenderToBeContinued = 1;
    public const int RenderDone = 2;
    public const int RenderFailed = 3;

    /// <summary>FPDF_FILEACCESS (fpdfview.h). <c>unsigned long</c> is 32-bit on Windows.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FileAccess
    {
        public uint FileLength;
        public delegate* unmanaged[Cdecl]<nint, uint, byte*, uint, int> GetBlock;
        public nint Param;
    }

    /// <summary>IFSDK_PAUSE (fpdf_progressive.h), version 1.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Pause
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<Pause*, int> NeedToPauseNow;
        public nint User;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RectF
    {
        public float Left;
        public float Top;
        public float Right;
        public float Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SizeF
    {
        public float Width;
        public float Height;
    }

    [LibraryImport(Library, EntryPoint = "FPDF_InitLibrary")]
    public static partial void InitLibrary();

    [LibraryImport(Library, EntryPoint = "FPDF_DestroyLibrary")]
    public static partial void DestroyLibrary();

    [LibraryImport(Library, EntryPoint = "FPDF_GetLastError")]
    public static partial uint GetLastError();

    [LibraryImport(Library, EntryPoint = "FPDF_LoadCustomDocument")]
    public static partial nint LoadCustomDocument(FileAccess* access, byte* password);

    [LibraryImport(Library, EntryPoint = "FPDF_CloseDocument")]
    public static partial void CloseDocument(nint document);

    [LibraryImport(Library, EntryPoint = "FPDF_GetPageCount")]
    public static partial int GetPageCount(nint document);

    [LibraryImport(Library, EntryPoint = "FPDF_GetPageSizeByIndexF")]
    public static partial int GetPageSizeByIndexF(nint document, int pageIndex, SizeF* size);

    [LibraryImport(Library, EntryPoint = "FPDF_LoadPage")]
    public static partial nint LoadPage(nint document, int pageIndex);

    [LibraryImport(Library, EntryPoint = "FPDF_ClosePage")]
    public static partial void ClosePage(nint page);

    [LibraryImport(Library, EntryPoint = "FPDF_GetPageWidthF")]
    public static partial float GetPageWidthF(nint page);

    [LibraryImport(Library, EntryPoint = "FPDF_GetPageHeightF")]
    public static partial float GetPageHeightF(nint page);

    [LibraryImport(Library, EntryPoint = "FPDFPage_GetRotation")]
    public static partial int GetPageRotation(nint page);

    [LibraryImport(Library, EntryPoint = "FPDFBitmap_CreateEx")]
    public static partial nint BitmapCreateEx(int width, int height, int format, void* firstScan, int stride);

    [LibraryImport(Library, EntryPoint = "FPDFBitmap_Destroy")]
    public static partial void BitmapDestroy(nint bitmap);

    [LibraryImport(Library, EntryPoint = "FPDFBitmap_FillRect")]
    public static partial int BitmapFillRect(nint bitmap, int left, int top, int width, int height, uint color);

    [LibraryImport(Library, EntryPoint = "FPDF_RenderPageBitmap_Start")]
    public static partial int RenderPageBitmapStart(nint bitmap, nint page, int startX, int startY, int sizeX, int sizeY,
        int rotate, int flags, Pause* pause);

    [LibraryImport(Library, EntryPoint = "FPDF_RenderPage_Continue")]
    public static partial int RenderPageContinue(nint page, Pause* pause);

    [LibraryImport(Library, EntryPoint = "FPDF_RenderPage_Close")]
    public static partial void RenderPageClose(nint page);

    [LibraryImport(Library, EntryPoint = "FPDF_PageToDevice")]
    public static partial int PageToDevice(nint page, int startX, int startY, int sizeX, int sizeY, int rotate,
        double pageX, double pageY, int* deviceX, int* deviceY);

    [LibraryImport(Library, EntryPoint = "FPDF_DeviceToPage")]
    public static partial int DeviceToPage(nint page, int startX, int startY, int sizeX, int sizeY, int rotate,
        int deviceX, int deviceY, double* pageX, double* pageY);

    [LibraryImport(Library, EntryPoint = "FPDFText_LoadPage")]
    public static partial nint TextLoadPage(nint page);

    [LibraryImport(Library, EntryPoint = "FPDFText_ClosePage")]
    public static partial void TextClosePage(nint textPage);

    [LibraryImport(Library, EntryPoint = "FPDFText_CountChars")]
    public static partial int TextCountChars(nint textPage);

    [LibraryImport(Library, EntryPoint = "FPDFText_GetUnicode")]
    public static partial uint TextGetUnicode(nint textPage, int index);

    [LibraryImport(Library, EntryPoint = "FPDFText_GetLooseCharBox")]
    public static partial int TextGetLooseCharBox(nint textPage, int index, RectF* rect);

    [LibraryImport(Library, EntryPoint = "FPDFText_CountRects")]
    public static partial int TextCountRects(nint textPage, int startIndex, int count);

    [LibraryImport(Library, EntryPoint = "FPDFText_GetRect")]
    public static partial int TextGetRect(nint textPage, int rectIndex, double* left, double* top, double* right, double* bottom);

    [LibraryImport(Library, EntryPoint = "FPDFText_GetCharIndexAtPos")]
    public static partial int TextGetCharIndexAtPos(nint textPage, double x, double y, double xTolerance, double yTolerance);

    /// <summary>The PDFium progressive renderer asks this between steps; non-zero pauses it.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int NeedToPauseNow(Pause* pause)
    {
        try
        {
            return GCHandle.FromIntPtr(pause->User).Target is PdfiumPauseState { IsCancellationRequested: true } ? 1 : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>PDFium reads the file on demand through this (a shared, read-only handle).</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int ReadBlock(nint param, uint position, byte* buffer, uint size)
    {
        try
        {
            if (GCHandle.FromIntPtr(param).Target is not PdfiumFileSource source) return 0;
            return source.Read(position, new Span<byte>(buffer, checked((int)size))) ? 1 : 0;
        }
        catch
        {
            return 0; // an exception must never cross into native code
        }
    }
}
