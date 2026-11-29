using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ScreenLingo
{
    internal sealed class Translator
    {
        private const string WebService = "https://translate.googleapis.com/translate_a/t?client=dict-chrome-ex";
        private const string CloudService = "https://translation.googleapis.com/language/translate/v2";
        private readonly HttpClient http;
        private readonly string apiKey;

        internal Translator(HttpClient http, string apiKey)
        {
            this.http = http;
            this.apiKey = apiKey;
        }

        internal static string SourceCode(string tag)
        {
            string[] parts = tag.ToLowerInvariant().Split('-');
            switch (parts[0])
            {
                case "zh":
                    return parts.Any(part => part == "hant" || part == "tw" || part == "hk" || part == "mo")
                        ? "zh-TW" : "zh-CN";
                case "he": return "iw";
                case "nb":
                case "nn": return "no";
                default: return parts[0];
            }
        }

        internal static string[] GetBatch(IEnumerable<string> texts)
        {
            var batch = new List<string>();
            int urlLength = 0;
            foreach (var text in texts.Distinct(StringComparer.Ordinal))
            {
                int length = Uri.EscapeDataString(text).Length + 3;
                if (length > 6000)
                    continue;
                if (batch.Count == 36 || urlLength + length > 6000)
                    break;
                batch.Add(text);
                urlLength += length;
            }
            return batch.ToArray();
        }

        internal async Task<string[]> TranslateAsync(string[] texts, string source, string target, CancellationToken token)
        {
            var lines = await TranslateLinesAsync(texts, source, target, token).ConfigureAwait(false);
            return lines.Select(line => line.Text).ToArray();
        }

        internal async Task<TranslatedLine[]> TranslateLinesAsync(string[] texts, string source, string target, CancellationToken token)
        {
            if (texts.Length == 0)
                return new TranslatedLine[0];

            var json = new JavaScriptSerializer();
            bool usesCloud = !string.IsNullOrWhiteSpace(apiKey);
            using (var request = usesCloud
                ? CloudRequest(texts, source, target, json)
                : WebRequest(texts, source, target))
            using (var response = await http.SendAsync(request, token).ConfigureAwait(false))
            {
                if ((int)response.StatusCode == 429)
                    throw new TranslationException("Translation service is busy. Retrying shortly.");
                if (!response.IsSuccessStatusCode)
                    throw new TranslationException(usesCloud
                        ? "Google Cloud returned HTTP " + (int)response.StatusCode + ". Check the API key and project."
                        : "Key-free translation returned HTTP " + (int)response.StatusCode + ". Check Service options.");

                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                TranslatedLine[] results;
                try
                {
                    var payload = json.DeserializeObject(body);
                    results = usesCloud ? ParseCloud(payload) : ParseWeb(payload);
                }
                catch (ArgumentException)
                {
                    throw new TranslationException("The translation service returned an unexpected response.");
                }
                catch (InvalidOperationException)
                {
                    throw new TranslationException("The translation service returned an unexpected response.");
                }
                catch (KeyNotFoundException)
                {
                    throw new TranslationException("The translation service returned an unexpected response.");
                }
                catch (InvalidCastException)
                {
                    throw new TranslationException("The translation service returned an unexpected response.");
                }
                if (results.Length != texts.Length || results.Any(line => string.IsNullOrWhiteSpace(line.Text)))
                    throw new TranslationException("The service did not return a translation for every line.");
                return results;
            }
        }

        internal async Task<string[]> TestConnectionAsync(CancellationToken token)
        {
            var sample = new[] { "Good morning", "Open the door" };
            string[] result = await TranslateAsync(sample, "en", "ja", token).ConfigureAwait(false);
            if (result.Where((text, i) => text == sample[i]).Any())
                throw new TranslationException("The service echoed the test text. Try again or use a Cloud key.");
            return result;
        }

        private HttpRequestMessage CloudRequest(string[] texts, string source, string target, JavaScriptSerializer json)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, CloudService);
            request.Headers.Add("X-Goog-Api-Key", apiKey);
            var fields = new Dictionary<string, object> { { "q", texts }, { "target", target }, { "format", "text" } };
            if (source != "auto")
                fields.Add("source", source);
            request.Content = new StringContent(json.Serialize(fields), Encoding.UTF8, "application/json");
            return request;
        }

        private static HttpRequestMessage WebRequest(string[] texts, string source, string target)
        {
            string url = WebService + "&sl=" + Uri.EscapeDataString(source) + "&tl=" + Uri.EscapeDataString(target);
            url += string.Concat(texts.Select(text => "&q=" + Uri.EscapeDataString(text)));
            return new HttpRequestMessage(HttpMethod.Get, url);
        }

        private static TranslatedLine[] ParseWeb(object payload)
        {
            return ((object[])payload ?? new object[0]).Select(item =>
            {
                var pair = item as object[];
                return new TranslatedLine((pair == null ? item : pair.FirstOrDefault()) as string,
                    pair == null ? null : pair.Skip(1).FirstOrDefault() as string);
            }).ToArray();
        }

        private static TranslatedLine[] ParseCloud(object payload)
        {
            var root = (Dictionary<string, object>)payload;
            var data = (Dictionary<string, object>)root["data"];
            var translations = (object[])data["translations"];
            return translations.Cast<Dictionary<string, object>>().Select(item =>
            {
                object detected;
                item.TryGetValue("detectedSourceLanguage", out detected);
                return new TranslatedLine(WebUtility.HtmlDecode((string)item["translatedText"]), detected as string);
            }).ToArray();
        }
    }

    internal sealed class TranslatedLine
    {
        internal readonly string Text;
        internal readonly string Language;

        internal TranslatedLine(string text, string language)
        {
            Text = text;
            Language = language;
        }
    }

    internal sealed class TranslationException : Exception
    {
        internal TranslationException(string message) : base(message) { }
    }
}
