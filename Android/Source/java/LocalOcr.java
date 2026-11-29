package com.slingo.screenlingo;

import android.content.Context;
import android.graphics.Color;
import android.net.Uri;
import android.os.Handler;
import android.os.Looper;
import android.webkit.JavascriptInterface;
import android.webkit.RenderProcessGoneDetail;
import android.webkit.ServiceWorkerClient;
import android.webkit.ServiceWorkerController;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebView;
import android.webkit.WebViewClient;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.util.Arrays;

final class LocalOcr {
    private static final String HOST = "appassets.androidplatform.net";
    private static final String PAGE = "https://" + HOST + "/assets/ocr.html";
    private final Handler main = new Handler(Looper.getMainLooper());
    private final WebView page;
    private boolean closed;
    private boolean initialized;

    interface Callback {
        void ready();
        void result(String lines);
        void failed(String message);
    }

    LocalOcr(Context context, ModelStore store, boolean identifyLanguages, Callback callback) {
        JSONArray codes = new JSONArray();
        for (ModelStore.Model model : store.enabled()) codes.put(model.code);
        page = new WebView(context);
        page.setBackgroundColor(Color.TRANSPARENT);
        page.getSettings().setJavaScriptEnabled(true);
        page.getSettings().setAllowFileAccess(false);
        page.getSettings().setAllowContentAccess(false);
        page.addJavascriptInterface(new Object() {
            @JavascriptInterface public void ready() { post(callback::ready); }
            @JavascriptInterface public void result(String json) { post(() -> callback.result(json)); }
            @JavascriptInterface public void failed(String error) {
                post(() -> callback.failed("Tesseract could not read the capture. Check OCR models and restart translation."));
            }
        }, "ScreenLingo");
        page.setWebViewClient(new WebViewClient() {
            @Override public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                return true;
            }

            @Override public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest request) {
                return respond(context, store, request.getUrl());
            }

            @Override public void onPageFinished(WebView view, String url) {
                if (closed || initialized || !PAGE.equals(url)) return;
                initialized = true;
                page.evaluateJavascript("initialize(" + codes.toString() + "," + identifyLanguages + ")", null);
            }

            @Override public boolean onRenderProcessGone(WebView view, RenderProcessGoneDetail detail) {
                post(() -> callback.failed("The Android WebView OCR engine stopped. Try fewer OCR models."));
                return true;
            }
        });
        ServiceWorkerController.getInstance().setServiceWorkerClient(new ServiceWorkerClient() {
            @Override public WebResourceResponse shouldInterceptRequest(WebResourceRequest request) {
                return respond(context, store, request.getUrl());
            }
        });
        page.loadUrl(PAGE);
    }

    void recognize(String frame) {
        if (!closed) page.evaluateJavascript("recognize(" + JSONObject.quote("data:image/jpeg;base64," + frame) + ")", null);
    }

    void close() {
        if (closed) return;
        closed = true;
        page.removeJavascriptInterface("ScreenLingo");
        page.destroy();
        ServiceWorkerController.getInstance().setServiceWorkerClient(null);
    }

    private void post(Runnable action) { main.post(() -> { if (!closed) action.run(); }); }

    private static WebResourceResponse respond(Context context, ModelStore store, Uri uri) {
        if (!"https".equals(uri.getScheme()) || !HOST.equals(uri.getHost()))
            return empty(403, "Forbidden");

        String path = uri.getPath();
        if (path == null) return empty(404, "Not found");
        String file = uri.getLastPathSegment();
        if (file == null || !file.matches("[a-zA-Z0-9_.-]+") || file.equals("..")) return empty(404, "Not found");
        try {
            InputStream stream;
            String type = file.endsWith(".js") ? "application/javascript" : "application/octet-stream";
            if (path.equals("/assets/ocr.html") || path.equals("/assets/ocr.js") || path.equals("/assets/language-id.js")) {
                stream = context.getAssets().open(file);
                if (file.endsWith(".html")) type = "text/html";
            } else if (path.equals("/vendor/" + file) && Arrays.asList(ModelStore.VENDOR).contains(file)) {
                stream = new FileInputStream(new File(store.vendor, file));
            } else if (path.equals("/models/" + file) && file.matches("[a-z_]+\\.traineddata")) {
                stream = new FileInputStream(new File(store.models, file));
            } else {
                return empty(404, "Not found");
            }
            return new WebResourceResponse(type, type.equals("application/octet-stream") ? null : "utf-8", stream);
        } catch (IOException error) {
            return empty(404, "Not found");
        }
    }

    private static WebResourceResponse empty(int code, String message) {
        return new WebResourceResponse("text/plain", "utf-8", code, message, null, new ByteArrayInputStream(new byte[0]));
    }
}
