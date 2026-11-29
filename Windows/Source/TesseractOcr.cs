using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenLingo
{
    internal sealed class TesseractOcr : IScreenOcr
    {
        private const int TextLine = 2;
        private const int SparseText = 11;
        private readonly string dataDirectory, runtimeDirectory, languages;
        private IntPtr module, leptonica, api;
        private Release deleteApi, clear, deleteIterator, deleteText;
        private SetMode pageSegmentation;
        private SetImage setImage;
        private Recognize recognize;
        private ReadPointer iteratorFor, pageIteratorFor;
        private ReadLevel getText;
        private Next next;
        private Box getBox;
        private byte[] previousPixels;
        private Rectangle previousArea;
        private Size previousSize;
        private ScreenLine[] previousLines;

        internal TesseractOcr(string dataDirectory, string runtimeDirectory, IEnumerable<OcrModel> models)
        {
            this.dataDirectory = dataDirectory;
            this.runtimeDirectory = runtimeDirectory;
            languages = string.Join("+", models.Select(model => model.Code));
        }

        public Task<ScreenLine[]> RecognizeAsync(Bitmap bitmap, Rectangle area, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (api == IntPtr.Zero) Initialize();
            Size size = ScreenReader.LimitSize(bitmap.Size, 2000);
            using (var resized = size != bitmap.Size ? ScreenReader.Resize(bitmap, size) : null)
                return Task.FromResult(ReadLines(resized ?? bitmap, area, token));
        }

        private void Initialize()
        {
            try
            {
                leptonica = LoadLibraryEx(Path.Combine(runtimeDirectory, "leptonica-1.82.0.dll"), IntPtr.Zero, 0x1100);
                module = LoadLibraryEx(Path.Combine(runtimeDirectory, "tesseract50.dll"), IntPtr.Zero, 0x1100);
                if (module == IntPtr.Zero || leptonica == IntPtr.Zero)
                    throw new InvalidOperationException("Tesseract could not load. Install the Microsoft Visual C++ x64 Redistributable and reopen ScreenLingo.");

                var create = Bind<Create>("TessBaseAPICreate");
                var initialize = Bind<Init>("TessBaseAPIInit2");
                deleteApi = Bind<Release>("TessBaseAPIDelete");
                clear = Bind<Release>("TessBaseAPIClear");
                deleteIterator = Bind<Release>("TessResultIteratorDelete");
                deleteText = Bind<Release>("TessDeleteText");
                setImage = Bind<SetImage>("TessBaseAPISetImage");
                pageSegmentation = Bind<SetMode>("TessBaseAPISetPageSegMode");
                recognize = Bind<Recognize>("TessBaseAPIRecognize");
                iteratorFor = Bind<ReadPointer>("TessBaseAPIGetIterator");
                pageIteratorFor = Bind<ReadPointer>("TessResultIteratorGetPageIterator");
                next = Bind<Next>("TessResultIteratorNext");
                getText = Bind<ReadLevel>("TessResultIteratorGetUTF8Text");
                getBox = Bind<Box>("TessPageIteratorBoundingBox");
                api = create();
                if (api == IntPtr.Zero || initialize(api, dataDirectory, languages, 1) != 0)
                    throw new InvalidOperationException("Tesseract could not load the selected models. Reapply your selection in OCR models.");
                pageSegmentation(api, SparseText);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private ScreenLine[] ReadLines(Bitmap bitmap, Rectangle area, CancellationToken token)
        {
            var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            IntPtr iterator = IntPtr.Zero;
            try
            {
                int bytes = data.Stride > 0 ? checked(data.Stride * bitmap.Height) : 0;
                if (bytes > 0 && previousLines != null && previousArea == area && previousSize == bitmap.Size)
                {
                    var pinned = GCHandle.Alloc(previousPixels, GCHandleType.Pinned);
                    try
                    {
                        if (previousPixels.Length == bytes && memcmp(data.Scan0, pinned.AddrOfPinnedObject(), (UIntPtr)bytes) == 0)
                            return previousLines;
                    }
                    finally { pinned.Free(); }
                }
                previousLines = null;
                // The BGRA capture's byte order is adequate for Tesseract's luminance conversion.
                setImage(api, data.Scan0, bitmap.Width, bitmap.Height, 4, data.Stride);
                if (recognize(api, IntPtr.Zero) != 0) throw new InvalidOperationException("Tesseract could not recognize this capture.");
                iterator = iteratorFor(api);
                if (iterator == IntPtr.Zero) return new ScreenLine[0];
                IntPtr page = pageIteratorFor(iterator);
                if (page == IntPtr.Zero) return new ScreenLine[0];

                var lines = new List<ScreenLine>();
                do
                {
                    token.ThrowIfCancellationRequested();
                    int left, top, right, bottom;
                    if (getBox(page, TextLine, out left, out top, out right, out bottom) == 0) continue;
                    IntPtr value = getText(iterator, TextLine);
                    if (value == IntPtr.Zero) continue;
                    string text;
                    try { text = ReadUtf8(value).Trim(); }
                    finally { deleteText(value); }
                    if (!text.Any(char.IsLetter)) continue;
                    Rectangle bounds = ScreenReader.MapBounds(left, top, right, bottom, area, bitmap.Size);
                    if (bounds.Width > 0 && bounds.Height > 0) lines.Add(new ScreenLine(text, bounds));
                }
                while (next(iterator, TextLine) != 0);
                ScreenLine[] result = lines.ToArray();
                if (bytes > 0)
                {
                    if (previousPixels == null || previousPixels.Length != bytes) previousPixels = new byte[bytes];
                    Marshal.Copy(data.Scan0, previousPixels, 0, bytes);
                    previousArea = area;
                    previousSize = bitmap.Size;
                    previousLines = result;
                }
                return result;
            }
            finally
            {
                if (iterator != IntPtr.Zero) deleteIterator(iterator);
                clear(api);
                bitmap.UnlockBits(data);
            }
        }

        private T Bind<T>(string name) where T : class
        {
            IntPtr address = GetProcAddress(module, name);
            if (address == IntPtr.Zero) throw new InvalidOperationException("The Tesseract runtime is missing " + name + ".");
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }

        private static string ReadUtf8(IntPtr address)
        {
            int length = 0;
            while (length < 32768 && Marshal.ReadByte(address, length) != 0) length++;
            byte[] buffer = new byte[length];
            Marshal.Copy(address, buffer, 0, length);
            return Encoding.UTF8.GetString(buffer);
        }

        public void Dispose()
        {
            if (api != IntPtr.Zero) deleteApi(api);
            if (module != IntPtr.Zero) FreeLibrary(module);
            if (leptonica != IntPtr.Zero) FreeLibrary(leptonica);
            api = module = leptonica = IntPtr.Zero;
            previousPixels = null;
            previousLines = null;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Create();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Init(IntPtr api,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPStr)] string languages, int mode);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Release(IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetMode(IntPtr api, int mode);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetImage(IntPtr api, IntPtr bytes, int width, int height, int depth, int stride);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Recognize(IntPtr api, IntPtr monitor);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr ReadPointer(IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr ReadLevel(IntPtr iterator, int level);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Next(IntPtr iterator, int level);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Box(IntPtr iterator, int level, out int l, out int t, out int r, out int b);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)] private static extern IntPtr GetProcAddress(IntPtr library, string name);
        [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr library);
        [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int memcmp(IntPtr left, IntPtr right, UIntPtr bytes);
    }
}
