using System;
using System.Runtime.InteropServices;
using Accessibility;
using System.Threading.Tasks;

namespace Nota
{
    internal sealed class AppVolume
    {
        internal float Level;
        internal bool SessionMuted, PlayerMuted;
        internal bool Muted { get { return SessionMuted || PlayerMuted || Level == 0; } }
        internal float DisplayLevel { get { return Muted ? 0 : Level; } }
    }

    // Access only the playback controls exposed by the desktop app. The Windows
    // session mixer is a separate gain stage and must not be used as a fallback.
    internal sealed class MusicControls
    {
        private const int Link = 30, List = 33, ListItem = 34, Button = 43, Slider = 51;
        private const int Unavailable = 1, Pressed = 8, Checked = 16, Invisible = 0x8000;
        private IntPtr window;
        private IAccessible volume, mute, like, timeline;
        private IAccessibleValue range;
        private DateTime retryAt, unmuteDeadline;
        private float? unmuteAtLevel;

        internal sealed class Snapshot
        {
            internal AppVolume Sound;
            internal bool? Liked;
            internal bool VolumeSent, LikeSent;
        }

        // Serialized by Controller on the thread pool. Do not block WPF on COM calls.
        internal async Task<Snapshot> UpdateAsync(IntPtr target, float? level, bool toggleMute, bool? desiredLike, bool rescan)
        {
            var result = new Snapshot();
            try
            {
                if (window != target)
                {
                    Clear();
                    window = target;
                    unmuteAtLevel = null;
                    retryAt = DateTime.MinValue;
                }
                if (target == IntPtr.Zero) return result;
                if (volume == null && (rescan || DateTime.UtcNow >= retryAt)) FindPanel();
                if (volume == null) return result;

                // Re-enumerating a minimized Electron window can return the same
                // cached tree for minutes. A native hit test requests a renderer
                // update without focusing the window or generating mouse input.
                if (WindowsSource.IsMinimized(target) && RequestPanelUpdate(timeline ?? volume))
                    await Task.Delay(60).ConfigureAwait(false);

                // A renderer update can replace the controls along with the track.
                if (rescan || desiredLike.HasValue || DateTime.UtcNow >= retryAt)
                    FindPanel();
                if (volume == null) return result;
                if (range == null) range = GetRange(volume);
                var value = range.CurrentValue();
                if (value != null && Convert.ToDouble(range.MinimumValue()) == 0 &&
                    Convert.ToDouble(range.MaximumValue()) == 1)
                {
                    float current = Convert.ToSingle(value);
                    if (current >= 0 && current <= 1)
                    {
                        string action = mute == null ? null : mute.get_accName(0);
                        result.Sound = new AppVolume
                        {
                            Level = current,
                            PlayerMuted = action == "Включить звук" || action == "Turn on sound",
                            SessionMuted = MusicSession.IsMuted()
                        };
                    }
                }
                if (result.Sound != null)
                    result.VolumeSent = ApplySound(result.Sound, level, toggleMute);

                int state = State(like);
                if ((state & (Unavailable | Invisible)) == 0 && IsLike(like.get_accName(0)))
                {
                    result.Liked = (state & (Pressed | Checked)) != 0;
                    if (desiredLike.HasValue && desiredLike != result.Liked)
                    {
                        like.accDoDefaultAction(0);
                        result.LikeSent = true;
                    }
                }
                if (result.Sound == null || !result.Liked.HasValue)
                    retryAt = DateTime.MinValue;
            }
            catch (Exception ex)
            {
                if (!(ex is COMException || ex is InvalidCastException || ex is InvalidComObjectException ||
                    ex is ArgumentException || ex is UnauthorizedAccessException || ex is FormatException ||
                    ex is NotSupportedException || ex is OverflowException)) throw;
                Clear();
                retryAt = DateTime.UtcNow.AddMilliseconds(250);
            }
            return result;
        }

        private bool ApplySound(AppVolume sound, float? level, bool toggleMute)
        {
            if (level.HasValue || toggleMute || DateTime.UtcNow >= unmuteDeadline)
                unmuteAtLevel = null;
            if (level.HasValue)
            {
                range.SetCurrentValue(Math.Round((double)level.Value, 2));
                // Wait for the requested level before releasing a mixer mute.
                // Otherwise the old (possibly louder) value could play first.
                if (sound.SessionMuted && level.Value > 0)
                {
                    unmuteAtLevel = level;
                    unmuteDeadline = DateTime.UtcNow.AddSeconds(2);
                }
                return true;
            }
            if (toggleMute)
            {
                if (!sound.SessionMuted || sound.PlayerMuted || sound.Level == 0)
                {
                    if ((State(mute) & (Unavailable | Invisible)) != 0) return false;
                    mute.accDoDefaultAction(0);
                }
                return !sound.SessionMuted || MusicSession.Unmute();
            }
            if (unmuteAtLevel.HasValue && !sound.PlayerMuted && Math.Abs(sound.Level - unmuteAtLevel.Value) < .005)
            {
                unmuteAtLevel = null;
                if (sound.SessionMuted && MusicSession.Unmute()) sound.SessionMuted = false;
            }
            return false;
        }

