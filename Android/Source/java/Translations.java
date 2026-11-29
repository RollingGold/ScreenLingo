package com.slingo.screenlingo;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.MalformedURLException;
import java.net.SocketTimeoutException;
import java.net.URL;
import java.net.URLEncoder;
import java.net.UnknownHostException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import javax.net.ssl.SSLException;

final class Translations {
    private static final String[] WEB_HOSTS = { "clients5.google.com", "translate.googleapis.com" };
    private static final String WEB_PATH = "/translate_a/t";
    private static final int MAX_REDIRECTS = 2;
    private static final String CLOUD_URL = "https://translation.googleapis.com/language/translate/v2";
    private static final String[] SAMPLES = { "おはようございます", "Buenos días" };
    private final String target, cloudKey;
    private final MyMemory memory;
    private final String sourceHint;
    private String guidance;
    private final Transport transport;
    private final LinkedHashMap<String, String> cache = new LinkedHashMap<>();
    private int preferredWeb;

    interface Transport {
        String request(URL url, String key, String body) throws IOException;
    }

    Translations(String target, String key) {
        this(target, key, Translations::request);
    }

    Translations(String target, String key, Transport transport) {
        this(target, key, false, "", transport);
    }

    Translations(String target, String key, boolean useMemory, String sourceHint) {
        this(target, key, useMemory, sourceHint, Translations::request);
    }

    Translations(String target, String key, boolean useMemory, String sourceHint, Transport transport) {
        this.target = target;
        this.cloudKey = key == null ? "" : key.trim();
        this.transport = transport;
        this.memory = useMemory ? new MyMemory(transport) : null;
        this.sourceHint = MyMemory.tag(sourceHint);
    }

    void update(List<ScreenLine> lines) throws IOException {
        if (memory != null) {
            updateMemory(lines);
            return;
        }
        List<String> batch = new ArrayList<>();
        int used = 0;
        LinkedHashSet<String> unique = new LinkedHashSet<>();
        for (ScreenLine line : lines) unique.add(line.text);
        for (String text : unique) {
            if (cache.containsKey(text)) continue;
            int size = encode(text).length() + 3;
            if (size > 5000) continue;
            if (batch.size() >= 24 || used + size > 5000) break;
            batch.add(text);
            used += size;
        }
        if (batch.isEmpty()) return;

        List<String> result = fetch(batch);
        for (int i = 0; i < batch.size(); i++) {
            String text = result.get(i);
            cache.put(batch.get(i), text == null ? batch.get(i) : text);
        }
        trimCache();
    }

    private void updateMemory(List<ScreenLine> lines) throws IOException {
        int count = 0;
        boolean identified = false, oversize = false;
        for (ScreenLine line : lines) {
            String source = memorySource(line);
            if (source.isEmpty()) continue;
            identified = true;
            String key = cacheKey(line);
            if (cache.containsKey(key)) continue;
            String destination = MyMemory.tag(target);
            if (destination.isEmpty()) throw new MyMemory.Failure("Choose a supported MyMemory target language.", 0);
            if (source.equalsIgnoreCase(destination)) continue;
            if (!MyMemory.fits(line.text)) {
                oversize = true;
                continue;
            }
            cache.put(key, memory.translate(line.text, source, destination));
            if (++count >= 3) break;
        }
        trimCache();
        guidance = identified && count == 0 && oversize ? "Some lines exceed MyMemory’s 500-byte request limit."
            : !identified && !lines.isEmpty() ? "Set a source language in Service options for short or unfamiliar text." : null;
    }

    String guidance() { return guidance; }

    private void trimCache() {
        while (cache.size() > 500) cache.remove(cache.keySet().iterator().next());
    }

    private String memorySource(ScreenLine line) {
        return sourceHint.isEmpty() ? MyMemory.tag(line.source) : sourceHint;
    }

    private String cacheKey(ScreenLine line) {
        return memory == null ? line.text : memorySource(line) + "\n" + line.text;
    }

