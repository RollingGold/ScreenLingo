package com.slingo.screenlingo;

import org.json.JSONException;
import org.json.JSONObject;

import java.io.IOException;
import java.net.SocketTimeoutException;
import java.net.URL;
import java.net.URLEncoder;
import java.net.UnknownHostException;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import javax.net.ssl.SSLException;

final class MyMemory {
    static final String HOST = "api.mymemory.translated.net";
    private final Translations.Transport transport;

    MyMemory(Translations.Transport transport) { this.transport = transport; }

    static String tag(String source) {
        if (source == null || !source.matches("[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*")) return "";
        String normalized = Locale.forLanguageTag(source).toLanguageTag();
        return "und".equals(normalized) ? "" : normalized;
    }

    static boolean fits(String text) { return text.getBytes(StandardCharsets.UTF_8).length <= 500; }

    String translate(String text, String source, String target) throws IOException {
        if (!fits(text)) throw new Failure("MyMemory supports up to 500 bytes per line.", 0);
        URL url = new URL("https://" + HOST + "/get?mt=1&q=" +
            URLEncoder.encode(text, "UTF-8") + "&langpair=" + URLEncoder.encode(source + "|" + target, "UTF-8"));
        String body;
        try {
            body = transport.request(url, "", null);
        } catch (Translations.HttpFailure error) {
            if (error.status == 429) throw quota(error.retryAfter);
            throw new Failure("MyMemory returned HTTP " + error.status + ".", error.retryAfter);
        } catch (UnknownHostException error) {
            throw new Failure("MyMemory DNS lookup failed. Check your connection.", 0);
        } catch (SocketTimeoutException error) {
            throw new Failure("MyMemory timed out. Check your connection.", 0);
        } catch (SSLException error) {
            throw new Failure("Could not establish a secure connection to MyMemory.", 60000);
        } catch (IOException error) {
            if (error instanceof Failure) throw error;
            throw new Failure("Could not connect to MyMemory.", 0);
        }

        try {
            JSONObject response = new JSONObject(body);
            int status = response.optInt("responseStatus", -1);
            JSONObject data = response.optJSONObject("responseData");
            String result = data == null ? "" : data.optString("translatedText").trim();
            if (status == 429 || response.optBoolean("quotaFinished")
                || result.toUpperCase(Locale.ROOT).startsWith("MYMEMORY WARNING")
                || response.optString("responseDetails").toLowerCase(Locale.ROOT).contains("you used all available free translations"))
                throw quota(0);
            if (status != 200) throw new Failure("MyMemory declined this language pair.", 0);
            if (result.trim().isEmpty()) throw new Failure("MyMemory returned an empty translation.", 0);
            return result;
        } catch (JSONException error) {
            throw new Failure("MyMemory returned an unreadable response.", 0);
        }
    }

    private static Failure quota(long retryAfter) {
        return new Failure("MyMemory’s free translation limit was reached. Try again later.", Math.max(3600000, retryAfter));
    }

    static final class Failure extends IOException {
        final long retryAfter;
        Failure(String message, long retryAfter) { super(message); this.retryAfter = retryAfter; }
    }
}
