using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ScreenLingo
{
    internal sealed class CloudOcr : IScreenOcr
    {
        private readonly HttpClient http;
        private readonly string key;
        private byte[] previousImage;
        private Rectangle previousArea;
        private ScreenLine[] previousLines;

        internal CloudOcr(HttpClient http, string key)
        {
            this.http = http;
            this.key = key;
        }

        public void Dispose() { previousImage = null; previousLines = null; }

        public async Task<ScreenLine[]> RecognizeAsync(Bitmap bitmap, Rectangle area, CancellationToken token)
        {
            var size = ScreenReader.LimitSize(bitmap.Size, 2000);
            byte[] image;
            using (var resized = size != bitmap.Size ? ScreenReader.Resize(bitmap, size) : null)
            using (var stream = new MemoryStream())
            {
                (resized ?? bitmap).Save(stream, ImageFormat.Png);
                image = stream.ToArray();
            }
            if (previousArea == area && previousImage != null && image.SequenceEqual(previousImage))
                return previousLines;

            var json = new JavaScriptSerializer { MaxJsonLength = 14 * 1024 * 1024 };
            var body = new { requests = new[] { new {
                image = new { content = Convert.ToBase64String(image) },
                features = new[] { new { type = "DOCUMENT_TEXT_DETECTION" } }
            } } };
            using (var request = new HttpRequestMessage(HttpMethod.Post, "https://vision.googleapis.com/v1/images:annotate"))
            {
                request.Headers.Add("X-Goog-Api-Key", key);
                request.Content = new StringContent(json.Serialize(body), Encoding.UTF8, "application/json");
                using (var response = await http.SendAsync(request, token).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException("Cloud OCR returned HTTP " + (int)response.StatusCode + ". Check your Vision API key and project.");
                    string content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var lines = ParseResponse(json.DeserializeObject(content) as Dictionary<string, object>, area, size);
                    previousImage = image;
                    previousArea = area;
                    previousLines = lines;
                    return lines;
                }
            }
        }

        private static ScreenLine[] ParseResponse(Dictionary<string, object> root, Rectangle area, Size size)
        {
            var response = Children(root, "responses").FirstOrDefault();
            if (response == null || Get(response, "error") != null)
                throw new InvalidOperationException("Cloud OCR could not read the capture. Check the Vision API project or select a smaller area.");
            var annotation = Get(response, "fullTextAnnotation") as Dictionary<string, object>;
            var paragraphs = Children(annotation, "pages").SelectMany(page => Children(page, "blocks"))
                .SelectMany(block => Children(block, "paragraphs"));
            var lines = new List<ScreenLine>();
            foreach (var paragraph in paragraphs)
            {
                var text = new StringBuilder();
                var bounds = Rectangle.Empty;
                foreach (var word in Children(paragraph, "words"))
                {
                    var symbols = Children(word, "symbols").ToArray();
                    var firstBreak = BreakOf(symbols.FirstOrDefault());
                    if (Equals(Get(firstBreak, "isPrefix"), true))
                        AppendBreak(Get(firstBreak, "type") as string, lines, text, ref bounds);

                    var box = Get(word, "boundingBox") as Dictionary<string, object>;
                    var vertices = Children(box, "vertices").ToArray();
                    if (vertices.Length != 0)
                    {
                        var wordBox = ScreenReader.MapBounds(vertices.Min(p => Coordinate(p, "x")), vertices.Min(p => Coordinate(p, "y")),
                            vertices.Max(p => Coordinate(p, "x")), vertices.Max(p => Coordinate(p, "y")), area, size);
                        if (wordBox.Width > 0 && wordBox.Height > 0)
                            bounds = bounds.IsEmpty ? wordBox : Rectangle.Union(bounds, wordBox);
                    }
                    foreach (var symbol in symbols)
                    {
                        var separator = BreakOf(symbol);
                        text.Append(Get(symbol, "text") as string);
                        if (!Equals(Get(separator, "isPrefix"), true))
                            AppendBreak(Get(separator, "type") as string, lines, text, ref bounds);
                    }
                }
                AddLine(lines, text, ref bounds);
            }
            return lines.ToArray();
        }

        private static void AppendBreak(string kind, List<ScreenLine> lines, StringBuilder text, ref Rectangle bounds)
        {
            if (kind == "SPACE" || kind == "SURE_SPACE")
                text.Append(' ');
            if (kind == "HYPHEN")
                text.Append('-');
            if (kind == "HYPHEN" || kind == "EOL_SURE_SPACE" || kind == "LINE_BREAK")
                AddLine(lines, text, ref bounds);
        }

        private static void AddLine(List<ScreenLine> lines, StringBuilder text, ref Rectangle bounds)
        {
            string value = text.ToString().Trim();
            if (!bounds.IsEmpty && value.Any(char.IsLetter))
                lines.Add(new ScreenLine(value, bounds));
            text.Clear();
            bounds = Rectangle.Empty;
        }

        private static Dictionary<string, object> BreakOf(Dictionary<string, object> symbol)
        {
            var property = Get(symbol, "property") as Dictionary<string, object>;
            return Get(property, "detectedBreak") as Dictionary<string, object>;
        }

        private static object Get(Dictionary<string, object> item, string field)
        {
            object value;
            return item != null && item.TryGetValue(field, out value) ? value : null;
        }

        private static IEnumerable<Dictionary<string, object>> Children(Dictionary<string, object> item, string field)
        {
            var values = Get(item, field) as object[];
            return values == null ? Enumerable.Empty<Dictionary<string, object>>() : values.OfType<Dictionary<string, object>>();
        }

        private static int Coordinate(Dictionary<string, object> point, string axis)
        {
            return Convert.ToInt32(Get(point, axis));
        }
    }
}
