using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Nota
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool demo = args.Contains("--demo");
            bool startedAtLogin = args.Contains(Startup.Argument);
            bool first;
            using (var mutex = new Mutex(true, demo ? @"Local\NotaMiniPlayer.Demo" : @"Local\NotaMiniPlayer", out first))
            {
                if (!first)
                {
                    if (startedAtLogin) return;
                    MessageBox.Show(demo ? "Демонстрация уже открыта." : "Нота уже запущена. Значок находится в области уведомлений.",
                        "Нота", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                using (var controller = new Controller(app, demo, startedAtLogin))
                    app.Run();
            }
        }
    }

    internal sealed class Controller : IDisposable
    {
        private readonly Application app;
        private readonly bool demo;
        private readonly PlayerView view;
        private readonly Settings settings;
        private readonly Playback playback;
        private readonly Forms.NotifyIcon tray;
        private readonly Forms.ToolStripMenuItem automaticItem;
        private readonly Icon icon;
        private readonly DispatcherTimer timer;
        private IntPtr sourceWindow;
        private bool wasInBackground, dismissed, manual, commandRunning, updatingMedia;
        private DateTime findAt, controlsAt, clearFeedbackAt, seekAt, clearSeekAt, volumeWriteAt;
        private string feedback;
        private double? requestedSeek, previewSeek;
        private float? requestedVolume, confirmingVolume;
        private bool? confirmingLike;
        private DateTime volumeDeadline, likeDeadline;
        private readonly DateTime initialArtworkDeadline = DateTime.UtcNow.AddMilliseconds(450);
        private AppVolume sound;
        private readonly MusicControls controls = new MusicControls();
        private bool updatingControls, muteRequested, refreshPanel;
        private bool? liked, desiredLike;
        private string currentTitle, currentArtist;
        private float demoLevel = .7f;
        private readonly Stopwatch demoClock = Stopwatch.StartNew();
        private int demoIndex;
        private double demoPosition = 84;
        private bool demoPlaying = true;

        private static readonly string[] DemoTitles = { "Северное сияние", "До рассвета", "Медленные волны" };
        private readonly bool[] demoLikes = new bool[DemoTitles.Length];
        private static readonly string[] DemoArtists = { "Полярный свет", "Тихий берег", "Северный ветер" };
        private static readonly int[] DemoDurations = { 222, 189, 249 };

        internal bool Exiting { get; private set; }

        internal Controller(Application app, bool demo, bool startedAtLogin = false)
        {
            this.app = app;
            this.demo = demo;
            settings = demo ? new Settings() : Settings.Read();
            view = new PlayerView(this, settings);
            timer = new DispatcherTimer(DispatcherPriority.Background, app.Dispatcher);
            timer.Interval = TimeSpan.FromMilliseconds(250);
            timer.Tick += Tick;
            if (demo)
            {
                sound = new AppVolume { Level = demoLevel };
                Draw();
                view.Show(IntPtr.Zero);
            }
            else
            {
                playback = new Playback();
                using (var stream = typeof(Controller).Assembly.GetManifestResourceStream("Nota.Icon.ico"))
                    icon = new Icon(stream);
                var menu = new Forms.ContextMenuStrip();
                menu.Opening += (sender, args) =>
                {
                    bool lightTheme = settings.LightTheme;
                    if (Forms.SystemInformation.HighContrast)
                    {
                        menu.RenderMode = Forms.ToolStripRenderMode.System;
                        menu.ResetBackColor();
                        menu.ResetForeColor();
                        return;
                    }
                    menu.Renderer = new MenuRenderer(lightTheme);
                    menu.BackColor = SurfaceColor(lightTheme);
                    menu.ForeColor = InkColor(lightTheme);
                };
                menu.Items.Add(new Forms.ToolStripMenuItem("Показать мини-плеер", null, (sender, args) => ShowManually()));
                menu.Items.Add(new Forms.ToolStripMenuItem("Открыть Яндекс Музыку", null, (sender, args) => OpenSource()));
                automaticItem = new Forms.ToolStripMenuItem("Показывать при сворачивании", null, (sender, args) =>
                {
                    settings.AutoShow = !settings.AutoShow;
                    automaticItem.Checked = settings.AutoShow;
                    settings.Save();
                    UpdateWindow();
                }) { Checked = settings.AutoShow };
                menu.Items.Add(automaticItem);
                var pin = new Forms.ToolStripMenuItem("Поверх окон", null, (sender, args) => ToggleTopmost());
                menu.Opening += (sender, args) => pin.Checked = settings.Topmost;
                menu.Items.Add(pin);
                var light = new Forms.ToolStripMenuItem("Светлая тема") { Checked = settings.LightTheme };
                light.Click += (sender, args) => ToggleTheme();
                menu.Opening += (sender, args) => light.Checked = settings.LightTheme;
                menu.Items.Add(light);
                var startupItem = new Forms.ToolStripMenuItem("Запускать при входе в Windows");
                menu.Opening += (sender, args) => startupItem.Checked = Startup.IsEnabled();
                startupItem.Click += (sender, args) =>
                {
                    if (!Startup.SetEnabled(!startupItem.Checked))
                        MessageBox.Show("Не удалось изменить настройку автозапуска.", "Нота",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                    startupItem.Checked = Startup.IsEnabled();
                };
                menu.Items.Add(startupItem);
                var about = new Forms.ToolStripMenuItem("О DAKIR", null, (sender, args) => ShowDakir());
                menu.Items.Add(about);
                var check = new Forms.ToolStripMenuItem("Проверить обновления (нужен интернет)");
                check.Click += async (sender, args) =>
                {
                    check.Enabled = false;
                    try { await Package.CheckAsync(); }
                    finally { if (!Exiting) check.Enabled = true; }
                };
                menu.Items.Add(check);
                menu.Items.Add(new Forms.ToolStripMenuItem("Удалить Ноту…", null, (sender, args) =>
                {
                    if (Package.Remove()) Exit();
                }));
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add(new Forms.ToolStripMenuItem("Выход", null, (sender, args) => Exit()));
                tray = new Forms.NotifyIcon { Icon = icon, Text = "Нота — мини-плеер", ContextMenuStrip = menu, Visible = true };
                tray.DoubleClick += (sender, args) => ShowManually();
                if (!startedAtLogin)
                    tray.ShowBalloonTip(3000, "Нота запущена", "Включите трек и сверните Яндекс Музыку. Настройки доступны в области уведомлений.",
                        Forms.ToolTipIcon.None);
                UpdateWindow();
            }
            timer.Start();
        }

        private void Tick(object sender, EventArgs args)
        {
            var now = DateTime.UtcNow;
            if (!demo)
            {
                UpdateWindow();
                RefreshMedia();
                UpdateControls();
            }
            if (!view.Window.IsVisible) return;

            if (requestedSeek.HasValue && now >= seekAt && !commandRunning)
            {
                var position = requestedSeek.Value;
                requestedSeek = null;
                Command(MediaCommand.Seek, position);
            }
            Draw();
        }

        private async void RefreshMedia()
        {
            if (updatingMedia) return;
            updatingMedia = true;
            try
            {
                await playback.UpdateAsync();
                if (Exiting) return;
                if (view.Window.IsVisible) Draw();
                else if (wasInBackground && playback.HasCover) UpdateWindow();
            }
            finally { updatingMedia = false; }
        }

        private void UpdateWindow()
        {
            if (DateTime.UtcNow >= findAt || (sourceWindow != IntPtr.Zero && !WindowsSource.Exists(sourceWindow)))
            {
                var found = WindowsSource.FindWindow();
                if (found != sourceWindow)
                {
                    sound = null;
                    liked = desiredLike = null;
                    requestedVolume = confirmingVolume = null;
                    confirmingLike = null;
                    muteRequested = false;
                    controlsAt = DateTime.MinValue;
                    sourceWindow = found;
                }
                findAt = DateTime.UtcNow.AddMilliseconds(800);
            }
            bool inBackground = WindowsSource.IsMinimizedOrHidden(sourceWindow);
            if (!inBackground)
            {
                dismissed = false;
                if (wasInBackground) manual = false;
            }
            wasInBackground = inBackground;
            if (manual || (settings.AutoShow && inBackground && !dismissed))
            {
                if (!view.Window.IsVisible)
                {
                    if (!manual && !playback.HasCover && DateTime.UtcNow < initialArtworkDeadline) return;
                    refreshPanel = true;
                    if (!requestedVolume.HasValue && !confirmingVolume.HasValue) sound = null;
                    controlsAt = DateTime.MinValue;
                    liked = null;
                    Draw();
                    view.Show(sourceWindow);
                }
            }
            else if (view.Window.IsVisible) Hide();
        }

        private void Hide()
        {
            view.Window.Hide();
            requestedSeek = previewSeek = null;
        }

        private static Color SurfaceColor(bool light)
        {
            return ColorTranslator.FromHtml(light ? "#FFFFFF" : "#191621");
        }

        private static Color InkColor(bool light)
        {
            return ColorTranslator.FromHtml(light ? "#120B1F" : "#F8F5FF");
        }

        private static Color AccentColor(bool light)
        {
            return ColorTranslator.FromHtml(light ? "#6335AD" : "#C4A6FF");
        }

        private sealed class MenuRenderer : Forms.ToolStripProfessionalRenderer
        {
            private readonly bool light;

            internal MenuRenderer(bool isLight)
            {
                light = isLight;
                RoundedEdges = false;
            }

            protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
            {
                e.Graphics.Clear(SurfaceColor(light));
            }

            protected override void OnRenderImageMargin(Forms.ToolStripRenderEventArgs e) { }

            protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected) return;
                using (var fill = new SolidBrush(ColorTranslator.FromHtml(light ? "#EEE6FF" : "#332747")))
                    e.Graphics.FillRectangle(fill, 0, 0, e.Item.Width, e.Item.Height);
                using (var pen = new Pen(AccentColor(light), 2))
                    e.Graphics.DrawRectangle(pen, 1, 1, e.Item.Width - 2, e.Item.Height - 2);
            }

            protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Selected ? AccentColor(light) : InkColor(light);
                base.OnRenderItemText(e);
            }
        }

        internal void ToggleTheme()
        {
            settings.LightTheme = !settings.LightTheme;
            view.ApplyTheme(settings.LightTheme);
            if (!demo) settings.Save();
            Draw();
        }

        internal void ShowDakir()
        {
            using (var stream = typeof(Controller).Assembly.GetManifestResourceStream(settings.LightTheme ? "Nota.DakirLight.png" : "Nota.Dakir.png"))
            using (var logo = Image.FromStream(stream))
            using (var dialog = new Forms.Form())
            {
                dialog.Text = "Нота · О DAKIR";
                dialog.StartPosition = Forms.FormStartPosition.CenterScreen;
                dialog.FormBorderStyle = Forms.FormBorderStyle.FixedDialog;
                dialog.MinimizeBox = dialog.MaximizeBox = false;
                dialog.BackColor = SurfaceColor(settings.LightTheme);
                dialog.ForeColor = InkColor(settings.LightTheme);
                int unit = dialog.Font.Height;
                dialog.ClientSize = new System.Drawing.Size(28 * unit, 19 * unit);
                dialog.Controls.Add(new Forms.PictureBox {
                    Image = logo, SizeMode = Forms.PictureBoxSizeMode.Zoom,
                    Bounds = new Rectangle(2*unit, unit, 12*unit, 4*unit)
                });
                dialog.Controls.Add(new Forms.Label {
                    Text = "Инженерия повседневности.\nАлексей Фомин · @Dakirchik\n\nС Нотой можно управлять музыкой, не переключаясь между окнами.",
                    Bounds = new Rectangle(2*unit, 6*unit, 24*unit, 8*unit)
                });
                AddProfile(dialog, "Сайт ↗", "https://dakir.tech/", 2*unit);
                AddProfile(dialog, "Telegram ↗", "https://t.me/dakirtech", 12*unit);
                dialog.KeyPreview = true;
                dialog.KeyDown += (s,e) => { if (e.KeyCode == Forms.Keys.Escape) dialog.Close(); };
                dialog.ShowDialog();
            }
        }

        private void AddProfile(Forms.Form parent, string name, string url, int left)
        {
            var link = new Forms.LinkLabel {
                AutoSize = true, Text = name, Left = left, Top = parent.Font.Height * 15,
                LinkColor = AccentColor(settings.LightTheme), ActiveLinkColor = parent.ForeColor
            };
            link.LinkClicked += (s,e) => {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch (System.ComponentModel.Win32Exception) { Forms.MessageBox.Show(parent, url, "О DAKIR"); }
            };
            parent.Controls.Add(link);
        }

        private void ShowManually()
        {
            manual = true;
            dismissed = false;
            UpdateWindow();
        }

        internal void Dismiss()
        {
            if (demo) { Exit(); return; }
            dismissed = true;
            manual = false;
            Hide();
        }

        internal void OpenSource()
        {
            if (demo) return;
            if (!WindowsSource.Restore(sourceWindow) && !WindowsSource.Restore(WindowsSource.FindWindow()))
            {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\" + WindowsSource.AppId)
                        { UseShellExecute = true });
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    SetFeedback("Не удалось открыть приложение");
                    return;
                }
            }
            Dismiss();
        }

        internal void ToggleTopmost()
        {
            settings.Topmost = !settings.Topmost;
            view.Window.Topmost = settings.Topmost;
            if (settings.Topmost && view.Window.IsVisible) WindowsSource.PinWithoutActivation(view.Window);
            if (!demo) settings.Save();
            Draw();
        }

        internal void SavePlacement(WindowPlacement placement)
        {
            settings.Placement = placement;
            if (!demo) settings.Save();
        }

        internal void SaveSize()
        {
            if (!demo) settings.Save();
        }

        internal void RequestSeek(double position)
        {
            requestedSeek = previewSeek = position;
            seekAt = DateTime.UtcNow.AddMilliseconds(130);
            clearSeekAt = DateTime.UtcNow.AddMilliseconds(950);
        }

        internal async void Command(MediaCommand command, double position = 0)
        {
            if (commandRunning) return;
            if (command != MediaCommand.Seek) requestedSeek = previewSeek = null;
            if (demo)
            {
                if (command == MediaCommand.PlayPause)
                {
                    demoPosition = DemoPosition();
                    demoPlaying = !demoPlaying;
                }
                else if (command == MediaCommand.Seek) demoPosition = position;
                else
                {
                    var direction = command == MediaCommand.Next ? 1 : -1;
                    demoIndex = (demoIndex + direction + DemoTitles.Length) % DemoTitles.Length;
                    demoPosition = 0;
                }
                demoClock.Restart();
                previewSeek = null;
                Draw();
                return;
            }
            if (command == MediaCommand.Seek && !view.CanSeek) return;
            commandRunning = true;
            try
            {
                if (!await playback.SendAsync(command, position) && !Exiting)
                {
                    previewSeek = null;
                    SetFeedback("Команда недоступна");
                }
            }
            finally { commandRunning = false; }
        }

        internal void RequestVolume(float level)
        {
            if (sound == null) return;
            level = (float)Math.Round(level, 2);
            sound = new AppVolume { Level = level };
            if (demo) return;
            confirmingVolume = null;
            // Throttle from the first move. Resetting the deadline on every
            // pointer event would postpone all writes until the drag ended.
            if (!requestedVolume.HasValue) volumeWriteAt = DateTime.UtcNow.AddMilliseconds(60);
            requestedVolume = level;
            muteRequested = false;
        }

        internal void FlushVolume()
        {
            if (demo || !requestedVolume.HasValue) return;
            volumeWriteAt = DateTime.MinValue;
            UpdateControls();
        }

        internal void ToggleMute()
        {
            if (sound == null) return;
            if (demo)
            {
                if (!sound.Muted) demoLevel = sound.Level;
                sound.Level = sound.Muted ? demoLevel : 0;
            }
            else
            {
                requestedVolume = confirmingVolume = null;
                muteRequested = true;
                UpdateControls();
            }
            Draw();
        }

        internal void ToggleFavorite()
        {
            if (demo) demoLikes[demoIndex] = !demoLikes[demoIndex];
            else if (liked.HasValue && !desiredLike.HasValue)
            {
                desiredLike = !liked.Value;
                UpdateControls();
            }
            Draw();
        }

        private async void UpdateControls()
        {
            if (updatingControls || Exiting || sourceWindow == IntPtr.Zero) return;
            var now = DateTime.UtcNow;
            var level = requestedVolume;
            var toggleMute = muteRequested;
            var favorite = desiredLike;
            bool write = level.HasValue || toggleMute || favorite.HasValue;
            if (level.HasValue && now < volumeWriteAt) return;
            if (!write && now < controlsAt) return;

            // Prime the accessibility tree while Music is open. Some versions
            // of Electron cannot initialize it for the first time when minimized.
            var target = sourceWindow;
            bool rescan = refreshPanel || favorite.HasValue;
            refreshPanel = false;
            var title = currentTitle;
            var artist = currentArtist;
            updatingControls = true;
            requestedVolume = null;
            muteRequested = false;
            try
            {
                var state = await Task.Run(() => controls.UpdateAsync(target, level, toggleMute, favorite, rescan));
                if (Exiting || target != sourceWindow) return;
                now = DateTime.UtcNow;
                // Minimized Electron windows can publish the old value for several
                // ticks. Retain the preview briefly, then trust the actual control.
                if (!requestedVolume.HasValue && !muteRequested)
                {
                    if (level.HasValue && state.VolumeSent)
                    {
                        confirmingVolume = level;
                        volumeDeadline = now.AddSeconds(2);
                    }
                    if (confirmingVolume.HasValue)
                    {
                        if (state.Sound != null && Math.Abs(state.Sound.DisplayLevel - confirmingVolume.Value) < .005)
                            confirmingVolume = null;
                        else if (now >= volumeDeadline)
                        {
                            confirmingVolume = null;
                            SetFeedback("Громкость не изменилась");
                        }
                    }
                    if (!confirmingVolume.HasValue) sound = state.Sound;
                }
                if (title == currentTitle && artist == currentArtist)
                {
                    if (favorite.HasValue)
                    {
                        desiredLike = null;
                        if (state.LikeSent)
                        {
                            confirmingLike = favorite;
                            likeDeadline = now.AddSeconds(3);
                            refreshPanel = true;
                        }
                        else if (favorite != state.Liked) SetFeedback("Отметка недоступна");
                    }
                    if (confirmingLike.HasValue && confirmingLike != state.Liked && now >= likeDeadline)
                    {
                        confirmingLike = null;
                        SetFeedback("Отметка не изменилась");
                    }
                    if (confirmingLike == state.Liked) confirmingLike = null;
                    liked = confirmingLike.HasValue ? null : state.Liked;
                }
                if ((level.HasValue || toggleMute) && !state.VolumeSent)
                    SetFeedback("Громкость недоступна");
                bool waiting = write || confirmingVolume.HasValue || confirmingLike.HasValue;
                controlsAt = refreshPanel ? DateTime.MinValue :
                    now.AddMilliseconds(waiting ? 160 : view.Window.IsVisible ? 450 : 3000);
                if (view.Window.IsVisible) Draw();
            }
            finally { updatingControls = false; }
        }

        private void SetFeedback(string message)
        {
            feedback = message;
            clearFeedbackAt = DateTime.UtcNow.AddSeconds(2.5);
            Draw();
        }

        private double DemoPosition()
        {
            return Math.Min(DemoDurations[demoIndex], demoPosition + (demoPlaying ? demoClock.Elapsed.TotalSeconds : 0));
        }

        private void Draw()
        {
            var now = DateTime.UtcNow;
            if (now >= clearFeedbackAt) feedback = null;
            if (!requestedSeek.HasValue && now >= clearSeekAt) previewSeek = null;
            var track = demo ? new NowPlaying
            {
                Title = DemoTitles[demoIndex], Artist = DemoArtists[demoIndex], Duration = DemoDurations[demoIndex],
                Position = DemoPosition(), Playing = demoPlaying, CanPlayPause = true, CanNext = true,
                CanPrevious = true, CanSeek = true
            } : playback.Read();
            if (currentTitle != track.Title || currentArtist != track.Artist)
            {
                refreshPanel = true;
                currentTitle = track.Title;
                currentArtist = track.Artist;
                liked = desiredLike = confirmingLike = null;
                controlsAt = DateTime.MinValue;
            }
            var mark = demo ? demoLikes[demoIndex] : liked;
            view.Render(track, sound, mark, demo, !demo && playback.Unavailable, settings.Topmost, feedback,
                previewSeek, desiredLike.HasValue || confirmingLike.HasValue);
        }

        private void Exit()
        {
            Exiting = true;
            app.Shutdown();
        }

        public void Dispose()
        {
            timer.Stop();
            if (playback != null) playback.Dispose();
            if (tray != null)
            {
                tray.Visible = false;
                tray.ContextMenuStrip.Dispose();
                tray.Dispose();
                icon.Dispose();
            }
        }
    }
}
