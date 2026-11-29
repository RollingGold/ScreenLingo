using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace ScreenLingo
{
    internal static class Verification
    {
        internal static int Run(string folder)
        {
            Directory.CreateDirectory(folder);
            var report = new List<string>();
            try
            {
                VerifyTranslation().GetAwaiter().GetResult();
                report.Add("PASS  Web and Cloud batch requests, response parsing, and rate-limit errors (simulated responses)");
                VerifyCloudOcr().GetAwaiter().GetResult();
                report.Add("PASS  Cloud OCR no-hint request, line boxes, and duplicate capture cache (simulated response)");
                using (var models = new OcrModels())
                {
                    Require(models.Catalog.Length > 70 && models.Catalog.Count(model => model.Starter) == 11
                        && models.Catalog.Any(model => model.Starter && model.Code == "ben"), "OCR model catalog");
                    report.Add("PASS  Shared OCR model catalog and starter models");
                    var fixtureModels = models.Catalog.Where(model => model.Code == "eng" || model.Code == "jpn").ToArray();
                    if (models.HasRuntime && fixtureModels.All(models.HasModel))
                    {
                        VerifyMultilingual(models, fixtureModels);
                        report.Add("PASS  Tesseract read Japanese and English in one capture");
                    }
                    else report.Add("SKIP  Tesseract image fixture requires the Windows runtime and English/Japanese models");
                }
                VerifyCapture(report, folder);
                using (var form = new MainForm())
                {
                    var sourcePicker = form.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<ComboBox>())
                        .Single(box => box.AccessibleName == "Text on screen language");
                    Require(sourcePicker.SelectedItem.ToString() == "Auto-detect", "Auto-detect is the default source");
                    form.Show();
                    form.Refresh();
                    Application.DoEvents();
                    using (var image = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                        image.Save(Path.Combine(folder, "controls.png"), ImageFormat.Png);
                    }
                }
                report.Add("PASS  Main controls initialize with Auto-detect, display choices, and target language data");
                File.WriteAllLines(Path.Combine(folder, "verification.txt"), report);
                return 0;
            }
            catch (Exception ex)
            {
                report.Add(ex.ToString());
                File.WriteAllLines(Path.Combine(folder, "verification.txt"), report);
                return 1;
            }
        }

        private static async Task VerifyTranslation()
        {
            var input = new[] { "Good morning", "Open the door" };
            Require(Translator.SourceCode("zh-Hant-TW") == "zh-TW" && Translator.SourceCode("en-US") == "en", "OCR language mapping");
            Require(Translator.GetBatch(new[] { "a", "a", new string('字', 1000), "b" }).SequenceEqual(new[] { "a", "b" }), "Batch bounds");
            using (var http = new HttpClient(new FixtureHandler(request =>
            {
                string uri = request.RequestUri.AbsoluteUri;
                Require(uri.Contains("&sl=en&tl=ja") && uri.Contains("&q=Good%20morning&q=Open%20the%20door"), "Web encoding");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[\"おはよう\",\"ドアを開けて\"]") };
            })))
            {
                var result = await new Translator(http, null).TranslateAsync(input, "en", "ja", CancellationToken.None).ConfigureAwait(false);
                Require(result.SequenceEqual(new[] { "おはよう", "ドアを開けて" }), "Web response matches the input order");
            }
            using (var http = new HttpClient(new FixtureHandler(request =>
            {
                Require(request.RequestUri.Query.Contains("&sl=auto&tl=en"), "Web source language auto-detection");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("[[\"Good morning\",\"ja\"],[\"Open the door\",\"hi\"]]")
                };
            })))
            {
                var result = await new Translator(http, null).TranslateLinesAsync(new[] { "おはよう", "दरवाजा खोलो" },
                    "auto", "en", CancellationToken.None).ConfigureAwait(false);
                Require(result.Select(line => line.Language).SequenceEqual(new[] { "ja", "hi" }),
                    "Source language is returned independently for every line");
            }
            using (var http = new HttpClient(new FixtureHandler(request =>
            {
                Require(request.Method == HttpMethod.Post && request.Headers.GetValues("X-Goog-Api-Key").Single() == "fixture",
                    "Cloud request and key");
                string data = request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                Require(data.Contains("\"target\":\"hi\"") && data.Contains("Open the door"), "Cloud batch data");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"data\":{\"translations\":[{\"translatedText\":\"सुप्रभात\"},{\"translatedText\":\"दरवाजा खोलो\"}]}}")
                };
            })))
            {
                var result = await new Translator(http, "fixture").TranslateAsync(input, "en", "hi", CancellationToken.None).ConfigureAwait(false);
                Require(result.SequenceEqual(new[] { "सुप्रभात", "दरवाजा खोलो" }), "Cloud response Unicode and order");
            }
            using (var http = new HttpClient(new FixtureHandler(request => new HttpResponseMessage((HttpStatusCode)429))))
            {
                try
                {
                    await new Translator(http, null).TranslateAsync(input, "en", "ja", CancellationToken.None).ConfigureAwait(false);
                    throw new InvalidOperationException("Rate limit should fail.");
                }
                catch (TranslationException ex)
                {
                    Require(ex.Message.Contains("busy"), "Rate-limit message");
                }
            }
        }

        private static async Task VerifyCloudOcr()
        {
            int requests = 0;
            var document = new { responses = new[] { new { fullTextAnnotation = new
            {
                pages = new[] { new { blocks = new[] { new { paragraphs = new[] { new { words = new[]
                {
                    new
                    {
                        boundingBox = new { vertices = new[] { new { x = 12, y = 10 }, new { x = 93, y = 30 } } },
                        symbols = new[] { new { text = "বাংলা", property = new { detectedBreak = new { type = "LINE_BREAK" } } } }
                    },
                    new
                    {
                        boundingBox = new { vertices = new[] { new { x = 12, y = 37 }, new { x = 85, y = 56 } } },
                        symbols = new[] { new { text = "Japanese", property = new { detectedBreak = new { type = "LINE_BREAK" } } } }
                    }
                } } } } } } }
            } } } };
            using (var http = new HttpClient(new FixtureHandler(request =>
            {
                requests++;
                string body = request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                Require(body.Contains("DOCUMENT_TEXT_DETECTION") && !body.Contains("languageHints"), "Cloud OCR detects without hints");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new JavaScriptSerializer().Serialize(document)) };
            })))
            using (var ocr = new CloudOcr(http, "fixture"))
            using (var bitmap = new Bitmap(110, 75, PixelFormat.Format32bppRgb))
            {
                var area = new Rectangle(-150, 60, 110, 75);
                var lines = await ocr.RecognizeAsync(bitmap, area, CancellationToken.None).ConfigureAwait(false);
                Require(lines.Length == 2 && lines[0].Text == "বাংলা" && lines[1].Text == "Japanese", "Cloud OCR returns independent lines");
                Require(lines[0].Bounds == Rectangle.FromLTRB(-138, 70, -57, 90), "Cloud OCR maps text to screen coordinates");
                await ocr.RecognizeAsync(bitmap, area, CancellationToken.None).ConfigureAwait(false);
                Require(requests == 1, "An unchanged cloud capture reuses OCR results");
            }
        }

        private static void VerifyMultilingual(OcrModels models, OcrModel[] selected)
        {
            var area = new Rectangle(-300, 100, 500, 155);
            using (var reader = new TesseractOcr(models.DataDirectory, models.RuntimeDirectory, selected))
            using (var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                using (var latin = new Font("Segoe UI", 28, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var japanese = new Font("Yu Gothic UI", 33, FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    graphics.Clear(Color.White);
                    graphics.DrawString("Open the lantern room", latin, Brushes.Black, 18, 16);
                    graphics.DrawString("こんにちは、世界", japanese, Brushes.Black, 18, 74);
                }
                var lines = reader.RecognizeAsync(bitmap, area, CancellationToken.None).GetAwaiter().GetResult();
                Require(lines.Any(line => line.Text.IndexOf("lantern", StringComparison.OrdinalIgnoreCase) >= 0
                    && area.Contains(line.Bounds)), "English text and screen coordinates");
                Require(lines.Any(line => line.Text.Any(ch => ch >= 0x3041 && ch <= 0x3096)
                    && area.Contains(line.Bounds)), "Japanese text and screen coordinates");
            }
        }

        private static void VerifyCapture(List<string> report, string folder)
        {
            var screen = Screen.PrimaryScreen.WorkingArea;
            const string input = "Open the lantern room";
            var area = new Rectangle(screen.X + 32, screen.Y + 56, 480, 170);
            using (var fixture = new Form
            {
                StartPosition = FormStartPosition.Manual, FormBorderStyle = FormBorderStyle.None, TopMost = true,
                AutoScaleMode = AutoScaleMode.None, Bounds = area, BackColor = Color.White, ShowInTaskbar = false
            })
            {
                fixture.Paint += (sender, args) =>
                {
                    using (var font = new Font("Segoe UI", 29, FontStyle.Regular, GraphicsUnit.Pixel))
                        args.Graphics.DrawString(input, font, Brushes.Black, 22, 53);
                };
                fixture.Show();
                fixture.Refresh();
                Application.DoEvents();
                var original = new Rectangle(22, 56, 310, 30);
                Point ink = Point.Empty;
                using (var frame = ScreenReader.Capture(area))
                {
                    for (int y = original.Top; y < original.Bottom && ink.IsEmpty; y++)
                        for (int x = original.Left; x < original.Right; x++)
                            if (frame.GetPixel(x, y).R < 40) { ink = new Point(x, y); break; }
                }
                Require(!ink.IsEmpty, "Live capture includes the text on the test window");
                var bounds = new Rectangle(original.Location, original.Size);
                bounds.Offset(area.Location);
                var line = new ScreenLine(input, bounds);
                var lines = new[] { line };
                report.Add("PASS  Real desktop capture over the app's fixture");

                using (var overlay = new Overlay())
                {
                    var translations = new Dictionary<string, string> { { line.Text, "ランタンの部屋を開ける" } };
                    overlay.Paint(area, lines, translations, Rectangle.Empty, "ja");
                    Application.DoEvents();
                    Require(Native.WindowBounds(overlay.Handle) == area, "Overlay matches the capture area's screen coordinates");
                    var point = new Point(line.Bounds.X + 6, line.Bounds.Y + 5);
                    Require(Native.WindowFromPoint(point) == fixture.Handle, "Clicks pass through to the underlying window");
                    using (var visibleWithOverlay = ScreenReader.Capture(area))
                    {
                        Require(visibleWithOverlay.GetPixel(ink.X, ink.Y).R < 40 &&
                            visibleWithOverlay.GetPixel(original.Left, original.Top - 1).R > 220,
                            "Screen reader sees the original under its own overlay");
                    }
                    Native.SetWindowDisplayAffinity(overlay.Handle, 0);
                    using (var image = CaptureWithLayers(area))
                    {
                        var captionBackground = image.GetPixel(line.Bounds.Left - area.Left, line.Bounds.Top - area.Top - 1);
                        Require(captionBackground.R < 80 && captionBackground.G < 80, "The overlay is visible at the original text position");
                        image.Save(Path.Combine(folder, "overlay.png"), ImageFormat.Png);
                    }
                    report.Add("PASS  Native overlay positioning, click-through, and capture exclusion");
                    overlay.Hide();
                }
            }
        }

        private static Bitmap CaptureWithLayers(Rectangle area)
        {
            var image = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
            using (var graphics = Graphics.FromImage(image))
            {
                IntPtr screen = Native.GetDC(IntPtr.Zero);
                IntPtr destination = graphics.GetHdc();
                bool captured;
                try
                {
                    captured = BitBlt(destination, 0, 0, area.Width, area.Height, screen, area.Left, area.Top, 0x40CC0020);
                }
                finally
                {
                    graphics.ReleaseHdc(destination);
                    Native.ReleaseDC(IntPtr.Zero, screen);
                }
                Require(captured, "Overlay screenshot");
            }
            return image;
        }

        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height,
            IntPtr src, int left, int top, uint mode);

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private sealed class FixtureHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> respond;
            internal FixtureHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) { this.respond = respond; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                return Task.FromResult(respond(request));
            }
        }
    }
}
