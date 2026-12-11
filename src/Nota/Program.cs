using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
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
        private bool wasMinimized, dismissed, manual, commandRunning, updatingMedia;
        private DateTime findAt, volumeAt, clearFeedbackAt, seekAt, clearSeekAt, volumeWriteAt;
        private string feedback;
        private double? requestedSeek, previewSeek;
        private float? requestedVolume;
        private AppVolume sound;
        private readonly Stopwatch demoClock = Stopwatch.StartNew();
        private int demoIndex;
        private double demoPosition = 84;
        private bool demoPlaying = true;

        private static readonly string[] DemoTitles = { "Северное сияние", "До рассвета", "Медленные волны" };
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
                sound = new AppVolume { Level = .7f };
                Draw();
                view.Show(IntPtr.Zero);
            }
            else
            {
                playback = new Playback();
                using (var stream = typeof(Controller).Assembly.GetManifestResourceStream("Nota.Icon.ico"))
                    icon = new Icon(stream);
                var menu = new Forms.ContextMenuStrip();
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
            }
            if (!view.Window.IsVisible) return;

            if (requestedVolume.HasValue && now >= volumeWriteAt)
            {
                var level = requestedVolume.Value;
                requestedVolume = null;
                ApplyVolume(level, false);
            }
            if (requestedSeek.HasValue && now >= seekAt && !commandRunning)
            {
                var position = requestedSeek.Value;
                requestedSeek = null;
                Command(MediaCommand.Seek, position);
            }
            if (!demo && !requestedVolume.HasValue && now >= volumeAt)
            {
                sound = AppVolume.Read();
                volumeAt = now.AddSeconds(1);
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
                if (!Exiting && view.Window.IsVisible) Draw();
            }
            finally { updatingMedia = false; }
        }

        private void UpdateWindow()
        {
            if (DateTime.UtcNow >= findAt || (sourceWindow != IntPtr.Zero && !WindowsSource.Exists(sourceWindow)))
            {
                sourceWindow = WindowsSource.FindWindow();
                findAt = DateTime.UtcNow.AddMilliseconds(800);
            }
            bool minimized = WindowsSource.IsMinimized(sourceWindow);
            if (!minimized)
            {
                dismissed = false;
                if (wasMinimized) manual = false;
            }
            wasMinimized = minimized;
            if (manual || (settings.AutoShow && minimized && !dismissed))
            {
                if (!view.Window.IsVisible) { Draw(); view.Show(sourceWindow); }
            }
            else if (view.Window.IsVisible) Hide();
        }

        private void Hide()
        {
            view.Window.Hide();
            requestedSeek = previewSeek = null;
            if (requestedVolume.HasValue)
            {
                ApplyVolume(requestedVolume.Value, false);
                requestedVolume = null;
            }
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
            requestedVolume = level;
            volumeWriteAt = DateTime.UtcNow.AddMilliseconds(100);
            if (sound != null) sound = new AppVolume { Level = level, Muted = false };
        }

        internal void ToggleMute()
        {
            if (sound == null) return;
            ApplyVolume(requestedVolume, !sound.Muted);
            requestedVolume = null;
            Draw();
        }

        private void ApplyVolume(float? level, bool muted)
        {
            if (demo || AppVolume.Set(level, muted))
            {
                sound = new AppVolume { Level = level ?? (sound == null ? 0 : sound.Level), Muted = muted };
                return;
            }
            sound = null;
            SetFeedback("Аудиосеанс недоступен");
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
            view.Render(track, sound, demo, !demo && playback.Unavailable, settings.Topmost, feedback, previewSeek);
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
