package com.slingo.screenlingo;

import android.app.Activity;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.content.res.Configuration;
import android.graphics.Bitmap;
import android.graphics.PixelFormat;
import android.graphics.Point;
import android.graphics.Rect;
import android.graphics.RectF;
import android.hardware.display.DisplayManager;
import android.hardware.display.VirtualDisplay;
import android.hardware.input.InputManager;
import android.media.Image;
import android.media.ImageReader;
import android.media.projection.MediaProjection;
import android.media.projection.MediaProjectionManager;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.provider.Settings;
import android.util.Base64;
import android.util.DisplayMetrics;
import android.view.Gravity;
import android.view.View;
import android.view.WindowManager;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

public final class CaptureService extends Service {
    static final String STATUS = "com.slingo.screenlingo.STATUS";
    private static final String STOP = "com.slingo.screenlingo.STOP";
    private static final String CHANNEL = "screenlingo_capture";
    static boolean running;

    private final Handler main = new Handler(Looper.getMainLooper());
    private final ExecutorService background = Executors.newSingleThreadExecutor();
    private final Runnable tick = this::beginFrame;
    private final Runnable timeout = () -> finish("OCR did not respond. Try fewer models or update Android System WebView.");
    private WindowManager windows;
    private CaptionView overlay;
    private ImageReader reader;
    private MediaProjection projection;
    private VirtualDisplay display;
    private LocalOcr ocr;
    private Translations translations;
    private int captureWidth, captureHeight, density;
    private int frameWidth, frameHeight, generation;
    private boolean ready, disposed;
    private String lastStatus, stopStatus;
    private byte[] lastFrame;
    private List<ScreenLine> lastLines;
    private long translationRetryAt;
    private String translationIssue;
    private int translationFailures;

    private final MediaProjection.Callback projectionEvents = new MediaProjection.Callback() {
        @Override public void onStop() { finish("Screen capture stopped."); }
        @Override public void onCapturedContentResize(int width, int height) {
            if (display != null && !disposed && width > 0 && height > 0) resizeCapture(width, height);
        }
    };

    @Override public IBinder onBind(Intent intent) { return null; }

    @Override public int onStartCommand(Intent intent, int flags, int id) {
        if (intent == null || STOP.equals(intent.getAction())) {
            finish("Translation stopped.");
            return START_NOT_STICKY;
        }
        if (running) return START_NOT_STICKY;
        try {
            startCaptureNotification();
            running = true;
            tell("Starting screen translation…");
            if (!Settings.canDrawOverlays(this)) throw new IllegalStateException("Allow ScreenLingo to display over other apps.");
            ModelStore store = new ModelStore(this);
            if (!store.ready()) throw new IllegalStateException("Download OCR models before starting translation.");
            Intent grant = Build.VERSION.SDK_INT >= 33
                ? intent.getParcelableExtra("projection", Intent.class) : intent.getParcelableExtra("projection");
            int result = intent.getIntExtra("result", Activity.RESULT_CANCELED);
            if (result != Activity.RESULT_OK || grant == null) throw new IllegalStateException("Screen capture consent is required.");

            windows = getSystemService(WindowManager.class);
            boolean useMemory = intent.getBooleanExtra("useMyMemory", false);
            String sourceHint = intent.getStringExtra("myMemorySource");
            translations = new Translations(intent.getStringExtra("target"), intent.getStringExtra("translationKey"), useMemory, sourceHint);
            projection = getSystemService(MediaProjectionManager.class).getMediaProjection(result, grant);
            if (projection == null) throw new IllegalStateException("Android did not start screen capture.");
            projection.registerCallback(projectionEvents, main);
            DisplayMetrics metrics = getResources().getDisplayMetrics();
            density = metrics.densityDpi;
            Point size = displaySize();
            reader = imageReader(size.x, size.y);
            display = projection.createVirtualDisplay("ScreenLingo", captureWidth, captureHeight, density,
                DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR, reader.getSurface(), null, main);
            if (display == null) throw new IllegalStateException("Could not open the display capture.");
            addOverlay();
            ocr = new LocalOcr(this, store, useMemory && MyMemory.tag(sourceHint).isEmpty(), new LocalOcr.Callback() {
                @Override public void ready() {
                    main.removeCallbacks(timeout);
                    ready = true;
                    tell("Live · Looking for text");
                    schedule(100);
                }
                @Override public void result(String json) { acceptOcr(json, store); }
                @Override public void failed(String message) { finish(message); }
            });
            main.postDelayed(timeout, 45000);
        } catch (Exception error) {
            finish(error.getMessage() == null ? "Screen capture could not start." : error.getMessage());
        }
        return START_NOT_STICKY;
    }

