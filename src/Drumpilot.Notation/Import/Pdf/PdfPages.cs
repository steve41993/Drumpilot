using System.Runtime.InteropServices;
using System.Text;

namespace Drumpilot.Notation.Import.Pdf;

/// <summary>A page as a greyscale bitmap: one byte per pixel, 0 = black, 255 = white (#73).</summary>
public sealed class GreyBitmap(int width, int height, byte[] pixels)
{
    public int Width { get; } = width;
    public int Height { get; } = height;

    /// <summary>Row by row, <see cref="Width"/> bytes per row.</summary>
    public byte[] Pixels { get; } = pixels;

    public byte this[int x, int y] => Pixels[y * Width + x];
}

/// <summary>A run of text on a page: its characters, font size (points) and box in pixels of the page's bitmap.</summary>
public sealed record PdfText(string Text, double Size, double Left, double Top, double Right, double Bottom);

/// <summary>
/// A PDF opened with PDFium (#73): pages rendered to greyscale bitmaps, and their text with positions. PDFium is not thread-safe, so
/// every call takes one lock.
/// </summary>
public sealed partial class PdfPages : IDisposable
{
    private static readonly Lock Sync = new();
    private static bool _initialised;

    private readonly IntPtr _data;
    private IntPtr _document;

    /// <exception cref="FormatException">The bytes are not a PDF PDFium can open (damaged, or protected by a password).</exception>
    public PdfPages(byte[] data)
    {
        lock (Sync)
        {
            if (!_initialised)
            {
                Native.FPDF_InitLibrary();
                _initialised = true;
            }
            // PDFium reads the document from this memory while it is open.
            _data = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, _data, data.Length);
            _document = Native.FPDF_LoadMemDocument(_data, data.Length, null);
            if (_document == IntPtr.Zero)
            {
                var error = Native.FPDF_GetLastError();
                Marshal.FreeHGlobal(_data);
                throw new FormatException(error switch
                {
                    4 => "the PDF is protected by a password",
                    3 => "the file is not a PDF or is damaged",
                    _ => $"the PDF could not be opened (PDFium error {error})",
                });
            }
            PageCount = Native.FPDF_GetPageCount(_document);
        }
    }

    public int PageCount { get; }

    /// <summary>The document's title from its metadata, or null.</summary>
    public string? Title
    {
        get
        {
            lock (Sync)
            {
                var length = Native.FPDF_GetMetaText(_document, "Title", null, 0);
                if (length <= 2)
                    return null;
                var buffer = new byte[length];
                _ = Native.FPDF_GetMetaText(_document, "Title", buffer, length);
                return Encoding.Unicode.GetString(buffer, 0, (int)length - 2).Trim() is { Length: > 0 } title ? title : null;
            }
        }
    }

    /// <summary>The page's size in points (1/72 inch).</summary>
    public (double Width, double Height) Size(int page)
    {
        lock (Sync)
        {
            var handle = LoadPage(page);
            try
            {
                return (Native.FPDF_GetPageWidthF(handle), Native.FPDF_GetPageHeightF(handle));
            }
            finally
            {
                Native.FPDF_ClosePage(handle);
            }
        }
    }

    /// <summary>The page rendered on white at <paramref name="dpi"/>.</summary>
    public GreyBitmap Render(int page, double dpi)
    {
        lock (Sync)
        {
            var handle = LoadPage(page);
            try
            {
                var width = Math.Max(1, (int)Math.Round(Native.FPDF_GetPageWidthF(handle) * dpi / 72));
                var height = Math.Max(1, (int)Math.Round(Native.FPDF_GetPageHeightF(handle) * dpi / 72));
                var bitmap = Native.FPDFBitmap_Create(width, height, 0);
                if (bitmap == IntPtr.Zero)
                    throw new FormatException($"page {page + 1} is too large to read ({width} × {height} pixels)");
                try
                {
                    _ = Native.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                    Native.FPDF_RenderPageBitmap(bitmap, handle, 0, 0, width, height, 0, PrintingFlag);
                    var stride = Native.FPDFBitmap_GetStride(bitmap);
                    var bgrx = new byte[stride * height];
                    Marshal.Copy(Native.FPDFBitmap_GetBuffer(bitmap), bgrx, 0, bgrx.Length);
                    var grey = new byte[width * height];
                    for (var y = 0; y < height; y++)
                        for (int x = 0, i = y * stride; x < width; x++, i += 4)
                            grey[y * width + x] = (byte)((bgrx[i] * 29 + bgrx[i + 1] * 150 + bgrx[i + 2] * 77) >> 8);
                    return new GreyBitmap(width, height, grey);
                }
                finally
                {
                    Native.FPDFBitmap_Destroy(bitmap);
                }
            }
            finally
            {
                Native.FPDF_ClosePage(handle);
            }
        }
    }

    /// <summary>The page's text in runs of one font size and line, in reading order, with boxes in pixels at <paramref name="dpi"/>.</summary>
    public IReadOnlyList<PdfText> Text(int page, double dpi)
    {
        lock (Sync)
        {
            var handle = LoadPage(page);
            var text = Native.FPDFText_LoadPage(handle);
            try
            {
                var height = Native.FPDF_GetPageHeightF(handle);
                var scale = dpi / 72;
                var runs = new List<PdfText>();
                var current = new StringBuilder();
                double size = 0, left = 0, top = 0, right = 0, bottom = 0;
                void Flush()
                {
                    if (current.ToString().Trim() is { Length: > 0 } t)
                        runs.Add(new PdfText(t, size, left * scale, (height - top) * scale, right * scale, (height - bottom) * scale));
                    current.Clear();
                }
                var count = text == IntPtr.Zero ? 0 : Native.FPDFText_CountChars(text);
                for (var i = 0; i < count; i++)
                {
                    var c = Native.FPDFText_GetUnicode(text, i);
                    if (c is 0 or '\r' or '\n')
                    {
                        Flush();
                        continue;
                    }
                    var s = Native.FPDFText_GetFontSize(text, i);
                    double l = 0, r = 0, b = 0, t = 0;
                    var hasBox = Native.FPDFText_GetCharBox(text, i, ref l, ref r, ref b, ref t) != 0 && c != ' ';
                    // A new run at another font size or on another line.
                    if (current.Length > 0 && (Math.Abs(s - size) > 0.5 || hasBox && (b > top || t < bottom)))
                        Flush();
                    if (current.Length == 0)
                    {
                        if (c == ' ')
                            continue;
                        (size, left, top, right, bottom) = (s, l, t, r, b);
                    }
                    if (hasBox)
                        (left, right, bottom, top) = (Math.Min(left, l), Math.Max(right, r), Math.Min(bottom, b), Math.Max(top, t));
                    current.Append(char.ConvertFromUtf32((int)c));
                }
                Flush();
                return runs;
            }
            finally
            {
                if (text != IntPtr.Zero)
                    Native.FPDFText_ClosePage(text);
                Native.FPDF_ClosePage(handle);
            }
        }
    }

    public void Dispose()
    {
        lock (Sync)
        {
            if (_document == IntPtr.Zero)
                return;
            Native.FPDF_CloseDocument(_document);
            _document = IntPtr.Zero;
            Marshal.FreeHGlobal(_data);
        }
    }

    // Renders as for printing: annotations' print appearance, no screen-only elements.
    private const int PrintingFlag = 0x800;

    private IntPtr LoadPage(int page)
    {
        ObjectDisposedException.ThrowIf(_document == IntPtr.Zero, this);
        var handle = Native.FPDF_LoadPage(_document, page);
        return handle != IntPtr.Zero ? handle : throw new FormatException($"page {page + 1} could not be read");
    }

    private static partial class Native
    {
        private const string Lib = "pdfium";

        [LibraryImport(Lib)]
        public static partial void FPDF_InitLibrary();

        [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
        public static partial IntPtr FPDF_LoadMemDocument(IntPtr data, int size, string? password);

        [LibraryImport(Lib)]
        public static partial uint FPDF_GetLastError();

        [LibraryImport(Lib)]
        public static partial int FPDF_GetPageCount(IntPtr document);

        [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
        public static partial uint FPDF_GetMetaText(IntPtr document, string tag, [Out] byte[]? buffer, uint length);

        [LibraryImport(Lib)]
        public static partial IntPtr FPDF_LoadPage(IntPtr document, int index);

        [LibraryImport(Lib)]
        public static partial float FPDF_GetPageWidthF(IntPtr page);

        [LibraryImport(Lib)]
        public static partial float FPDF_GetPageHeightF(IntPtr page);

        [LibraryImport(Lib)]
        public static partial void FPDF_ClosePage(IntPtr page);

        [LibraryImport(Lib)]
        public static partial void FPDF_CloseDocument(IntPtr document);

        [LibraryImport(Lib)]
        public static partial IntPtr FPDFBitmap_Create(int width, int height, int alpha);

        [LibraryImport(Lib)]
        public static partial int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

        [LibraryImport(Lib)]
        public static partial void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int x, int y, int width, int height, int rotate, int flags);

        [LibraryImport(Lib)]
        public static partial IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);

        [LibraryImport(Lib)]
        public static partial int FPDFBitmap_GetStride(IntPtr bitmap);

        [LibraryImport(Lib)]
        public static partial void FPDFBitmap_Destroy(IntPtr bitmap);

        [LibraryImport(Lib)]
        public static partial IntPtr FPDFText_LoadPage(IntPtr page);

        [LibraryImport(Lib)]
        public static partial void FPDFText_ClosePage(IntPtr text);

        [LibraryImport(Lib)]
        public static partial int FPDFText_CountChars(IntPtr text);

        [LibraryImport(Lib)]
        public static partial uint FPDFText_GetUnicode(IntPtr text, int index);

        [LibraryImport(Lib)]
        public static partial double FPDFText_GetFontSize(IntPtr text, int index);

        [LibraryImport(Lib)]
        public static partial int FPDFText_GetCharBox(IntPtr text, int index, ref double left, ref double right, ref double bottom, ref double top);
    }
}