    String testConnection() throws IOException {
        if (memory != null) {
            if (SAMPLES[0].equals(memory.translate(SAMPLES[0], "ja", "en")))
                throw new MyMemory.Failure("MyMemory returned the sample without translating it.", 0);
            return "MyMemory translation works.";
        }
        List<String> results = fetch(Arrays.asList(SAMPLES));
        for (int i = 0; i < SAMPLES.length; i++) {
            String translated = results.get(i);
            if (translated == null || translated.equals(SAMPLES[i]))
                throw new ResponseFailure("Google returned the sample without translating it.");
        }
        return cloudKey.isEmpty() ? "Google web translation works." : "Google Cloud Translation works.";
    }

    List<String> fetch(List<String> batch) throws IOException {
        if (!cloudKey.isEmpty()) {
            try {
                JSONObject request = new JSONObject().put("q", new JSONArray(batch)).put("target", target).put("format", "text");
                String response = transport.request(new URL(CLOUD_URL), cloudKey, request.toString());
                return parseCloud(response, batch.size());
            } catch (JSONException error) {
                throw new ResponseFailure("Google Cloud returned an unreadable translation response.");
            }
        }

        try {
            return fetchWeb(preferredWeb, batch);
        } catch (IOException error) {
            if (!canTryOtherHost(error)) throw error;
            int alternate = (preferredWeb + 1) % WEB_HOSTS.length;
            List<String> results = fetchWeb(alternate, batch);
            preferredWeb = alternate;
            return results;
        }
    }

    private List<String> fetchWeb(int host, List<String> batch) throws IOException {
        StringBuilder url = new StringBuilder("https://").append(WEB_HOSTS[host])
            .append(WEB_PATH).append("?client=dict-chrome-ex&sl=auto&tl=").append(encode(target));
        for (String text : batch) url.append("&q=").append(encode(text));
        return parseWeb(transport.request(new URL(url.toString()), "", null), batch.size());
    }

    private static String encode(String text) throws IOException {
        return URLEncoder.encode(text, StandardCharsets.UTF_8.name()).replace("+", "%20");
    }

    private static boolean canTryOtherHost(IOException error) {
        if (error instanceof RedirectFailure) return ((RedirectFailure)error).canRetryEndpoint;
        if (error instanceof HttpFailure) {
            int status = ((HttpFailure)error).status;
            return status == 404 || status == 410 || status >= 500;
        }
        return !(error instanceof SSLException) && !Thread.currentThread().isInterrupted();
    }

    private static List<String> parseWeb(String body, int size) throws IOException {
        try {
            Object parsed = new org.json.JSONTokener(body).nextValue();
            if (parsed instanceof String && size == 1)
                return checkedResults(Arrays.asList(textValue(parsed)));
            if (!(parsed instanceof JSONArray)) throw new ResponseFailure("Google web returned an unexpected response.");
            JSONArray items = (JSONArray)parsed;
            // Single requests can return a direct [translation, language] pair.
            if (size == 1 && items.length() == 2 && items.opt(0) instanceof String &&
                items.opt(1) instanceof String && items.optString(1).matches("[a-zA-Z]{2,3}(-[a-zA-Z0-9]{2,8})*"))
                return checkedResults(Arrays.asList(textValue(items.opt(0))));
            if (items.length() != size) throw new ResponseFailure("Google web returned an incomplete translation batch.");
            List<String> values = new ArrayList<>();
            for (int i = 0; i < size; i++) {
                Object item = items.opt(i);
                values.add(textValue(item instanceof JSONArray ? ((JSONArray)item).opt(0) : item));
            }
            return checkedResults(values);
        } catch (JSONException error) {
            throw new ResponseFailure("Google web returned an unreadable translation response.");
        }
    }

