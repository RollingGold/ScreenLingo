using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenLingo
{
    internal sealed class OcrModel
    {
        internal readonly string Code, TranslationCode, Name;
        internal readonly bool Starter;

        internal OcrModel(string[] fields)
        {
            Code = fields[0];
            TranslationCode = fields[1];
            Name = fields[2];
            Starter = fields[3] == "1";
        }
    }

    internal sealed class OcrModels : IDisposable
    {
        internal const string Revision = "923915d4ced2a7235221788285785a29c4a42d4a";
        private const string PackageUrl = "https://api.nuget.org/v3-flatcontainer/tesseract/5.2.0/tesseract.5.2.0.nupkg";
        private static readonly string[] Dlls = { "leptonica-1.82.0.dll", "tesseract50.dll" };
        private readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        private readonly string root;
        internal readonly OcrModel[] Catalog;

        internal OcrModels()
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScreenLingo", "tesseract-5");
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ScreenLingo.OcrModels"))
            using (var reader = new StreamReader(stream))
            {
                var models = new List<OcrModel>();
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string[] fields = line.Split('|');
                    if (fields.Length == 4) models.Add(new OcrModel(fields));
                }
                Catalog = models.ToArray();
            }
        }

        internal string DataDirectory { get { return Path.Combine(root, "tessdata"); } }
        internal string RuntimeDirectory { get { return Path.Combine(root, "windows-x64-5.2.0"); } }
        private string Preferences { get { return Path.Combine(root, "enabled.txt"); } }
        internal bool HasRuntime { get { return Dlls.All(name => ValidFile(Path.Combine(RuntimeDirectory, name))); } }
        internal bool HasModel(OcrModel model) { return ValidFile(Path.Combine(DataDirectory, model.Code + ".traineddata")); }

        internal OcrModel[] Enabled()
        {
            if (!File.Exists(Preferences)) return new OcrModel[0];
            try
            {
                var enabled = new HashSet<string>(File.ReadAllLines(Preferences), StringComparer.Ordinal);
                return Catalog.Where(model => enabled.Contains(model.Code) && HasModel(model)).ToArray();
            }
            catch (IOException) { return new OcrModel[0]; }
            catch (UnauthorizedAccessException) { return new OcrModel[0]; }
        }

        internal async Task PrepareAsync(OcrModel[] selected, IProgress<string> progress, CancellationToken token)
        {
            if (selected.Length == 0) throw new InvalidOperationException("Select at least one OCR language.");
            Directory.CreateDirectory(DataDirectory);
            if (!HasRuntime)
            {
                progress.Report("Downloading Tesseract for Windows…");
                await DownloadRuntime(token).ConfigureAwait(false);
            }
            for (int i = 0; i < selected.Length; i++)
            {
                var model = selected[i];
                if (HasModel(model)) continue;
                progress.Report("Downloading " + model.Name + " (" + (i + 1) + "/" + selected.Length + ")…");
                string file = model.Code + ".traineddata";
                string address = "https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/" + Revision + "/" + file;
                await DownloadFile(address, Path.Combine(DataDirectory, file), token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            using (var lines = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", selected.Select(model => model.Code)))))
                await SaveFile(lines, Preferences, false, null, token).ConfigureAwait(false);
        }

        private async Task<HttpResponseMessage> Fetch(string address, CancellationToken token)
        {
            var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                int status = (int)response.StatusCode;
                response.Dispose();
                throw new IOException("OCR download returned HTTP " + status + ". Try again.");
            }
            return response;
        }

        private async Task DownloadRuntime(CancellationToken token)
        {
            Directory.CreateDirectory(RuntimeDirectory);
            string package = Path.Combine(RuntimeDirectory, Guid.NewGuid().ToString("N") + ".nupkg");
            try
            {
                await DownloadFile(PackageUrl, package, token).ConfigureAwait(false);

                using (var archive = ZipFile.OpenRead(package))
                {
                    foreach (string name in Dlls)
                    {
                        var entry = archive.Entries.FirstOrDefault(item =>
                            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase) &&
                            item.FullName.Split('/').Any(part => part.Equals("x64", StringComparison.OrdinalIgnoreCase)
                                || part.Equals("win-x64", StringComparison.OrdinalIgnoreCase)));
                        if (entry == null) throw new IOException("The Tesseract package did not contain " + name + ".");
                        using (var stream = entry.Open())
                            await SaveFile(stream, Path.Combine(RuntimeDirectory, name), true, entry.Length, token).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                File.Delete(package);
            }
        }

        private async Task DownloadFile(string address, string destination, CancellationToken token)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(60));
                using (var response = await Fetch(address, deadline.Token).ConfigureAwait(false))
                using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    await SaveFile(input, destination, true, response.Content.Headers.ContentLength, deadline.Token).ConfigureAwait(false);
            }
        }

        private static async Task SaveFile(Stream input, string destination, bool binary, long? expectedLength, CancellationToken token)
        {
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                {
                    byte[] buffer = new byte[81920];
                    int count;
                    while ((count = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
                    {
                        if (output.Length + count > 64 * 1024 * 1024) throw new IOException("An OCR download was too large.");
                        await output.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
                    }
                }
                token.ThrowIfCancellationRequested();
                long length = new FileInfo(temporary).Length;
                if ((expectedLength.HasValue && length != expectedLength.Value) || (binary && length < 4096))
                    throw new IOException("An OCR download was incomplete. Try again.");
                if (File.Exists(destination))
                    File.Replace(temporary, destination, null);
                else
                {
                    try { File.Move(temporary, destination); }
                    catch (IOException)
                    {
                        if (!File.Exists(destination)) throw;
                        File.Replace(temporary, destination, null);
                    }
                }
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        private static bool ValidFile(string path)
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length >= 4096;
        }

        public void Dispose() { http.Dispose(); }
    }
}
