using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Nota
{
    internal sealed class PlayerView
    {
        private readonly TextBlock status, title, artist, elapsed, duration, compactTitle, compactDetail, volumePercent, fullVolumePercent;
        private readonly Border cover, compactCover, frame, volumeAnchor, volumePopupSurface;
        private readonly Grid compactLayout, expandedLayout;
        private readonly System.Windows.Shapes.Ellipse statusDot;
        private readonly System.Windows.Shapes.Path playIcon, compactPlayIcon, pinIcon, volumeIcon, compactVolumeIcon;
        private readonly Button previous, play, next, restore, mute, pin, compactPlay, expand, collapse;
        private readonly Button favorite, compactFavorite, theme;
        private readonly Button compactPrevious, compactNext, compactVolumeButton;
        private readonly Slider seek, volume, compactSeek, compactVolume;
        private readonly Thumb resizeCorner;
        private readonly Popup volumePopup;
        private readonly DispatcherTimer volumeCloseTimer, positionSaveTimer;
        private readonly Brush placeholder, demoCover;
        private Brush accent, muted;

        internal void ApplyTheme(bool light)
        {
            var palette = Window.Resources;
            palette["Action"] = Paint("#FFB020");
            palette["SurfaceBrush"] = Paint(light ? "#FFFFFF" : "#191621");
            palette["Ink"] = palette["Icon"] = Paint(light ? "#120B1F" : "#F8F5FF");
            palette["Muted"] = muted = Paint(light ? "#60586F" : "#B9B3C9");
            palette["Accent"] = accent = Paint(light ? "#6335AD" : "#C4A6FF");
            palette["Dim"] = palette["Edge"] = Paint(light ? "#776C88" : "#888095");
            palette["Outline"] = Paint(light ? "#DFDAE9" : "#353040");
            palette["Raised"] = Paint(light ? "#F2EFF8" : "#23202E");
            palette["Tint"] = Paint(light ? "#EEE6FF" : "#332747");
            Label(theme, light ? "Тёмная тема" : "Светлая тема");
            Find<System.Windows.Shapes.Path>("ThemeIcon").Data = Geometry.Parse(light
                ? "M 8,2 A 7,7 0 1 0 16,10 A 6.5,6.5 0 0 1 8,2 Z"
                : "M 13,9 A 4,4 0 1 1 5,9 A 4,4 0 1 1 13,9 M 9,1 V 2.5 M 9,15.5 V 17 M 1,9 H 2.5 M 15.5,9 H 17 M 3,3 L 4.5,4.5 M 13.5,13.5 L 15,15 M 3,15 L 4.5,13.5 M 13.5,4.5 L 15,3");
            var resource = light ? "Nota.DakirLight.png" : "Nota.Dakir.png";
            using (var stream = typeof(PlayerView).Assembly.GetManifestResourceStream(resource))
            {
                var logo = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Find<Image>("BrandMark").Source = logo;
            }
        }

        private static Brush Paint(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
        private static readonly Geometry PlayShape = Geometry.Parse("M 5,2.5 L 15,9 L 5,15.5 Z");
        private static readonly Geometry PauseShape = Geometry.Parse("M 4,3 H 7.4 V 15 H 4 Z M 10.6,3 H 14 V 15 H 10.6 Z");
        private static readonly Geometry VolumeShape = Geometry.Parse("M 2,7 H 5 L 8.5,4 V 14 L 5,11 H 2 Z M 11,7 Q 13,9 11,11 M 13,5 Q 17,9 13,13");
        private static readonly Geometry MuteShape = Geometry.Parse("M 2,7 H 5 L 8.5,4 V 14 L 5,11 H 2 Z M 11.5,7 L 15,11 M 15,7 L 11.5,11");
        private bool updating, keyboardVolume, positioning;
        private Slider seeking;
        private object shownArt;
        private DateTime? missingArtSince;
        private WindowPlacement? placement;
        private readonly Settings settings;
        private System.Drawing.Point resizeStart;
        private double startWidth, startHeight;
        private bool resizeFromLeft, resizeFromTop;
        private const double ExpandWidth = 358;
        private const double CollapseWidth = 342;

        internal readonly Window Window;
        internal bool CanSeek { get { return seek.IsEnabled; } }

        internal PlayerView(Controller controller, Settings settings)
        {
            this.settings = settings;
            placement = settings.Placement;
            using (var stream = typeof(PlayerView).Assembly.GetManifestResourceStream("Nota.Player.xaml"))
                Window = (Window)XamlReader.Load(stream);
            frame = Find<Border>("Frame");
            compactLayout = Find<Grid>("CompactLayout");
            expandedLayout = Find<Grid>("ExpandedLayout");
            compactTitle = Find<TextBlock>("CompactTitle");
            compactDetail = Find<TextBlock>("CompactDetail");
            compactCover = Find<Border>("CompactCover");
            compactPlayIcon = Find<System.Windows.Shapes.Path>("CompactPlayIcon");
            compactPlay = Find<Button>("CompactPlay");
            compactPrevious = Find<Button>("CompactPrevious");
            compactNext = Find<Button>("CompactNext");
            compactSeek = Find<Slider>("CompactSeek");
            resizeCorner = Find<Thumb>("ResizeCorner");
            compactVolumeButton = Find<Button>("CompactVolumeButton");
            compactVolumeIcon = Find<System.Windows.Shapes.Path>("CompactVolumeIcon");
            compactVolume = Find<Slider>("CompactVolume");
            volumeAnchor = Find<Border>("CompactVolumeAnchor");
            volumePopup = Find<Popup>("VolumePopup");
            volumePopupSurface = Find<Border>("VolumePopupSurface");
            volumePercent = Find<TextBlock>("VolumePercent");
            expand = Find<Button>("Expand");
            collapse = Find<Button>("Collapse");
            status = Find<TextBlock>("Status");
            title = Find<TextBlock>("TrackName");
            artist = Find<TextBlock>("Artist");
            elapsed = Find<TextBlock>("Elapsed");
            duration = Find<TextBlock>("Duration");
            cover = Find<Border>("Cover");
            statusDot = Find<System.Windows.Shapes.Ellipse>("StatusDot");
            playIcon = Find<System.Windows.Shapes.Path>("PlayIcon");
            pinIcon = Find<System.Windows.Shapes.Path>("PinIcon");
            volumeIcon = Find<System.Windows.Shapes.Path>("VolumeIcon");
            previous = Find<Button>("Previous");
            play = Find<Button>("Play");
            next = Find<Button>("Next");
            restore = Find<Button>("Restore");
            mute = Find<Button>("Mute");
            pin = Find<Button>("Pin");
            seek = Find<Slider>("Seek");
            volume = Find<Slider>("Volume");
            favorite = Find<Button>("Favorite");
            compactFavorite = Find<Button>("CompactFavorite");
            theme = Find<Button>("Theme");
            fullVolumePercent = Find<TextBlock>("FullVolumePercent");
            ApplyTheme(settings.LightTheme);
            Window.SourceInitialized += (sender, args) => WindowsSource.AttachSnapping(Window);
            theme.Click += (sender, args) => controller.ToggleTheme();
            Find<Button>("About").Click += (sender, args) => controller.ShowDakir();
            favorite.Click += (sender, args) => controller.ToggleFavorite();
            compactFavorite.Click += (sender, args) => controller.ToggleFavorite();
            placeholder = Art(false);
            demoCover = Art(true);

            positionSaveTimer = new DispatcherTimer(DispatcherPriority.Background, Window.Dispatcher)
                { Interval = TimeSpan.FromMilliseconds(200) };
            positionSaveTimer.Tick += (sender, args) => SavePlacement(controller);
            Window.LocationChanged += (sender, args) =>
            {
                if (positioning || !Window.IsVisible) return;
                var location = WindowsSource.ReadPlacement(Window);
                if (!location.HasValue) return;
                this.placement = location;
                UpdateResizeCorner();
                positionSaveTimer.Stop();
                positionSaveTimer.Start();
            };
            Window.MouseLeftButtonDown += (sender, args) =>
            {
                if (args.LeftButton != MouseButtonState.Pressed || IsControl(args.OriginalSource as Visual)) return;
                CloseVolume();
                try { Window.DragMove(); }
                catch (InvalidOperationException) { return; }
            };
            expand.Click += (sender, args) => SetExpanded(true, controller);
            collapse.Click += (sender, args) => SetExpanded(false, controller);
            resizeCorner.DragStarted += (sender, args) =>
            {
                CloseVolume();
                CancelSeek();
                resizeStart = System.Windows.Forms.Cursor.Position;
                startWidth = Window.Width;
                startHeight = Window.Height;
                resizeFromLeft = placement.Value.Right;
                resizeFromTop = placement.Value.Bottom;
            };
            resizeCorner.DragDelta += (sender, args) => ResizeFromPointer();
            resizeCorner.DragCompleted += (sender, args) =>
            {
                var size = new Size(Window.Width, Window.Height);
                if (settings.Expanded) settings.FullSize = size;
                else settings.CompactSize = size;
                controller.SaveSize();
            };
            compactPlay.Click += (sender, args) => controller.Command(MediaCommand.PlayPause);
            compactPrevious.Click += (sender, args) => controller.Command(MediaCommand.Previous);
            compactNext.Click += (sender, args) => controller.Command(MediaCommand.Next);
            compactVolumeButton.Click += (sender, args) => controller.ToggleMute();
            previous.Click += (sender, args) => controller.Command(MediaCommand.Previous);
            play.Click += (sender, args) => controller.Command(MediaCommand.PlayPause);
            next.Click += (sender, args) => controller.Command(MediaCommand.Next);
            mute.Click += (sender, args) => controller.ToggleMute();
            restore.Click += (sender, args) => controller.OpenSource();
            pin.Click += (sender, args) => controller.ToggleTopmost();
            Find<Button>("Dismiss").Click += (sender, args) => controller.Dismiss();
            Window.Closing += (sender, args) =>
            {
                if (positionSaveTimer.IsEnabled) SavePlacement(controller);
                if (!controller.Exiting) { args.Cancel = true; controller.Dismiss(); }
            };
            Window.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Escape)
                {
                    if (volumePopup.IsOpen)
                    {
                        CloseVolume();
                        compactVolumeButton.Focus();
                    }
                    else controller.Dismiss();
                    args.Handled = true;
                }
                if (args.Key == Key.Space && play.IsEnabled && !(Keyboard.FocusedElement is Button) &&
                    !(Keyboard.FocusedElement is Slider))
                {
                    controller.Command(MediaCommand.PlayPause);
                    args.Handled = true;
                }
            };
            AttachSlider(seek, controller, true);
            AttachSlider(compactSeek, controller, true);
            AttachSlider(volume, controller, false);
            AttachSlider(compactVolume, controller, false);

            volumeCloseTimer = new DispatcherTimer(DispatcherPriority.Input, Window.Dispatcher)
                { Interval = TimeSpan.FromMilliseconds(220) };
            volumeCloseTimer.Tick += (sender, args) =>
            {
                volumeCloseTimer.Stop();
                if (!volumeAnchor.IsMouseOver && !volumePopupSurface.IsMouseOver && !compactVolume.IsMouseCaptureWithin &&
                    !(keyboardVolume && volumePopupSurface.IsKeyboardFocusWithin))
                    CloseVolume();
            };
            volumeAnchor.MouseEnter += (sender, args) =>
            {
                volumeCloseTimer.Stop();
                if (compactVolumeButton.IsEnabled) volumePopup.IsOpen = true;
            };
            volumeAnchor.MouseLeave += (sender, args) => volumeCloseTimer.Start();
            volumePopupSurface.MouseEnter += (sender, args) => volumeCloseTimer.Stop();
            volumePopupSurface.MouseLeave += (sender, args) => volumeCloseTimer.Start();
            volumePopupSurface.LostKeyboardFocus += (sender, args) => volumeCloseTimer.Start();
            compactVolume.LostMouseCapture += (sender, args) => volumeCloseTimer.Start();
            compactVolumeButton.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Up) return;
                keyboardVolume = true;
                volumePopup.IsOpen = true;
                compactVolume.Focus();
                args.Handled = true;
            };
            volumePopupSurface.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Escape) return;
                CloseVolume();
                compactVolumeButton.Focus();
                args.Handled = true;
            };
            Window.IsVisibleChanged += (sender, args) =>
            {
                if (Window.IsVisible) return;
                CancelSeek();
                if (volume.IsMouseCaptured) volume.ReleaseMouseCapture();
                if (resizeCorner.IsDragging) resizeCorner.CancelDrag();
                CloseVolume();
                if (positionSaveTimer.IsEnabled) SavePlacement(controller);
            };
            ApplyLayout(settings.Expanded);
            ApplySize(settings.Expanded ? settings.FullSize : settings.CompactSize);
        }

        internal void Show(IntPtr sourceWindow)
        {
            if (Window.IsVisible) return;
            positioning = true;
            try
            {
                new WindowInteropHelper(Window).EnsureHandle();
                if (!placement.HasValue) placement = WindowsSource.DefaultPlacement(Window, sourceWindow);
                UpdateResizeCorner();
                ApplySize(settings.Expanded ? settings.FullSize : settings.CompactSize);
                Window.Topmost = settings.Topmost;
                Window.Show();
                if (settings.Topmost) WindowsSource.PinWithoutActivation(Window);
            }
            finally { positioning = false; }
        }

        private void SetExpanded(bool expanded, Controller controller)
        {
            var currentToggle = expanded ? expand : collapse;
            bool transferFocus = currentToggle.IsKeyboardFocused;
            CancelSeek();
            CloseVolume();
            ApplyLayout(expanded);
            ApplySize(expanded ? settings.FullSize : settings.CompactSize);
            controller.SaveSize();
            if (transferFocus) (expanded ? collapse : expand).Focus();
        }

        private void ApplyLayout(bool expanded)
        {
            settings.Expanded = expanded;
            compactLayout.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
            expandedLayout.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            frame.CornerRadius = new CornerRadius(expanded ? 24 : 16);
        }

        private void ApplySize(Size requested)
        {
            bool expanded = settings.Expanded;
            double minWidth = expanded ? CollapseWidth : 278;
            double minHeight = expanded ? 248 : 66;
            double maxWidth = expanded ? 580 : ExpandWidth - 1;
            double maxHeight = expanded ? 360 : 100;
            bool hasWindow = placement.HasValue && new WindowInteropHelper(Window).Handle != IntPtr.Zero;
            if (hasWindow)
            {
                var room = WindowsSource.AvailableSize(Window, placement.Value);
                maxWidth = Math.Min(maxWidth, room.Width);
                maxHeight = Math.Min(maxHeight, room.Height);
            }
            bool wasPositioning = positioning;
            positioning = true;
            try
            {
                Window.Width = Math.Max(minWidth, Math.Min(maxWidth, requested.Width));
                Window.Height = Math.Max(minHeight, Math.Min(maxHeight, requested.Height));
                if (expanded)
                {
                    // Reserve the square before the first layout pass, even with no image.
                    cover.Width = cover.Height = Math.Min(Math.Min(146, Window.Width * .26),
                        80 + (Window.Height - minHeight) * .625);
                    bool large = Window.Width >= 460 && Window.Height >= 290;
                    title.FontSize = large ? 25 : 20;
                    artist.FontSize = large ? 15 : 12.5;
                    play.Width = play.Height = large ? 52 : 44;
                    play.Margin = new Thickness(large ? 14 : 6, 0, large ? 14 : 6, 0);
                }
                if (hasWindow) WindowsSource.Position(Window, placement.Value);
            }
            finally { positioning = wasPositioning; }
        }

        private void ResizeFromPointer()
        {
            var pointer = System.Windows.Forms.Cursor.Position;
            var scale = PresentationSource.FromVisual(Window).CompositionTarget.TransformToDevice;
            var width = startWidth + (pointer.X - resizeStart.X) / scale.M11 * (resizeFromLeft ? -1 : 1);
            bool expanded = settings.Expanded ? width >= CollapseWidth : width >= ExpandWidth;
            if (expanded != settings.Expanded)
            {
                ApplyLayout(expanded);
                resizeStart.Y = pointer.Y;
                startHeight = expanded ? settings.FullSize.Height : settings.CompactSize.Height;
            }
            var height = startHeight + (pointer.Y - resizeStart.Y) / scale.M22 * (resizeFromTop ? -1 : 1);
            ApplySize(new Size(Math.Max(0, width), Math.Max(0, height)));
        }

        private void UpdateResizeCorner()
        {
            var anchor = placement.Value;
            resizeCorner.HorizontalAlignment = anchor.Right ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            resizeCorner.VerticalAlignment = anchor.Bottom ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            resizeCorner.Cursor = anchor.Right == anchor.Bottom ? Cursors.SizeNWSE : Cursors.SizeNESW;
            resizeCorner.Tag = new ScaleTransform(anchor.Right ? 1 : -1, anchor.Bottom ? 1 : -1);
        }

        private static bool IsControl(Visual element)
        {
            for (DependencyObject parent = element; parent != null; parent = VisualTreeHelper.GetParent(parent))
            {
                if (parent is ButtonBase || parent is Slider || parent is Thumb) return true;
            }
            return false;
        }

        internal void Render(NowPlaying track, AppVolume sound, bool? liked, bool demo, bool unavailable, bool pinned, string feedback,
            double? pendingPosition, bool likePending)
        {
            updating = true;
            try
            {
                bool hasTrack = !String.IsNullOrWhiteSpace(track.Title);
                status.Text = feedback ?? (hasTrack ? (track.Playing ? "Воспроизведение" : "Пауза") : "Ожидание");
                status.Foreground = statusDot.Fill = track.Playing ? accent : muted;
                title.Text = hasTrack ? track.Title : "Нет активного трека";
                title.ToolTip = hasTrack ? track.Title : null;
                artist.Text = hasTrack
                    ? (String.IsNullOrWhiteSpace(track.Artist) ? "Исполнитель неизвестен" : track.Artist)
                    : unavailable ? "Медиасеанс Windows недоступен" : "Включите трек в Яндекс Музыке";
                artist.ToolTip = artist.Text;
                compactTitle.Text = hasTrack ? track.Title : "Нет трека";
                compactTitle.ToolTip = hasTrack ? track.Title + Environment.NewLine + artist.Text : artist.Text;

                UpdateArtwork(track.Cover, demo);
                seek.IsEnabled = compactSeek.IsEnabled = track.CanSeek;
                if (seeking == null)
                {
                    seek.Maximum = compactSeek.Maximum = track.Duration > 0 ? track.Duration : 1;
                    seek.Value = compactSeek.Value = pendingPosition ?? track.Position;
                    elapsed.Text = track.Duration > 0 || track.Position > 0 ? Time(pendingPosition ?? track.Position) : "—";
                }
                duration.Text = track.Duration > 0 ? Time(track.Duration) : "—";
                var timing = elapsed.Text + " / " + duration.Text;
                compactSeek.ToolTip = timing;
                compactDetail.Text = feedback ?? (seeking != null || pendingPosition.HasValue
                    ? timing : hasTrack ? artist.Text : "Яндекс Музыка");
                compactDetail.ToolTip = artist.Text;

                bool canLike = hasTrack && liked.HasValue;
                bool selected = !likePending && canLike && liked.GetValueOrDefault();
                var likeLabel = likePending ? "Сохраняем отметку…" :
                    !canLike ? "Нет данных об отметке «Нравится»" :
                    selected ? "Убрать из любимых" : "Добавить в любимые";
                favorite.IsEnabled = compactFavorite.IsEnabled = canLike && !likePending;
                favorite.Tag = compactFavorite.Tag = selected ? accent : Brushes.Transparent;
                favorite.Foreground = compactFavorite.Foreground = selected || likePending ? accent :
                    canLike ? (Brush)Window.Resources["Icon"] : muted;
                Label(favorite, likeLabel);
                Label(compactFavorite, likeLabel);
                previous.IsEnabled = compactPrevious.IsEnabled = track.CanPrevious;
                next.IsEnabled = compactNext.IsEnabled = track.CanNext;
                play.IsEnabled = compactPlay.IsEnabled = track.CanPlayPause;
                playIcon.Data = compactPlayIcon.Data = track.Playing ? PauseShape : PlayShape;
                var playLabel = track.Playing ? "Пауза" : "Воспроизвести";
                Label(play, playLabel);
                Label(compactPlay, playLabel);
                restore.Visibility = demo ? Visibility.Collapsed : Visibility.Visible;
                Window.Topmost = pinned;
                pinIcon.Fill = pinned ? accent : Brushes.Transparent;
                Label(pin, pinned ? "Открепить от верхнего слоя" : "Поверх окон");

                volume.IsEnabled = mute.IsEnabled = compactVolume.IsEnabled = compactVolumeButton.IsEnabled = sound != null;
                if (!volume.IsMouseCaptureWithin) volume.Value = sound == null ? 0 : sound.DisplayLevel;
                if (!compactVolume.IsMouseCaptureWithin) compactVolume.Value = sound == null ? 0 : sound.DisplayLevel;
                fullVolumePercent.Text = volumePercent.Text = sound == null ? "—" : Math.Round(sound.DisplayLevel * 100) + "%";
                volume.ToolTip = sound == null ? "Откройте плеер Яндекс Музыки и снова сверните окно" :
                    sound.SessionMuted ? "Звук Яндекс Музыки выключен в микшере Windows" :
                    String.Format("Громкость Яндекс Музыки {0:P0}", sound.DisplayLevel);
                ToolTipService.SetShowOnDisabled(volume, true);
                compactVolumeButton.ToolTip = sound == null ? volume.ToolTip : null;
                ToolTipService.SetShowOnDisabled(compactVolumeButton, true);
                volumeIcon.Data = compactVolumeIcon.Data = sound != null && !sound.Muted ? VolumeShape : MuteShape;
                var muteLabel = sound == null ? "Громкость недоступна" : sound.Muted ? "Включить звук" : "Выключить звук";
                Label(mute, muteLabel);
                AutomationProperties.SetName(compactVolumeButton, muteLabel);
                if (sound == null && volumePopup.IsOpen) CloseVolume();
            }
            finally { updating = false; }
        }

        private void UpdateArtwork(BitmapSource image, bool demo)
        {
            if (image == null && !demo && shownArt is BitmapSource)
            {
                // Keep the old image across brief missing-thumbnail reports.
                if (!missingArtSince.HasValue) missingArtSince = DateTime.UtcNow;
                if ((DateTime.UtcNow - missingArtSince.Value).TotalMilliseconds < 700) return;
            }
            missingArtSince = null;
            object art = (object)image ?? (demo ? demoCover : placeholder);
            if (ReferenceEquals(shownArt, art)) return;

            var brush = image == null ? (Brush)art : new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            if (brush.CanFreeze) brush.Freeze();
            SetArtwork(cover, brush);
            SetArtwork(compactCover, brush);
            shownArt = art;
        }

        private static void SetArtwork(Border surface, Brush next)
        {
            var previous = (Border)surface.Child;
            previous.BeginAnimation(UIElement.OpacityProperty, null);
            previous.Background = surface.IsVisible && SystemParameters.ClientAreaAnimation ? surface.Background : null;
            surface.Background = next;
            if (previous.Background == null) return;
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop };
            previous.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        private void ChangeVolume(Controller controller, Slider slider)
        {
            fullVolumePercent.Text = volumePercent.Text = Math.Round(slider.Value * 100) + "%";
            controller.RequestVolume((float)slider.Value);
        }

        private void AttachSlider(Slider slider, Controller controller, bool isSeek)
        {
            slider.PreviewMouseDown += (sender, args) =>
            {
                if (args.ChangedButton != MouseButton.Left || !slider.IsEnabled || !slider.CaptureMouse()) return;
                if (isSeek) seeking = slider;
                slider.Focus();
                SetSliderPosition(slider, args, isSeek);
                args.Handled = true;
            };
            slider.PreviewMouseMove += (sender, args) =>
            {
                if (!slider.IsMouseCaptured || args.LeftButton != MouseButtonState.Pressed) return;
                SetSliderPosition(slider, args, isSeek);
                args.Handled = true;
            };
            slider.PreviewMouseUp += (sender, args) =>
            {
                if (!slider.IsMouseCaptured || args.ChangedButton != MouseButton.Left) return;
                SetSliderPosition(slider, args, isSeek);
                slider.ReleaseMouseCapture();
                if (isSeek) controller.RequestSeek(slider.Value);
                else controller.FlushVolume();
                args.Handled = true;
            };
            slider.LostMouseCapture += (sender, args) => { if (seeking == slider) seeking = null; };
            slider.ValueChanged += (sender, args) =>
            {
                if (updating) return;
                if (!isSeek)
                {
                    ChangeVolume(controller, slider);
                    return;
                }
                elapsed.Text = Time(slider.Value);
                compactDetail.Text = elapsed.Text + " / " + duration.Text;
                if (seeking == null) controller.RequestSeek(slider.Value);
            };
        }

        private static void SetSliderPosition(Slider slider, MouseEventArgs args, bool isSeek)
        {
            var track = (Track)slider.Template.FindName("PART_Track", slider);
            var inset = track.Thumb.ActualWidth / 2;
            var travel = track.ActualWidth - inset * 2;
            if (travel <= 0) return;
            SetSliderFraction(slider, (args.GetPosition(track).X - inset) / travel, isSeek);
        }

        private static void SetSliderFraction(Slider slider, double position, bool isSeek)
        {
            double fraction = Math.Max(0, Math.Min(1, position));
            slider.Value = isSeek ? slider.Minimum + (slider.Maximum - slider.Minimum) * fraction : Math.Round(fraction, 2);
        }

        private void CancelSeek()
        {
            var slider = seeking;
            seeking = null;
            if (slider != null) slider.ReleaseMouseCapture();
        }

        private void CloseVolume()
        {
            volumeCloseTimer.Stop();
            keyboardVolume = false;
            if (compactVolume.IsMouseCaptured) compactVolume.ReleaseMouseCapture();
            volumePopup.IsOpen = false;
        }

        private void SavePlacement(Controller controller)
        {
            positionSaveTimer.Stop();
            if (placement.HasValue) controller.SavePlacement(placement.Value);
        }

        private T Find<T>(string name) where T : FrameworkElement
        {
            return (T)Window.FindName(name);
        }

        private static void Label(Button button, string name)
        {
            button.ToolTip = name;
            AutomationProperties.SetName(button, name);
        }

        private static string Time(double seconds)
        {
            var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return time.TotalHours >= 1 ? String.Format("{0}:{1:00}:{2:00}", (int)time.TotalHours, time.Minutes, time.Seconds)
                : String.Format("{0}:{1:00}", time.Minutes, time.Seconds);
        }

        private static Brush Art(bool demo)
        {
            var drawing = new DrawingGroup();
            using (var canvas = drawing.Open())
            {
                var square = new Rect(0, 0, 80, 80);
                var haze = new LinearGradientBrush(Color.FromRgb(62, 39, 93), Color.FromRgb(18, 11, 31), 62);
                canvas.DrawRectangle(haze, null, square);
                if (demo)
                {
                    var glow = new RadialGradientBrush(Color.FromRgb(253, 215, 142), Color.FromRgb(226, 95, 92));
                    glow.GradientOrigin = new Point(.49, .21);
                    canvas.DrawEllipse(glow, null, new Point(50, 31), 19, 19);
                    canvas.DrawGeometry(new SolidColorBrush(Color.FromRgb(56, 76, 80)), null,
                        Geometry.Parse("M0,53 L15,38 L26,47 L34,43 L50,54 L59,49 L69,41 L80,47 V80 H0 Z"));
                    canvas.DrawGeometry(new SolidColorBrush(Color.FromRgb(29, 47, 51)), null,
                        Geometry.Parse("M0,62 L12,56 L28,60 L40,54 L63,58 L80,54 V80 H0 Z"));
                }
                else
                {
                    var ring = new Pen(new SolidColorBrush(Color.FromRgb(196, 166, 255)), 1.2);
                    canvas.DrawEllipse(null, ring, new Point(40, 40), 23, 23);
                    canvas.DrawEllipse(null, ring, new Point(40, 40), 16, 16);
                    canvas.DrawEllipse(Brushes.Orange, null, new Point(40, 40), 4, 4);
                }
            }
            var brush = new DrawingBrush(drawing) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            return brush;
        }

        internal void Capture(string path)
        {
            Window.UpdateLayout();
            var image = new RenderTargetBitmap((int)(Window.Width * 2), (int)(Window.Height * 2),
                192, 192, PixelFormats.Pbgra32);
            image.Render((Visual)Window.Content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = File.Create(path)) encoder.Save(stream);
        }
    }
}