    private static List<String> parseCloud(String body, int size) throws JSONException, IOException {
        JSONArray items = new JSONObject(body).getJSONObject("data").getJSONArray("translations");
        if (items.length() != size) throw new ResponseFailure("Google Cloud returned an incomplete translation batch.");
        List<String> values = new ArrayList<>();
        for (int i = 0; i < size; i++) values.add(textValue(items.getJSONObject(i).opt("translatedText")));
        return checkedResults(values);
    }

    private static String textValue(Object value) {
        return value instanceof String && !((String)value).trim().isEmpty() ? (String)value : null;
    }

    private static List<String> checkedResults(List<String> values) throws IOException {
        for (String value : values) if (value != null) return values;
        throw new ResponseFailure("Google returned no usable translations.");
    }

    static String request(URL address, String key, String json) throws IOException {
        Set<String> visited = new LinkedHashSet<>();
        int redirects = 0;
        while (visited.add(address.toExternalForm())) {
            HttpURLConnection connection = (HttpURLConnection)address.openConnection();
            connection.setInstanceFollowRedirects(false);
            connection.setRequestProperty("Accept", "application/json");
            connection.setConnectTimeout(5000);
            connection.setReadTimeout(6000);
            try {
                if (json != null) {
                    byte[] bytes = json.getBytes(StandardCharsets.UTF_8);
                    connection.setRequestMethod("POST");
                    connection.setRequestProperty("X-Goog-Api-Key", key);
                    connection.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                    connection.setDoOutput(true);
                    connection.setFixedLengthStreamingMode(bytes.length);
                    try (OutputStream output = connection.getOutputStream()) { output.write(bytes); }
                }
                int status = connection.getResponseCode();
                if (isRedirect(status)) {
                    if (address.getHost().equals(MyMemory.HOST))
                        throw new MyMemory.Failure("MyMemory redirected the request. Try another connection.", 60000);
                    if (json != null || !key.isEmpty())
                        throw new RedirectFailure("Google Cloud redirected the translation request. Check your Cloud project settings.", false);
                    if (redirects++ >= MAX_REDIRECTS) break;
                    address = translationRedirect(address, connection.getHeaderField("Location"));
                    continue;
                }
                if (status != 200)
                    throw new HttpFailure(status, json != null, retryAfter(connection.getHeaderField("Retry-After")));
                try (InputStream input = connection.getInputStream(); ByteArrayOutputStream output = new ByteArrayOutputStream()) {
                    byte[] buffer = new byte[4096];
                    int bytes;
                    while ((bytes = input.read(buffer)) != -1) {
                        if (output.size() + bytes > 1024 * 1024)
                            throw new ResponseFailure("Google returned an oversized translation response.");
                        output.write(buffer, 0, bytes);
                    }
                    return output.toString(StandardCharsets.UTF_8.name());
                }
            } finally {
                connection.disconnect();
            }
        }
        throw new RedirectFailure("Google web translation redirected repeatedly. Try again later or use a Cloud key.", true);
    }

    private static boolean isRedirect(int status) {
        return status == 301 || status == 302 || status == 303 || status == 307 || status == 308;
    }

    private static URL translationRedirect(URL original, String location) throws IOException {
        if (location == null || location.trim().isEmpty())
            throw new RedirectFailure("Google web translation returned a redirect without a destination.", true);
        URL destination;
        try {
            destination = new URL(original, location);
        } catch (MalformedURLException error) {
            throw new RedirectFailure("Google web translation returned an invalid redirect.", true);
        }
        String host = destination.getHost().toLowerCase(Locale.ROOT);
        String path = destination.getPath();
        if (host.equals("consent.google.com") || host.equals("accounts.google.com") ||
            (path.equals("/sorry") || path.startsWith("/sorry/")) &&
                (host.equals("www.google.com") || host.equals("translate.google.com") || Arrays.asList(WEB_HOSTS).contains(host)))
            throw new RedirectFailure("Google needs verification. Stop translation and choose MyMemory in Service options.", false);
        if (!destination.getProtocol().equalsIgnoreCase("https") || destination.getUserInfo() != null ||
            (destination.getPort() != -1 && destination.getPort() != 443) ||
            !(Arrays.asList(WEB_HOSTS).contains(host) || host.equals("translate.google.com")) || !WEB_PATH.equals(path))
            throw new RedirectFailure("Google web translation redirected outside its translation endpoint. Try Wi-Fi or use a Cloud key.", true);
        // Keep the original batch and language codes. Redirect parameters are never forwarded.
        return new URL(original, "https://" + host + WEB_PATH + "?" + original.getQuery());
    }

