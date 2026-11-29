package com.slingo.screenlingo;

import android.content.Context;
import android.content.SharedPreferences;
import android.system.ErrnoException;
import android.system.Os;

import java.io.BufferedReader;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

final class ModelStore {
    static final String REVISION = "923915d4ced2a7235221788285785a29c4a42d4a";
    private static final String CDN = "https://cdn.jsdelivr.net/npm/";
    static final String[] VENDOR = { "tesseract.min.js", "worker.min.js",
        "tesseract-core-lstm.wasm.js", "tesseract-core-simd-lstm.wasm.js" };
    private static final String[] VENDOR_URLS = {
        CDN + "tesseract.js@6.0.1/dist/tesseract.min.js", CDN + "tesseract.js@6.0.1/dist/worker.min.js",
        CDN + "tesseract.js-core@6.1.2/tesseract-core-lstm.wasm.js",
        CDN + "tesseract.js-core@6.1.2/tesseract-core-simd-lstm.wasm.js"
    };
    final SharedPreferences preferences;
    final File models;
    final File vendor;
    final List<Model> catalog = new ArrayList<>();

    interface Progress { void tell(String message); }

    ModelStore(Context context) throws IOException {
        File root = new File(context.getFilesDir(), "ocr");
        models = new File(root, "tessdata");
        vendor = new File(root, "tesseract-js-6.0.1");
        preferences = context.getSharedPreferences("screenlingo", Context.MODE_PRIVATE);
        try (BufferedReader reader = new BufferedReader(new InputStreamReader(context.getAssets().open("OcrModels.txt"), StandardCharsets.UTF_8))) {
            String line;
            while ((line = reader.readLine()) != null) {
                String[] fields = line.split("\\|", -1);
                if (fields.length == 4) catalog.add(new Model(fields[0], fields[1], fields[2], fields[3].equals("1")));
            }
        }
    }

    boolean installed(Model model) { return valid(new File(models, model.code + ".traineddata")); }
    String translationCode(String modelCode) {
        for (Model model : catalog) if (model.code.equals(modelCode)) return model.translationCode;
        return "";
    }
    boolean ready() {
        for (String name : VENDOR) if (!valid(new File(vendor, name))) return false;
        return !enabled().isEmpty();
    }
    List<Model> enabled() {
        Set<String> saved = new HashSet<>(Arrays.asList(preferences.getString("models", "").split(",")));
        List<Model> selected = new ArrayList<>();
        for (Model model : catalog) if (saved.contains(model.code) && installed(model)) selected.add(model);
        return selected;
    }

    void prepare(List<Model> selected, Progress progress) throws IOException {
        if (selected.isEmpty()) throw new IOException("Select at least one OCR model.");
        for (int i = 0; i < VENDOR.length; i++) {
            File file = new File(vendor, VENDOR[i]);
            if (valid(file)) continue;
            progress.tell("Downloading the Tesseract engine (" + (i + 1) + "/" + VENDOR.length + ")…");
            download(VENDOR_URLS[i], file);
        }
        List<String> codes = new ArrayList<>();
        for (int i = 0; i < selected.size(); i++) {
            Model model = selected.get(i);
            String name = model.code + ".traineddata";
            if (!installed(model)) {
                progress.tell("Downloading " + model.name + " (" + (i + 1) + "/" + selected.size() + ")…");
                download("https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/" + REVISION + "/" + name,
                    new File(models, name));
            }
            codes.add(model.code);
        }
        if (Thread.currentThread().isInterrupted()) throw new IOException("Download cancelled.");
        if (!preferences.edit().putString("models", String.join(",", codes)).commit())
            throw new IOException("Could not save the model selection.");
    }

    private static void download(String address, File destination) throws IOException {
        File folder = destination.getParentFile();
        if (!folder.mkdirs() && !folder.isDirectory()) throw new IOException("Could not create the OCR storage folder.");
        File partial = File.createTempFile("download-", ".part", folder);
        HttpURLConnection request = (HttpURLConnection) new URL(address).openConnection();
        request.setInstanceFollowRedirects(false);
        request.setConnectTimeout(15000);
        request.setReadTimeout(20000);
        request.setRequestProperty("Accept-Encoding", "identity");
        try {
            if (request.getResponseCode() != HttpURLConnection.HTTP_OK)
                throw new IOException("Download returned HTTP " + request.getResponseCode() + ". Try again.");
            try (InputStream input = request.getInputStream(); FileOutputStream output = new FileOutputStream(partial)) {
                byte[] buffer = new byte[65536];
                int bytes;
                long total = 0;
                while ((bytes = input.read(buffer)) != -1) {
                    if (Thread.currentThread().isInterrupted()) throw new IOException("Download cancelled.");
                    total += bytes;
                    if (total > 64 * 1024 * 1024) throw new IOException("An OCR download was too large.");
                    output.write(buffer, 0, bytes);
                }
            }
            long expected = request.getContentLengthLong();
            if (!valid(partial) || (expected >= 0 && partial.length() != expected))
                throw new IOException("An OCR download was incomplete. Try again.");
            try { Os.rename(partial.getPath(), destination.getPath()); }
            catch (ErrnoException error) { throw new IOException("Could not save " + destination.getName() + ".", error); }
        } finally {
            request.disconnect();
            partial.delete();
        }
    }

    private static boolean valid(File file) { return file.isFile() && file.length() >= 4096; }

    static final class Model {
        final String code, translationCode, name;
        final boolean starter;
        Model(String code, String translationCode, String name, boolean starter) {
            this.code = code; this.translationCode = translationCode; this.name = name; this.starter = starter;
        }
    }
}
