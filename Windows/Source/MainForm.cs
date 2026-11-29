using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ScreenLingo
{
    internal sealed class MainForm : Form
    {
        private static readonly Color Background = Color.FromArgb(22, 17, 25);
        private static readonly Color Surface = Color.FromArgb(35, 27, 40);
        private static readonly Color Border = Color.FromArgb(66, 48, 67);
        private static readonly Color Ink = Color.FromArgb(250, 236, 248);
        private static readonly Color Subtle = Color.FromArgb(196, 174, 197);
        private static readonly Color Accent = Color.FromArgb(249, 160, 215);
        private const int HotkeyId = 1;
        private const int FrameInterval = 400;
        private const int CloudFrameInterval = 2000;
        private const string AutoSource = "auto";
        private const string CloudSource = "cloud-ocr";
        private readonly ComboBox monitorList;
        private readonly ComboBox sourceList;
        private readonly ComboBox targetList;
        private readonly Button areaButton;
        private readonly Button resetArea;
        private readonly Button startButton;
        private readonly Label areaLabel;
        private readonly Label status;
        private readonly Label hotkeyLabel;
        private readonly Label serviceLabel;
        private readonly HttpClient http = Program.NewHttpClient();
        private readonly OcrModels models = new OcrModels();
        private Overlay overlay;
        private Rectangle selection;
        private CancellationTokenSource active;
        private string apiKey = Environment.GetEnvironmentVariable("SCREENLINGO_GOOGLE_API_KEY");
        private string visionKey = Environment.GetEnvironmentVariable("SCREENLINGO_VISION_API_KEY");
        private bool hotkeyRegistered;
        private bool picking;

        internal MainForm()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 10f);
            Text = "ScreenLingo";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Background;
            ForeColor = Ink;
            ClientSize = new Size(536, 525);

            var title = AddLabel(this, "ScreenLingo", 24, 22, 410, 43, Ink);
            title.Font = new Font(Font.FontFamily, 26f, FontStyle.Bold);
            AddLabel(this, "Live translation over your screen", 25, 68, 470, 25, Subtle);

            var settings = new Panel { BackColor = Surface, Bounds = new Rectangle(24, 111, 488, 226) };
            Controls.Add(settings);
            AddLabel(settings, "TEXT ON SCREEN", 16, 15, 219, 20, Subtle);
            AddLabel(settings, "TRANSLATE TO", 252, 15, 220, 20, Subtle);
            sourceList = AddCombo(settings, 16, 40, 220);
            targetList = AddCombo(settings, 252, 40, 220);
            sourceList.AccessibleName = "Text on screen language";
            targetList.AccessibleName = "Target translation language";
            var addLanguage = AddLink(settings, "OCR models", 16, 74, 215);
            addLanguage.LinkClicked += (sender, args) => ManageModels();

            AddLabel(settings, "CAPTURE DISPLAY", 16, 107, 230, 20, Subtle);
            monitorList = AddCombo(settings, 16, 132, 456);
            monitorList.AccessibleName = "Capture display";
            monitorList.SelectedIndexChanged += (sender, args) =>
            {
                selection = Rectangle.Empty;
                UpdateArea();
            };
            areaLabel = AddLabel(settings, "", 16, 182, 183, 27, Subtle);
            areaButton = AddButton(settings, "Select area", 214, 175, 126, 36, false);
            areaButton.Click += (sender, args) => SelectArea();
            resetArea = AddButton(settings, "Clear area", 346, 175, 126, 36, false);
            resetArea.Click += (sender, args) =>
            {
                selection = Rectangle.Empty;
                UpdateArea();
            };

            startButton = AddButton(this, "Start translation", 24, 352, 488, 44, true);
            startButton.Click += (sender, args) => Toggle();
            status = AddLabel(this, "Ready", 25, 404, 486, 37, Ink);
            hotkeyLabel = AddLabel(this, "Ctrl+Alt+F8 pauses or resumes", 25, 445, 320, 21, Subtle);
            var service = AddLink(this, "Service options", 402, 445, 110);
            service.LinkClicked += (sender, args) => EditService();
            serviceLabel = AddLabel(this, "", 25, 475, 486, 39, Subtle);
            sourceList.SelectedIndexChanged += (sender, args) => UpdateService();

            PopulateLanguages();
            PopulateMonitors();
            UpdateArea();
            UpdateService();
            ResumeLayout(false);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.DarkTitleBar(Handle);
            hotkeyRegistered = Native.RegisterHotKey(Handle, HotkeyId, 0x4003, (uint)Keys.F8);
            if (hotkeyLabel != null && !hotkeyRegistered)
                hotkeyLabel.Text = "Shortcut unavailable. Use the Start button.";
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (hotkeyRegistered)
                Native.UnregisterHotKey(Handle, HotkeyId);
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312 && message.WParam.ToInt32() == HotkeyId && !picking && Enabled)
                Toggle();
            base.WndProc(ref message);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            Stop();
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (overlay != null) overlay.Dispose();
                http.Dispose();
                models.Dispose();
            }
            base.Dispose(disposing);
        }

        private void PopulateLanguages()
        {
            LoadOcrLanguages();
            using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("ScreenLingo.Languages"))
            using (var reader = new StreamReader(resource))
            {
                string entry;
                while ((entry = reader.ReadLine()) != null)
                {
                    string[] values = entry.Split('|');
                    if (values.Length == 2)
                        targetList.Items.Add(new Choice(values[1], values[0]));
                }
            }

            targetList.SelectedItem = targetList.Items.OfType<Choice>().First(item => item.Code == "en");
        }

        private void LoadOcrLanguages()
        {
            var previous = sourceList.SelectedItem as Choice;
            sourceList.Items.Clear();
            sourceList.Items.Add(new Choice("Auto-detect", AutoSource));
            sourceList.Items.Add(new Choice("Auto-detect (cloud)", CloudSource));
            foreach (var model in models.Enabled().OrderBy(item => item.Name))
                sourceList.Items.Add(new Choice(model.Name, model.Code));
            var items = sourceList.Items.OfType<Choice>().ToArray();
            var current = previous == null ? null : items.FirstOrDefault(item => item.Code == previous.Code);
            sourceList.SelectedItem = current ?? items[0];
            status.Text = models.Enabled().Length == 0 ? "Set up your OCR models to start." : "Ready";
        }

        private void PopulateMonitors()
        {
            var screens = Screen.AllScreens.OrderByDescending(screen => screen.Primary).ToArray();
            for (int index = 0; index < screens.Length; index++)
            {
                var screen = screens[index];
                string name = (screen.Primary ? "Primary display" : "Display " + (index + 1)) +
                    "  ·  " + screen.Bounds.Width + " × " + screen.Bounds.Height;
                monitorList.Items.Add(new Choice(name, screen.DeviceName));
            }
            if (screens.Length > 0)
                monitorList.SelectedIndex = 0;
        }

        private Screen SelectedScreen()
        {
            var selected = monitorList.SelectedItem as Choice;
            return selected == null ? null : Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == selected.Code);
        }

        private void UpdateArea()
        {
            areaLabel.Text = selection.IsEmpty ? "Whole display" : selection.Width + " × " + selection.Height + " area";
            resetArea.Enabled = active == null && !selection.IsEmpty;
        }

        private void SelectArea()
        {
            var screen = SelectedScreen();
            if (screen == null) return;
            picking = true;
            Hide();
            try
            {
                using (var picker = new AreaPicker(screen.Bounds))
                {
                    if (picker.ShowDialog() == DialogResult.OK)
                        selection = picker.Selection;
                }
            }
            finally
            {
                picking = false;
                Show();
                Activate();
                UpdateArea();
            }
        }

        private bool ManageModels()
        {
            if (active != null) Stop();
            using (var dialog = new Form())
            using (var closing = new CancellationTokenSource())
            {
                dialog.Text = "OCR models";
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.ShowInTaskbar = false;
                dialog.MaximizeBox = dialog.MinimizeBox = false;
                dialog.BackColor = Background;
                dialog.Font = Font;
                dialog.AutoScaleDimensions = new SizeF(96, 96);
                dialog.AutoScaleMode = AutoScaleMode.Dpi;
                dialog.ClientSize = new Size(459, 469);
                dialog.HandleCreated += (sender, args) => Native.DarkTitleBar(dialog.Handle);
                dialog.FormClosing += (sender, args) => closing.Cancel();
                AddLabel(dialog, "Choose the languages Auto-detect should read.", 18, 14, 423, 26, Ink);
                AddLabel(dialog, "ScreenLingo downloads missing models and keeps them in its own storage.", 18, 42, 423, 44, Subtle);
                var list = new CheckedListBox
                {
                    Bounds = new Rectangle(18, 95, 423, 266), CheckOnClick = true, IntegralHeight = false,
                    BackColor = Surface, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle
                };
                dialog.Controls.Add(list);
                var ordered = models.Catalog.OrderByDescending(model => model.Starter).ThenBy(model => model.Name).ToArray();
                var enabled = models.Enabled();
                foreach (var model in ordered)
                {
                    bool chosen = enabled.Length == 0 ? model.Starter : enabled.Contains(model);
                    list.Items.Add(model.Name + (models.HasModel(model) ? "  ·  Downloaded" : ""), chosen);
                }
                var progress = AddLabel(dialog, "", 18, 367, 423, 43, Subtle);
                var apply = AddButton(dialog, "Apply models", 290, 416, 151, 36, true);
                var cancel = AddButton(dialog, "Close", 185, 416, 96, 36, false);
                cancel.DialogResult = DialogResult.Cancel;
                dialog.CancelButton = cancel;
                dialog.AcceptButton = apply;
                apply.Click += async (sender, args) =>
                {
                    var selected = list.CheckedIndices.Cast<int>().Select(index => ordered[index]).ToArray();
                    list.Enabled = apply.Enabled = false;
                    progress.Text = "Preparing models…";
                    try
                    {
                        await models.PrepareAsync(selected, new Progress<string>(message =>
                        {
                            if (!closing.IsCancellationRequested) progress.Text = message;
                        }), closing.Token);
                        if (!closing.IsCancellationRequested) dialog.DialogResult = DialogResult.OK;
                    }
                    catch (Exception ex)
                    {
                        if (closing.IsCancellationRequested) return;
                        progress.Text = ex is HttpRequestException || ex is TaskCanceledException
                            ? "The model download could not connect. Check your internet connection and try again."
                            : ex.Message;
                    }
                    if (!closing.IsCancellationRequested) list.Enabled = apply.Enabled = true;
                };
                bool applied = dialog.ShowDialog(this) == DialogResult.OK;
                if (applied) LoadOcrLanguages();
                return applied;
            }
        }

        private void EditService()
        {
            if (active != null) Stop();
            using (var dialog = new Form())
            using (var closing = new CancellationTokenSource())
            {
                dialog.Text = "Service options";
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.ShowInTaskbar = false;
                dialog.MaximizeBox = dialog.MinimizeBox = false;
                dialog.BackColor = Background;
                dialog.Font = Font;
                dialog.AutoScaleDimensions = new SizeF(96, 96);
                dialog.AutoScaleMode = AutoScaleMode.Dpi;
                dialog.ClientSize = new Size(455, 322);
                dialog.HandleCreated += (sender, args) => Native.DarkTitleBar(dialog.Handle);
                dialog.FormClosing += (sender, args) => closing.Cancel();
                AddLabel(dialog, "Google Cloud Translation API key", 18, 16, 419, 25, Ink);
                var field = new TextBox
                {
                    Bounds = new Rectangle(18, 48, 419, 27), Text = apiKey ?? "", AccessibleName = "Google Cloud API key",
                    UseSystemPasswordChar = true, BackColor = Surface, ForeColor = Ink
                };
                dialog.Controls.Add(field);
                AddLabel(dialog, "Optional. Leave blank for Google’s key-free translation.", 18, 79, 419, 26, Subtle);
                AddLabel(dialog, "Google Cloud Vision API key", 18, 116, 419, 25, Ink);
                var visionField = new TextBox
                {
                    Bounds = new Rectangle(18, 148, 419, 27), Text = visionKey ?? "", AccessibleName = "Google Cloud Vision API key",
                    UseSystemPasswordChar = true, BackColor = Surface, ForeColor = Ink
                };
                dialog.Controls.Add(visionField);
                AddLabel(dialog, "For Auto-detect (cloud). Sends captures to Google Vision and uses your project’s billing. Keys stay in memory for this session.",
                    18, 182, 419, 52, Subtle);
                var connection = AddLabel(dialog, "", 18, 235, 419, 31, Ink);
                var test = AddButton(dialog, "Test translation", 18, 269, 143, 36, false);
                test.Click += async (sender, args) =>
                {
                    test.Enabled = false;
                    connection.Text = "Sending sample text…";
                    try
                    {
                        await new Translator(http, field.Text.Trim()).TestConnectionAsync(closing.Token);
                        if (!closing.IsCancellationRequested) connection.Text = "Connection works.";
                    }
                    catch (Exception ex)
                    {
                        if (closing.IsCancellationRequested) return;
                        connection.Text = ex is TranslationException ? ex.Message : "Google is unreachable. Check your internet connection.";
                    }
                    if (!closing.IsCancellationRequested) test.Enabled = true;
                };
                var save = AddButton(dialog, "Apply", 323, 269, 114, 36, true);
                var cancel = AddButton(dialog, "Cancel", 203, 269, 114, 36, false);
                save.DialogResult = DialogResult.OK;
                cancel.DialogResult = DialogResult.Cancel;
                dialog.AcceptButton = save;
                dialog.CancelButton = cancel;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    apiKey = field.Text.Trim();
                    visionKey = visionField.Text.Trim();
                    UpdateService();
                }
            }
        }

        private void UpdateService()
        {
            var source = sourceList.SelectedItem as Choice;
            string provider = string.IsNullOrWhiteSpace(apiKey) ? "Google’s key-free web service" : "Google Cloud Translation";
            serviceLabel.Text = source != null && source.Code == CloudSource
                ? "Cloud OCR sends captures to Google Vision and may incur charges. Translation sends detected text to Google."
                : "Screen reading runs on this PC. During translation, detected text is sent to " + provider + ".";
        }

        private void Toggle()
        {
            if (active != null)
            {
                Stop();
                return;
            }

            var source = sourceList.SelectedItem as Choice;
            var target = targetList.SelectedItem as Choice;
            var screen = SelectedScreen();
            if (source == null || target == null || screen == null)
            {
                status.Text = "Choose an OCR language, a target language, and a capture display.";
                return;
            }
            bool cloud = source.Code == CloudSource;
            if (cloud && string.IsNullOrWhiteSpace(visionKey))
            {
                status.Text = "Add a Vision API key in Service options to use cloud OCR.";
                return;
            }
            if (!cloud && (!models.HasRuntime || models.Enabled().Length == 0))
            {
                if (!ManageModels()) return;
                source = sourceList.SelectedItem as Choice;
            }
            var selectedModels = models.Enabled().Where(model => source.Code == AutoSource || model.Code == source.Code).ToArray();
            if (!cloud && selectedModels.Length == 0)
            {
                status.Text = "Choose at least one downloaded OCR model.";
                return;
            }
            string sourceCode = cloud || source.Code == AutoSource ? AutoSource : selectedModels[0].TranslationCode;
            if (sourceCode.Equals(target.Code, StringComparison.OrdinalIgnoreCase))
            {
                status.Text = "Choose a target language different from the text on screen.";
                return;
            }

            try
            {
                if (overlay == null) overlay = new Overlay();
                IScreenOcr reader;
                if (cloud)
                    reader = new CloudOcr(http, visionKey);
                else
                    reader = new TesseractOcr(models.DataDirectory, models.RuntimeDirectory, selectedModels);
                active = new CancellationTokenSource();
                UpdateRunning(true);
                status.Text = "Reading the screen…";
                RunAsync(active, reader, screen.DeviceName, selection, sourceCode, target.Code, cloud);
            }
            catch (InvalidOperationException ex)
            {
                status.Text = ex.Message;
            }
        }

        private async void RunAsync(CancellationTokenSource session, IScreenOcr reader, string device, Rectangle region,
            string source, string target, bool cloud)
        {
            var token = session.Token;
            int interval = cloud ? CloudFrameInterval : FrameInterval;
            var translator = new Translator(http, apiKey);
            var cache = new Dictionary<string, TranslatedLine>(StringComparer.Ordinal);
            var saved = new Queue<string>();
            Task<TranslatedLine[]> pending = null;
            string[] requested = new string[0];
            string networkIssue = null;
            int failures = 0;
            DateTime retryAfter = DateTime.MinValue;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var clock = Stopwatch.StartNew();
                    var current = Screen.AllScreens.FirstOrDefault(display => display.DeviceName == device);
                    if (current == null)
                        throw new InvalidOperationException("The selected display is disconnected.");
                    var area = region.IsEmpty ? current.Bounds : Rectangle.Intersect(region, current.Bounds);
                    if (area.Width < 40 || area.Height < 20)
                        throw new InvalidOperationException("Select a new capture area for the current display layout.");

                    var lines = await Task.Run(async () =>
                    {
                        using (var bitmap = ScreenReader.Capture(area))
                            return await reader.RecognizeAsync(bitmap, area, token).ConfigureAwait(false);
                    }, token);
                    token.ThrowIfCancellationRequested();
                    var controls = Visible && WindowState != FormWindowState.Minimized
                        ? Native.WindowBounds(Handle) : Rectangle.Empty;
                    lines = lines.Where(line => line.Bounds.Width > 0 && line.Bounds.Height > 4 &&
                        !line.Bounds.IntersectsWith(controls)).ToArray();

                    if (pending != null && pending.IsCompleted)
                    {
                        try
                        {
                            TranslatedLine[] result = await pending;
                            for (int index = 0; index < result.Length; index++)
                            {
                                cache.Add(requested[index], result[index]);
                                saved.Enqueue(requested[index]);
                            }
                            while (saved.Count > 1800)
                                cache.Remove(saved.Dequeue());
                            failures = 0;
                            networkIssue = null;
                        }
                        catch (Exception ex)
                        {
                            if (!(ex is TranslationException) && !(ex is HttpRequestException) && !(ex is TaskCanceledException))
                                throw;
                            token.ThrowIfCancellationRequested();
                            networkIssue = ex is TranslationException ? ex.Message : "Google is unreachable. Check your internet connection.";
                            retryAfter = DateTime.UtcNow.AddSeconds(Math.Min(30, 2 << Math.Min(failures++, 4)));
                        }
                        pending = null;
                    }

                    var translated = new Dictionary<string, string>(StringComparer.Ordinal);
                    var detected = new List<string>();
                    foreach (string text in lines.Select(line => line.Text).Distinct(StringComparer.Ordinal))
                    {
                        TranslatedLine result;
                        if (!cache.TryGetValue(text, out result)) continue;
                        if (!string.IsNullOrEmpty(result.Language)) detected.Add(result.Language);
                        if (!string.Equals(text, result.Text, StringComparison.Ordinal))
                            translated.Add(text, result.Text);
                    }
                    overlay.Paint(area, lines, translated, controls, target);

                    if (pending == null && DateTime.UtcNow >= retryAfter)
                    {
                        requested = Translator.GetBatch(lines.Select(line => line.Text).Where(text => !cache.ContainsKey(text)));
                        if (requested.Length > 0)
                        {
                            pending = translator.TranslateLinesAsync(requested, source, target, token);
                            retryAfter = DateTime.UtcNow.AddMilliseconds(FrameInterval);
                        }
                    }

                    SetLiveStatus(lines.Length, translated.Count, networkIssue, pending != null, detected);
                    var delay = Task.Delay(Math.Max(30, interval - (int)clock.ElapsedMilliseconds), token);
                    if (cloud || pending == null || pending.IsCompleted)
                        await delay;
                    else
                        await Task.WhenAny(delay, pending);
                }
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(active, session))
                {
                    Stop();
                    status.Text = ex is InvalidOperationException ? ex.Message
                        : cloud && (ex is HttpRequestException || ex is TaskCanceledException) ? "Google Vision is unreachable. Check your internet connection."
                        : "Could not read or display this screen. Try another display or area.";
                }
            }
            if (pending != null)
            {
                try { await pending; }
                catch (Exception) { } // The session is ending; any pending result is discarded.
            }
            reader.Dispose();
            session.Dispose();
        }

        private void SetLiveStatus(int recognized, int translated, string issue, bool waiting, List<string> detected)
        {
            string message;
            if (issue != null) message = issue;
            else if (recognized == 0) message = "Live · Looking for text";
            else if (waiting && translated == 0) message = "Live · Translating new text…";
            else if (translated == 0) message = "Live · No visible translation changes";
            else message = "Live · Translation overlay active";

            var languages = detected.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (issue == null && languages.Length > 0)
            {
                var names = languages.Take(3).Select(code =>
                {
                    var item = targetList.Items.OfType<Choice>().FirstOrDefault(option => option.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
                    return item == null ? code : item.ToString();
                });
                message = "Live · Detected " + string.Join(", ", names) + (languages.Length > 3 ? " +" + (languages.Length - 3) : "");
            }
            if (status.Text != message) status.Text = message;
        }

        private void Stop()
        {
            if (active == null) return;
            var session = active;
            active = null;
            session.Cancel();
            if (overlay != null) overlay.Hide();
            status.Text = "Paused";
            UpdateRunning(false);
        }

        private void UpdateRunning(bool running)
        {
            startButton.Text = running ? "Pause translation" : "Start translation";
            sourceList.Enabled = targetList.Enabled = monitorList.Enabled = areaButton.Enabled = !running;
            UpdateArea();
        }

        private static Label AddLabel(Control parent, string text, int x, int y, int width, int height, Color color)
        {
            var label = new Label
            {
                Text = text, Bounds = new Rectangle(x, y, width, height), ForeColor = color,
                BackColor = Color.Transparent, UseMnemonic = false
            };
            parent.Controls.Add(label);
            return label;
        }

        private static LinkLabel AddLink(Control parent, string text, int x, int y, int width)
        {
            var link = new LinkLabel
            {
                Text = text, Bounds = new Rectangle(x, y, width, 22), LinkColor = Accent,
                ActiveLinkColor = Ink, VisitedLinkColor = Accent, LinkBehavior = LinkBehavior.HoverUnderline
            };
            parent.Controls.Add(link);
            return link;
        }

        private static ComboBox AddCombo(Control parent, int x, int y, int width)
        {
            var box = new ComboBox
            {
                Bounds = new Rectangle(x, y, width, 29), DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat, BackColor = Background, ForeColor = Ink,
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 24, MaxDropDownItems = 14
            };
            box.DrawItem += (sender, args) =>
            {
                bool inField = (args.State & DrawItemState.ComboBoxEdit) != 0;
                bool selected = (args.State & DrawItemState.Selected) != 0 && !inField;
                using (var fill = new SolidBrush(selected ? Border : Background))
                    args.Graphics.FillRectangle(fill, args.Bounds);
                if (args.Index < 0 || args.Index >= box.Items.Count) return;
                var bounds = Rectangle.Inflate(args.Bounds, -6, 0);
                TextRenderer.DrawText(args.Graphics, box.Items[args.Index].ToString(), box.Font, bounds,
                    box.Enabled ? Ink : Subtle, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (!inField) args.DrawFocusRectangle();
            };
            parent.Controls.Add(box);
            return box;
        }

        private static Button AddButton(Control parent, string text, int x, int y, int width, int height, bool accent)
        {
            var button = new Button
            {
                Text = text, Bounds = new Rectangle(x, y, width, height), FlatStyle = FlatStyle.Flat,
                BackColor = accent ? Accent : Background, ForeColor = accent ? Background : Ink,
                UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderSize = accent ? 0 : 1;
            button.FlatAppearance.BorderColor = Border;
            button.FlatAppearance.MouseOverBackColor = accent ? Color.FromArgb(255, 187, 230) : Border;
            parent.Controls.Add(button);
            return button;
        }

        private sealed class Choice
        {
            internal readonly string Code;
            private readonly string name;
            internal Choice(string name, string code) { this.name = name; Code = code; }
            public override string ToString() { return name; }
        }
    }
}