    private static long retryAfter(String header) {
        if (header == null) return 0;
        try {
            return Math.min(86400, Math.max(0, Long.parseLong(header.trim()))) * 1000;
        } catch (NumberFormatException ignored) {
            try {
                long at = java.time.ZonedDateTime.parse(header, java.time.format.DateTimeFormatter.RFC_1123_DATE_TIME)
                    .toInstant().toEpochMilli();
                return Math.max(0, Math.min(86400000, at - System.currentTimeMillis()));
            } catch (java.time.DateTimeException invalid) {
                return 0;
            }
        }
    }

    static String describe(IOException error) {
        if (error instanceof MyMemory.Failure) return error.getMessage();
        if (error instanceof HttpFailure || error instanceof ResponseFailure || error instanceof RedirectFailure)
            return error.getMessage();
        if (error instanceof UnknownHostException) return "Google translation DNS lookup failed. Try Wi-Fi or another network.";
        if (error instanceof SocketTimeoutException) return "Google translation timed out. Check your connection.";
        if (error instanceof SSLException) return "Could not establish a secure connection to Google.";
        return "Google translation connection failed. Try another network or open Service options.";
    }

    static long retryDelay(IOException error, int attempts) {
        long delay = Math.min(45000, 4000L << Math.min(attempts, 4));
        if (error instanceof MyMemory.Failure)
            return Math.max(delay, ((MyMemory.Failure)error).retryAfter);
        if (error instanceof RedirectFailure && !((RedirectFailure)error).canRetryEndpoint)
            return Math.max(60000, delay);
        if (error instanceof HttpFailure) {
            HttpFailure failure = (HttpFailure)error;
            if (failure.status == 429) delay = Math.max(30000, delay);
            if (failure.status == 401 || failure.status == 403) delay = Math.max(60000, delay);
            return Math.max(delay, failure.retryAfter);
        }
        return delay;
    }

    static final class HttpFailure extends IOException {
        final int status;
        final long retryAfter;
        HttpFailure(int status, boolean cloud, long retryAfter) {
            super(message(status, cloud));
            this.status = status;
            this.retryAfter = retryAfter;
        }
        private static String message(int status, boolean cloud) {
            String service = cloud ? "Google Cloud" : "Google web";
            if (status == 429) return service + " translation is rate-limited (HTTP 429).";
            if (status == 401 || status == 403) return service + " translation denied the request (HTTP " + status + "). "
                + (cloud ? "Check your API key and Google Cloud project." : "Try a Cloud key in Service options.");
            return service + " translation returned HTTP " + status + ".";
        }
    }

    private static final class ResponseFailure extends IOException {
        ResponseFailure(String message) { super(message); }
    }

    private static final class RedirectFailure extends IOException {
        final boolean canRetryEndpoint;
        RedirectFailure(String message, boolean canRetryEndpoint) {
            super(message);
            this.canRetryEndpoint = canRetryEndpoint;
        }
    }

    List<ScreenLine> captions(List<ScreenLine> lines) {
        List<ScreenLine> captions = new ArrayList<>();
        for (ScreenLine line : lines) {
            String value = cache.get(cacheKey(line));
            if (value != null && !value.equals(line.text)) captions.add(new ScreenLine(value, line.bounds));
        }
        return captions;
    }
}