    private void startCaptureNotification() {
        NotificationManager manager = getSystemService(NotificationManager.class);
        manager.createNotificationChannel(new NotificationChannel(CHANNEL, "Screen translation", NotificationManager.IMPORTANCE_LOW));
        int immutable = PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT;
        PendingIntent controls = PendingIntent.getActivity(this, 1, new Intent(this, MainActivity.class), immutable);
        PendingIntent stop = PendingIntent.getService(this, 2, new Intent(this, CaptureService.class).setAction(STOP), immutable);
        Notification notification = new Notification.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.screenlingo).setContentTitle("ScreenLingo is translating your screen")
            .setContentIntent(controls).setOnlyAlertOnce(true).setOngoing(true)
            .addAction(new Notification.Action.Builder(null, "Stop", stop).build()).build();
        if (Build.VERSION.SDK_INT >= 29) startForeground(1, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION);
        else startForeground(1, notification);
    }

    private Point displaySize() {
        if (Build.VERSION.SDK_INT >= 30) {
            Rect bounds = windows.getMaximumWindowMetrics().getBounds();
            return new Point(bounds.width(), bounds.height());
        }
        Point size = new Point();
        windows.getDefaultDisplay().getRealSize(size);
        return size;
    }

    private ImageReader imageReader(int width, int height) {
        double downscale = Math.min(1, 1700.0 / Math.max(width, height));
        captureWidth = Math.max(1, (int)(width * downscale));
        captureHeight = Math.max(1, (int)(height * downscale));
        return ImageReader.newInstance(captureWidth, captureHeight, PixelFormat.RGBA_8888, 3);
    }

    private void resizeCapture(int width, int height) {
        double scale = Math.min(1, 1700.0 / Math.max(width, height));
        if ((int)(width * scale) == captureWidth && (int)(height * scale) == captureHeight) return;
        // Allow the in-flight OCR request to finish. Its old geometry is discarded.
        generation++;
        lastFrame = null;
        lastLines = null;
        overlay.setCaptions(Collections.emptyList(), Collections.emptyList(), 1, 1);
        try {
            ImageReader previous = reader;
            reader = imageReader(width, height);
            display.resize(captureWidth, captureHeight, density);
            display.setSurface(reader.getSurface());
            previous.close();
        } catch (RuntimeException error) {
            finish("Could not resize the screen capture.");
        }
    }

    @Override public void onConfigurationChanged(Configuration configuration) {
        super.onConfigurationChanged(configuration);
        if (Build.VERSION.SDK_INT < 34 && display != null && !disposed) {
            Point size = displaySize();
            resizeCapture(size.x, size.y);
        }
    }

    private void addOverlay() {
        overlay = new CaptionView(this);
        WindowManager.LayoutParams params = new WindowManager.LayoutParams(-1, -1,
            WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE | WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE
                | WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN | WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
            PixelFormat.TRANSLUCENT);
        params.gravity = Gravity.TOP | Gravity.LEFT;
        if (Build.VERSION.SDK_INT >= 30) {
            params.setFitInsetsTypes(0);
            params.layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS;
        }
        float maximum = Build.VERSION.SDK_INT >= 31
            ? getSystemService(InputManager.class).getMaximumObscuringOpacityForTouch() : 1f;
        params.alpha = Math.min(.80f, maximum);
        windows.addView(overlay, params);
    }

    private void schedule(long delay) {
        main.removeCallbacks(tick);
        if (ready && !disposed && stopStatus == null) main.postDelayed(tick, delay);
    }

    private void beginFrame() {
        if (disposed || reader == null) return;
        try (Image old = reader.acquireLatestImage()) { }
        catch (IllegalStateException error) { schedule(250); return; }
        // Briefly hide our own captions so that OCR sees the original text.
        overlay.setVisibility(View.INVISIBLE);
        final int epoch = generation;
        main.postDelayed(() -> readFrame(epoch), 75);
    }

    private void readFrame(int epoch) {
        if (disposed) return;
        Image image = null;
        try {
            if (epoch == generation) image = reader.acquireLatestImage();
        } catch (IllegalStateException ignored) { }
        overlay.setVisibility(View.VISIBLE);
        if (image == null) { schedule(200); return; }
        final Image captured = image;
        final int width = image.getWidth(), height = image.getHeight();
        background.execute(() -> {
            try (Image frame = captured) {
                byte[] jpeg = encode(frame);
                main.post(() -> submitFrame(jpeg, width, height, epoch));
            } catch (RuntimeException error) {
                main.post(() -> schedule(300));
            }
        });
    }

    private static byte[] encode(Image image) {
        int width = image.getWidth(), height = image.getHeight();
        Image.Plane plane = image.getPlanes()[0];
        ByteBuffer buffer = plane.getBuffer();
        int start = buffer.position();
        int[] pixels = new int[width * height];
        byte[] row = new byte[(width - 1) * plane.getPixelStride() + 4];
        for (int y = 0; y < height; y++) {
            buffer.position(start + y * plane.getRowStride());
            buffer.get(row);
            for (int x = 0, offset = 0; x < width; x++, offset += plane.getPixelStride()) {
                pixels[y * width + x] = 0xff000000 | (row[offset] & 255) << 16 |
                    (row[offset + 1] & 255) << 8 | (row[offset + 2] & 255);
            }
        }
        Bitmap bitmap = Bitmap.createBitmap(pixels, width, height, Bitmap.Config.ARGB_8888);
        ByteArrayOutputStream jpeg = new ByteArrayOutputStream();
        try {
            bitmap.compress(Bitmap.CompressFormat.JPEG, 86, jpeg);
            if (jpeg.size() > 360000) {
                jpeg.reset();
                bitmap.compress(Bitmap.CompressFormat.JPEG, 64, jpeg);
            }
            return jpeg.toByteArray();
        } finally {
            bitmap.recycle();
        }
    }

    private int ocrGeneration;
    private void submitFrame(byte[] jpeg, int width, int height, int epoch) {
        if (disposed || stopStatus != null) return;
        if (epoch != generation) { schedule(150); return; }
        frameWidth = width;
        frameHeight = height;
        if (Arrays.equals(lastFrame, jpeg) && lastLines != null) {
            translate(lastLines, width, height, epoch);
            return;
        }
        lastFrame = jpeg;
        ocrGeneration = epoch;
        main.postDelayed(timeout, 30000);
        ocr.recognize(Base64.encodeToString(jpeg, Base64.NO_WRAP));
    }

    private void acceptOcr(String json, ModelStore store) {
        main.removeCallbacks(timeout);
        if (disposed || stopStatus != null) return;
        if (ocrGeneration != generation) { schedule(180); return; }
        List<ScreenLine> lines = new ArrayList<>();
        try {
            JSONArray decoded = new JSONArray(json);
            for (int i = 0; i < decoded.length(); i++) {
                JSONObject item = decoded.getJSONObject(i);
                RectF bounds = new RectF(item.getInt("x0"), item.getInt("y0"), item.getInt("x1"), item.getInt("y1"));
                if (bounds.width() > 3 && bounds.height() > 4 &&
                    bounds.intersect(0, 0, frameWidth, frameHeight)) {
                    lines.add(new ScreenLine(item.getString("text"), bounds, store.translationCode(item.optString("sourceModel"))));
                }
            }
        } catch (Exception error) {
            finish("Tesseract returned an unreadable result.");
            return;
        }
        lastLines = lines;
        translate(lines, frameWidth, frameHeight, generation);
    }

    private void translate(List<ScreenLine> lines, int width, int height, int epoch) {
        background.execute(() -> {
            if (!lines.isEmpty() && android.os.SystemClock.elapsedRealtime() >= translationRetryAt) {
                try {
                    translations.update(lines);
                    translationIssue = null;
                    translationFailures = 0;
                } catch (IOException error) {
                    translationRetryAt = android.os.SystemClock.elapsedRealtime()
                        + Translations.retryDelay(error, translationFailures++);
                    translationIssue = Translations.describe(error);
                }
            }
            List<ScreenLine> captions = translations.captions(lines);
            String status = translationIssue != null && !lines.isEmpty() ? translationIssue : lines.isEmpty() ? "Live · Looking for text"
                : !captions.isEmpty() ? "Live · " + captions.size() + " translated lines"
                : translations.guidance() != null ? translations.guidance() : "Live · No translation changes yet";
            main.post(() -> {
                if (disposed || stopStatus != null) return;
                if (epoch == generation) {
                    overlay.setCaptions(captions, lines, width, height);
                    tell(status);
                }
                schedule(1000);
            });
        });
    }

    private void tell(String message) {
        if (message.equals(lastStatus)) return;
        lastStatus = message;
        sendBroadcast(new Intent(STATUS).setPackage(getPackageName()).putExtra("message", message));
    }

    private void finish(String message) {
        if (disposed || stopStatus != null) return;
        stopStatus = message;
        stopSelf();
    }

    @Override public void onDestroy() {
        disposed = true;
        running = false;
        main.removeCallbacksAndMessages(null);
        if (ocr != null) ocr.close();
        if (display != null) display.release();
        if (reader != null) reader.close();
        if (projection != null) {
            projection.unregisterCallback(projectionEvents);
            projection.stop();
        }
        if (overlay != null && overlay.isAttachedToWindow()) windows.removeView(overlay);
        background.shutdownNow();
        stopForeground(STOP_FOREGROUND_REMOVE);
        tell(stopStatus == null ? "Translation stopped." : stopStatus);
        super.onDestroy();
    }
}