        private static bool RequestPanelUpdate(IAccessible control)
        {
            int x, y, width, height;
            control.accLocation(out x, out y, out width, out height, 0);
            if (width <= 0 || height <= 0) return false;
            control.accHitTest(x + width / 2, y + height / 2);
            return true;
        }

        private void Clear()
        {
            volume = mute = like = timeline = null;
            range = null;
        }

        private static int State(IAccessible item)
        {
            object state = item == null ? null : item.get_accState(0);
            return state is int ? (int)state : Unavailable;
        }

        private static bool IsLike(string name)
        {
            return name == "Нравится" || name == "Like";
        }

        private void FindPanel()
        {
            Clear();
            retryAt = DateTime.UtcNow.AddMilliseconds(750);
            IAccessible root;
            var iid = typeof(IAccessible).GUID;
            if (AccessibleObjectFromWindow(window, 0xfffffffc, ref iid, out root) != 0 || root == null) return;
            // Chromium initially publishes a minimal tree. Request IAccessible2
            // support even before the renderer has exposed its numeric values.
            var service = typeof(IAccessible).GUID;
            var ia2 = new Guid("E89F726E-C4F4-4C19-BB19-B647D7FA8478");
            object unused;
            var provider = root as IServiceProvider;
            if (provider != null) provider.QueryService(ref service, ref ia2, out unused);
            int budget = 220;
            var panel = Scan(root, 0, ref budget);
            volume = panel.Volume;
            mute = panel.Mute;
            timeline = panel.Timeline;
            if (timeline != null && !panel.Ambiguous) like = panel.Like;
            if (volume != null) retryAt = DateTime.UtcNow.AddSeconds(3);
        }

        private sealed class Panel
        {
            internal IAccessible Volume, Mute, Like, Timeline;
            internal bool Ambiguous;
            internal int Distance;
        }

        // Walk from the end (footer first). Keep the smallest subtree containing
        // both sliders and the like button, never search the library for a like.
        private static Panel Scan(IAccessible node, int depth, ref int budget)
        {
            var found = new Panel();
            var roleValue = node.get_accRole(0);
            if (!(roleValue is int)) return found;
            int role = (int)roleValue;
            if (role == Slider || role == Button)
            {
                var name = node.get_accName(0);
                if (role == Slider)
                {
                    if (name == "Управление громкостью" || name == "Manage volume") found.Volume = node;
                    else if (name == "Управление таймкодом" || name == "Manage time code") found.Timeline = node;
                }
                else if (IsLike(name)) found.Like = node;
                else if (name == "Выключить звук" || name == "Включить звук" ||
                    name == "Turn off sound" || name == "Turn on sound") found.Mute = node;
                return found;
            }
            if (depth >= 25 || role == List || role == ListItem || role == Link) return found;
            for (int i = node.accChildCount; i > 0 && --budget >= 0; i--)
            {
                var child = node.get_accChild(i) as IAccessible;
                if (child == null) continue;
                var part = Scan(child, depth + 1, ref budget);
                if (part.Volume != null)
                {
                    if ((part.Timeline != null && part.Like != null) || part.Distance >= 5) return part;
                    found.Volume = part.Volume;
                    found.Distance = part.Distance + 1;
                }
                found.Mute = found.Mute ?? part.Mute;
                found.Timeline = found.Timeline ?? part.Timeline;
                found.Ambiguous |= part.Ambiguous || (found.Like != null && part.Like != null);
                found.Like = found.Like ?? part.Like;
            }
            return found;
        }

        private static IAccessibleValue GetRange(IAccessible slider)
        {
            var service = typeof(IAccessible).GUID;
            var iid = typeof(IAccessibleValue).GUID;
            object value;
            int hr = ((IServiceProvider)slider).QueryService(ref service, ref iid, out value);
            if (hr != 0 || value == null) throw new COMException("Volume unavailable", hr);
            return (IAccessibleValue)value;
        }

        [DllImport("oleacc.dll")]
        private static extern int AccessibleObjectFromWindow(IntPtr window, uint id, ref Guid iid, out IAccessible root);

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider
        {
            [PreserveSig]
            int QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object value);
        }

        [ComImport, Guid("35855B5B-C566-4FD0-A7B1-E65465600394"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAccessibleValue
        {
            [return: MarshalAs(UnmanagedType.Struct)] object CurrentValue();
            void SetCurrentValue([MarshalAs(UnmanagedType.Struct)] object value);
            [return: MarshalAs(UnmanagedType.Struct)] object MaximumValue();
            [return: MarshalAs(UnmanagedType.Struct)] object MinimumValue();
        }
    }
}
