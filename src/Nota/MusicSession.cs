using System;
using System.Runtime.InteropServices;

namespace Nota
{
    // Core Audio only supplies the app-specific mute flag. Never substitute
    // the Windows mixer gain for the player's own slider.
    internal static class MusicSession
    {
        internal static bool IsMuted()
        {
            bool? muted = null;
            Visit((volume, state) =>
            {
                if (state == 1 || !muted.HasValue) muted = volume.GetMute();
                return state == 1;
            });
            return muted == true;
        }

        internal static bool Unmute()
        {
            bool found = false;
            // Prefer the active output and leave other devices untouched.
            foreach (int wanted in new[] { 1, 0 })
            {
                Visit((volume, state) =>
                {
                    if (state != wanted) return false;
                    var context = Guid.Empty;
                    if (volume.GetMute()) volume.SetMute(false, ref context);
                    found = true;
                    return true;
                });
                if (found) break;
            }
            return found;
        }

        private static void Visit(Func<ISimpleAudioVolume, int, bool> visitor)
        {
            IMMDeviceEnumerator devices = null;
            IMMDeviceCollection active = null;
            try
            {
                var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
                devices = (IMMDeviceEnumerator)Activator.CreateInstance(type);
                active = devices.EnumAudioEndpoints(0, 1); // Active render endpoints.
                for (uint index = 0, count = active.GetCount(); index < count; index++)
                {
                    IMMDevice device = null;
                    try
                    {
                        device = active.Item(index);
                        if (VisitDevice(device, visitor)) return;
                    }
                    catch (COMException) { }
                    finally { Release(device); }
                }
            }
            catch (COMException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidCastException) { }
            finally { Release(active); Release(devices); }
        }

        private static bool VisitDevice(IMMDevice device, Func<ISimpleAudioVolume, int, bool> visitor)
        {
            object manager = null;
            IAudioSessionEnumerator sessions = null;
            try
            {
                var iid = typeof(IAudioSessionManager2).GUID;
                manager = device.Activate(ref iid, 23, IntPtr.Zero);
                sessions = ((IAudioSessionManager2)manager).GetSessionEnumerator();
                for (int index = 0, count = sessions.GetCount(); index < count; index++)
                {
                    object session = null;
                    try
                    {
                        session = sessions.GetSession(index);
                        var details = session as IAudioSessionControl2;
                        if (details == null) continue;
                        int state = details.GetState();
                        if (state == 2 || !WindowsSource.IsMusicProcess(details.GetProcessId())) continue;
                        var volume = session as ISimpleAudioVolume;
                        if (volume != null && visitor(volume, state)) return true;
                    }
                    catch (COMException) { }
                    finally { Release(session); }
                }
                return false;
            }
            finally { Release(sessions); Release(manager); }
        }

        private static void Release(object value)
        {
            if (value != null) Marshal.ReleaseComObject(value);
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            IMMDeviceCollection EnumAudioEndpoints(int dataFlow, uint stateMask);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            uint GetCount();
            IMMDevice Item(uint index);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [return: MarshalAs(UnmanagedType.IUnknown)]
            object Activate(ref Guid iid, uint clsContext, IntPtr activationParameters);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            void GetAudioSessionControl();
            void GetSimpleAudioVolume();
            IAudioSessionEnumerator GetSessionEnumerator();
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            int GetCount();
            [return: MarshalAs(UnmanagedType.IUnknown)]
            object GetSession(int index);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            int GetState();
            // These unused slots precede GetProcessId in the native vtable.
            void GetDisplayName();
            void SetDisplayName();
            void GetIconPath();
            void SetIconPath();
            void GetGroupingParam();
            void SetGroupingParam();
            void RegisterAudioSessionNotification();
            void UnregisterAudioSessionNotification();
            void GetSessionIdentifier();
            void GetSessionInstanceIdentifier();
            uint GetProcessId();
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            void SetMasterVolume(float level, ref Guid context);
            float GetMasterVolume();
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
            [return: MarshalAs(UnmanagedType.Bool)]
            bool GetMute();
        }
    }
}
