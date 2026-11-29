package com.slingo.screenlingo;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.pm.PackageManager;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Typeface;
import android.media.projection.MediaProjectionConfig;
import android.media.projection.MediaProjectionManager;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.provider.Settings;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.widget.ArrayAdapter;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.Spinner;
import android.widget.TextView;

import java.io.BufferedReader;
import java.io.IOException;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;

public final class MainActivity extends Activity {
    private static final int OVERLAY = 101;
    private static final int CAPTURE = 102;
    private static final int NOTIFICATIONS = 103;
    private static final int BACKGROUND = 0xff161119;
    private static final int SURFACE = 0xff231b28;
    private static final int INK = 0xfffaecf8;
    private static final int SUBTLE = 0xffc4aec5;
    private static final int ACCENT = 0xfff9a0d7;
    private final ExecutorService downloads = Executors.newSingleThreadExecutor();
    private final List<String> targetCodes = new ArrayList<>();
    private final List<String> targetLabels = new ArrayList<>();
    private ModelStore models;
    private Spinner target;
    private TextView status, translationPrivacy;
    private Button start, editModels, serviceOptions;
    private static String cloudTranslationKey = "";
    private boolean receivedStatus;
    private final BroadcastReceiver receiver = new BroadcastReceiver() {
        @Override public void onReceive(Context context, Intent intent) {
            receivedStatus = true;
            String message = intent.getStringExtra("message");
            if (message != null) status.setText(message);
            refreshButtons();
        }
    };

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        try {
            models = new ModelStore(this);
            loadTargets();
        } catch (IOException error) {
            throw new IllegalStateException("Could not load the ScreenLingo language catalog.", error);
        }
        buildControls();
        IntentFilter filter = new IntentFilter(CaptureService.STATUS);
        if (Build.VERSION.SDK_INT >= 33) registerReceiver(receiver, filter, Context.RECEIVER_NOT_EXPORTED);
        else registerReceiver(receiver, filter);
    }

    private void loadTargets() throws IOException {
        try (BufferedReader reader = new BufferedReader(new InputStreamReader(getAssets().open("Languages.txt"), StandardCharsets.UTF_8))) {
            String line;
            while ((line = reader.readLine()) != null) {
                String[] fields = line.split("\\|", -1);
                if (fields.length == 2) {
                    targetCodes.add(fields[0]);
                    targetLabels.add(fields[1]);
                }
            }
        }
    }

    private void buildControls() {
        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setBackgroundColor(BACKGROUND);
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(dp(24), dp(26), dp(24), dp(23));
        scroll.addView(root);
        scroll.setOnApplyWindowInsetsListener((view, insets) -> {
            if (Build.VERSION.SDK_INT >= 30) {
                android.graphics.Insets bars = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
                root.setPadding(dp(24) + bars.left, dp(26) + bars.top, dp(24) + bars.right, dp(23) + bars.bottom);
            }
            return insets;
        });
        setContentView(scroll);

        TextView title = label("ScreenLingo", 32, INK);
        title.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        root.addView(title);
        add(root, label("Live screen translation", 17, SUBTLE), 5);

        LinearLayout settings = new LinearLayout(this);
        settings.setOrientation(LinearLayout.VERTICAL);
        settings.setPadding(dp(17), dp(15), dp(17), dp(15));
        settings.setBackgroundColor(SURFACE);
        add(root, settings, 26);
        settings.addView(label("Translate to", 14, SUBTLE));
        target = new Spinner(this, Spinner.MODE_DIALOG);
        target.setContentDescription("Translation target language");
        ArrayAdapter<String> languages = new ArrayAdapter<>(this, android.R.layout.simple_spinner_dropdown_item, targetLabels);
        target.setAdapter(languages);
        String remembered = models.preferences.getString("target", "en");
        target.setSelection(Math.max(0, targetCodes.indexOf(remembered)));
        add(settings, target, 6);
        editModels = button("OCR models", false);
        editModels.setOnClickListener(view -> showModels());
        add(settings, editModels, 14);
        serviceOptions = button("Service options", false);
        serviceOptions.setOnClickListener(view -> showServiceOptions());
        add(settings, serviceOptions, 6);

        start = button("Start translation", true);
        start.setOnClickListener(view -> {
            if (CaptureService.running) {
                stopService(new Intent(this, CaptureService.class));
                status.setText("Stopping translation…");
            } else if (!models.ready()) {
                showModels();
            } else {
                requestOverlay();
            }
        });
        add(root, start, 23);
        status = label("", 15, INK);
        add(root, status, 12);
        translationPrivacy = label("", 14, SUBTLE);
        add(root, translationPrivacy, 22);
        refreshButtons();
    }

    @Override protected void onResume() {
        super.onResume();
        if (models != null && !receivedStatus)
            status.setText(CaptureService.running ? "Translation is running."
                : models.ready() ? "Ready · " + models.enabled().size() + " OCR models" : "Choose your OCR models to get started.");
        if (models != null) refreshButtons();
    }

    private void refreshButtons() {
        boolean running = CaptureService.running;
        start.setText(running ? "Stop translation" : "Start translation");
        target.setEnabled(!running);
        editModels.setEnabled(!running);
        serviceOptions.setEnabled(!running);
        translationPrivacy.setText(models.preferences.getBoolean("useMyMemory", false)
            ? "Screen reading runs on this phone. MyMemory sends recognized text to Translated.net."
            : "Screen reading runs on this phone. Recognized text is sent to Google for translation.");
    }

    private void showServiceOptions() {
        LinearLayout fields = new LinearLayout(this);
        fields.setOrientation(LinearLayout.VERTICAL);
        fields.setPadding(dp(23), dp(10), dp(23), dp(7));
        CheckBox memory = new CheckBox(this);
        memory.setText("Use MyMemory (no API key)");
        memory.setChecked(models.preferences.getBoolean("useMyMemory", false));
        fields.addView(memory);
        TextView memoryNotice = label("MyMemory sends recognized text to Translated.net. Free use is limited to 5,000 characters per day.", 14, SUBTLE);
        add(fields, memoryNotice, 5);
        TextView sourceLabel = label("Source language", 15, INK);
        add(fields, sourceLabel, 12);
        Spinner source = new Spinner(this, Spinner.MODE_DIALOG);
        source.setContentDescription("MyMemory source language");
        List<String> sourceCodes = new ArrayList<>(), sourceLabels = new ArrayList<>();
        sourceCodes.add("");
        sourceLabels.add("Auto-detect");
        List<ModelStore.Model> ordered = new ArrayList<>(models.catalog);
        ordered.sort(Comparator.comparing(model -> model.name));
        for (ModelStore.Model model : ordered) {
            if (!sourceCodes.contains(model.translationCode)) {
                sourceCodes.add(model.translationCode);
                sourceLabels.add(model.name);
            }
        }
        source.setAdapter(new ArrayAdapter<>(this, android.R.layout.simple_spinner_dropdown_item, sourceLabels));
        source.setSelection(Math.max(0, sourceCodes.indexOf(models.preferences.getString("myMemorySource", ""))));
        add(fields, source, 3);
        TextView keyLabel = label("Google Cloud Translation API key (optional)", 15, INK);
        add(fields, keyLabel, 13);
        EditText key = new EditText(this);
        key.setSingleLine(true);
        key.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
        key.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO);
        key.setSaveEnabled(false);
        key.setText(cloudTranslationKey);
        add(fields, key, 5);
        TextView keyNotice = label("Leave blank for Google’s key-free web service. A Cloud key uses your project’s billing and stays in memory for this session.", 14, SUBTLE);
        add(fields, keyNotice, 8);
        TextView result = label("", 14, INK);
        add(fields, result, 13);
        Runnable updateFields = () -> {
            int memoryVisible = memory.isChecked() ? View.VISIBLE : View.GONE;
            int googleVisible = memory.isChecked() ? View.GONE : View.VISIBLE;
            memoryNotice.setVisibility(memoryVisible);
            sourceLabel.setVisibility(memoryVisible);
            source.setVisibility(memoryVisible);
            keyLabel.setVisibility(googleVisible);
            key.setVisibility(googleVisible);
            keyNotice.setVisibility(googleVisible);
            result.setText("");
        };
        memory.setOnCheckedChangeListener((button, checked) -> updateFields.run());
        updateFields.run();
        ScrollView panel = new ScrollView(this);
        panel.addView(fields);
        AlertDialog dialog = new AlertDialog.Builder(this).setTitle("Service options")
            .setView(panel).setNegativeButton("Cancel", null)
            .setNeutralButton("Test translation", null)
            .setPositiveButton("Apply", (ignored, which) -> {
                cloudTranslationKey = key.getText().toString().trim();
                models.preferences.edit().putBoolean("useMyMemory", memory.isChecked())
                    .putString("myMemorySource", sourceCodes.get(source.getSelectedItemPosition())).apply();
                refreshButtons();
                status.setText(memory.isChecked() ? "MyMemory selected." : cloudTranslationKey.isEmpty()
                    ? "Google web translation selected." : "Google Cloud Translation selected for this session.");
            }).create();
        dialog.show();
        Button test = dialog.getButton(AlertDialog.BUTTON_NEUTRAL);
        test.setOnClickListener(view -> {
            String candidate = key.getText().toString().trim();
            boolean useMemory = memory.isChecked();
            test.setEnabled(false);
            memory.setEnabled(false);
            result.setText("Testing with sample text…");
            downloads.execute(() -> {
                String message;
                try {
                    message = new Translations("en", candidate, useMemory, "").testConnection();
                } catch (IOException error) {
                    message = Translations.describe(error);
                }
                String answer = message;
                runOnUiThread(() -> {
                    if (!dialog.isShowing() || isDestroyed()) return;
                    result.setText(answer);
                    test.setEnabled(true);
                    memory.setEnabled(true);
                });
            });
        });
    }

    private void showModels() {
        List<ModelStore.Model> ordered = new ArrayList<>(models.catalog);
        ordered.sort(Comparator.comparing((ModelStore.Model m) -> !m.starter).thenComparing(m -> m.name));
        List<ModelStore.Model> current = models.enabled();
        String[] names = new String[ordered.size()];
        boolean[] selected = new boolean[ordered.size()];
        for (int i = 0; i < ordered.size(); i++) {
            ModelStore.Model model = ordered.get(i);
            names[i] = model.name + (models.installed(model) ? "  ·  Downloaded" : "");
            selected[i] = current.isEmpty() ? model.starter : current.contains(model);
        }
        AlertDialog choices = new AlertDialog.Builder(this).setTitle("OCR models")
            .setMultiChoiceItems(names, selected, (dialog, item, chosen) -> selected[item] = chosen)
            .setNegativeButton("Close", null).setPositiveButton("Apply models", null).create();
        choices.show();
        choices.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            List<ModelStore.Model> requested = new ArrayList<>();
            for (int i = 0; i < ordered.size(); i++) if (selected[i]) requested.add(ordered.get(i));
            if (requested.isEmpty()) {
                choices.getButton(AlertDialog.BUTTON_POSITIVE).setError("Select a language");
                return;
            }
            choices.dismiss();
            downloadModels(requested);
        });
    }

    private void downloadModels(List<ModelStore.Model> requested) {
        TextView message = label("Preparing OCR models…", 16, INK);
        message.setPadding(dp(23), dp(16), dp(23), dp(16));
        AlertDialog progress = new AlertDialog.Builder(this).setTitle("OCR models").setView(message)
            .setCancelable(false).setNegativeButton("Cancel", null).create();
        progress.show();
        Future<?> job = downloads.submit(() -> {
            try {
                models.prepare(requested, update -> runOnUiThread(() -> { if (progress.isShowing()) message.setText(update); }));
                runOnUiThread(() -> {
                    if (!progress.isShowing()) return;
                    progress.dismiss();
                    status.setText("Ready · " + models.enabled().size() + " OCR models");
                });
            } catch (IOException error) {
                runOnUiThread(() -> {
                    if (!progress.isShowing()) return;
                    message.setText("Could not download the OCR models. " + error.getMessage());
                    progress.getButton(AlertDialog.BUTTON_NEGATIVE).setText("Close");
                });
            }
        });
        progress.getButton(AlertDialog.BUTTON_NEGATIVE).setOnClickListener(view -> {
            job.cancel(true);
            progress.dismiss();
        });
    }

    private void requestOverlay() {
        if (!Settings.canDrawOverlays(this)) {
            startActivityForResult(new Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION, Uri.parse("package:" + getPackageName())), OVERLAY);
        } else {
            requestNotificationOrCapture();
        }
    }

    private void requestNotificationOrCapture() {
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
            && !models.preferences.getBoolean("notificationRequested", false)) {
            models.preferences.edit().putBoolean("notificationRequested", true).apply();
            requestPermissions(new String[] { Manifest.permission.POST_NOTIFICATIONS }, NOTIFICATIONS);
        } else {
            requestCapture();
        }
    }

    @Override public void onRequestPermissionsResult(int request, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(request, permissions, results);
        if (request == NOTIFICATIONS) requestCapture();
    }

    private void requestCapture() {
        MediaProjectionManager manager = getSystemService(MediaProjectionManager.class);
        Intent intent = Build.VERSION.SDK_INT >= 34
            ? manager.createScreenCaptureIntent(MediaProjectionConfig.createConfigForDefaultDisplay())
            : manager.createScreenCaptureIntent();
        startActivityForResult(intent, CAPTURE);
    }

    @Override protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        if (request == OVERLAY) {
            if (Settings.canDrawOverlays(this)) requestNotificationOrCapture();
            else status.setText("Allow display over other apps to show translations.");
        } else if (request == CAPTURE) {
            if (result == RESULT_OK && data != null && !CaptureService.running) {
                String code = targetCodes.get(target.getSelectedItemPosition());
                models.preferences.edit().putString("target", code).apply();
                startForegroundService(new Intent(this, CaptureService.class)
                    .putExtra("result", result).putExtra("projection", data).putExtra("target", code)
                    .putExtra("translationKey", cloudTranslationKey)
                    .putExtra("useMyMemory", models.preferences.getBoolean("useMyMemory", false))
                    .putExtra("myMemorySource", models.preferences.getString("myMemorySource", "")));
                status.setText("Starting capture…");
                moveTaskToBack(true);
            } else if (!CaptureService.running) {
                status.setText("Screen capture was cancelled.");
            }
        }
    }

    private TextView label(String value, int size, int color) {
        TextView label = new TextView(this);
        label.setText(value);
        label.setTextSize(size);
        label.setTextColor(color);
        return label;
    }

    private Button button(String value, boolean accent) {
        Button button = new Button(this);
        button.setText(value);
        button.setAllCaps(false);
        button.setMinHeight(dp(48));
        button.setGravity(Gravity.CENTER);
        button.setTextColor(accent ? BACKGROUND : Color.WHITE);
        button.setBackgroundTintList(ColorStateList.valueOf(accent ? ACCENT : 0xff47334b));
        return button;
    }

    private void add(LinearLayout root, android.view.View view, int margin) {
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(-1, -2);
        params.topMargin = dp(margin);
        root.addView(view, params);
    }

    private int dp(int pixels) { return Math.round(pixels * getResources().getDisplayMetrics().density); }

    @Override protected void onDestroy() {
        unregisterReceiver(receiver);
        downloads.shutdownNow();
        super.onDestroy();
    }
}
