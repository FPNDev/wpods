using System.Runtime.InteropServices;

namespace WPods.Audio;

/// <summary>
/// Reads what Windows really plays and records right now. Nothing is kept between calls, so sleep, a restarted audio
/// service or a changed endpoint cannot leave a stale COM object. Call on a thread-pool thread (MTA).
/// </summary>
internal static unsafe partial class PlaybackMeter
{
    private const int ClsctxInprocServer = 0x1;
    private const int ClsctxAll = 0x17;
    private const int RenderFlow = 0; // eRender
    private const int CaptureFlow = 1; // eCapture
    private const int MultimediaRole = 1; // eMultimedia
    private const uint DeviceStateActive = 0x1;
    private const int SessionActive = 1; // AudioSessionStateActive
    // About -60 dBFS: an open but silent stream (idle tab, paused game) stays below it.
    private const float AudiblePeak = 0.001f;

    private static readonly Guid MmDeviceEnumeratorClass = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid MmDeviceEnumeratorInterface = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid AudioMeterInformationInterface = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");
    private static readonly Guid AudioSessionManager2Interface = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static readonly Guid AudioSessionControl2Interface = new("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D");

    /// <summary>
    /// The process heard on the default output now, 0 when it is silent. Windows' own notification sounds never count.
    /// </summary>
    public static uint AudibleProcess()
    {
        void* enumerator = CreateEnumerator();
        if (enumerator is null)
        {
            return 0;
        }
        uint process = 0;
        void* device;
        // IMMDeviceEnumerator::GetDefaultAudioEndpoint
        if (((delegate* unmanaged<void*, int, int, void**, int>)Slot(enumerator, 4))(enumerator, RenderFlow, MultimediaRole, &device) >= 0)
        {
            // The endpoint's own meter first: the sessions are read only while something sounds.
            void* meter = Activate(device, AudioMeterInformationInterface);
            if (meter is not null)
            {
                if (Peak(meter) >= AudiblePeak)
                {
                    process = FindSession(device, audible: true);
                }
                Release(meter);
            }
            Release(device);
        }
        Release(enumerator);
        return process;
    }

    /// <summary>A process other than WPods recording from any mic (a call), 0 when there is none.</summary>
    public static uint RecordingProcess()
    {
        void* enumerator = CreateEnumerator();
        if (enumerator is null)
        {
            return 0;
        }
        uint process = 0;
        void* devices;
        // IMMDeviceEnumerator::EnumAudioEndpoints
        if (((delegate* unmanaged<void*, int, uint, void**, int>)Slot(enumerator, 3))(enumerator, CaptureFlow, DeviceStateActive, &devices) >= 0)
        {
            uint count;
            // IMMDeviceCollection::GetCount
            if (((delegate* unmanaged<void*, uint*, int>)Slot(devices, 3))(devices, &count) < 0)
            {
                count = 0;
            }
            for (uint i = 0; i < count && process == 0; i++)
            {
                void* device;
                // IMMDeviceCollection::Item
                if (((delegate* unmanaged<void*, uint, void**, int>)Slot(devices, 4))(devices, i, &device) >= 0)
                {
                    process = FindSession(device, audible: false);
                    Release(device);
                }
            }
            Release(devices);
        }
        Release(enumerator);
        return process;
    }

    // The process of the first active session, other than system sounds and WPods' own; with audible, one that is heard.
    private static uint FindSession(void* device, bool audible)
    {
        void* manager = Activate(device, AudioSessionManager2Interface);
        if (manager is null)
        {
            return 0;
        }
        uint process = 0;
        void* sessions;
        // IAudioSessionManager2::GetSessionEnumerator
        if (((delegate* unmanaged<void*, void**, int>)Slot(manager, 5))(manager, &sessions) >= 0)
        {
            int count;
            // IAudioSessionEnumerator::GetCount
            if (((delegate* unmanaged<void*, int*, int>)Slot(sessions, 3))(sessions, &count) < 0)
            {
                count = 0;
            }
            for (int i = 0; i < count && process == 0; i++)
            {
                void* session;
                // IAudioSessionEnumerator::GetSession
                if (((delegate* unmanaged<void*, int, void**, int>)Slot(sessions, 4))(sessions, i, &session) >= 0)
                {
                    process = MatchSession(session, audible);
                    Release(session);
                }
            }
            Release(sessions);
        }
        Release(manager);
        return process;
    }

    private static uint MatchSession(void* session, bool audible)
    {
        int state;
        // IAudioSessionControl::GetState
        if (((delegate* unmanaged<void*, int*, int>)Slot(session, 3))(session, &state) < 0 || state != SessionActive)
        {
            return 0;
        }
        if (audible)
        {
            void* meter = Query(session, AudioMeterInformationInterface);
            float peak = meter is null ? 0 : Peak(meter);
            if (meter is not null)
            {
                Release(meter);
            }
            if (peak < AudiblePeak)
            {
                return 0;
            }
        }
        void* control = Query(session, AudioSessionControl2Interface);
        if (control is null)
        {
            return 0;
        }
        uint process = 0;
        // IAudioSessionControl2::IsSystemSoundsSession (S_OK = yes), then GetProcessId
        if (((delegate* unmanaged<void*, int>)Slot(control, 15))(control) != 0
            && (((delegate* unmanaged<void*, uint*, int>)Slot(control, 14))(control, &process) < 0 || process == Environment.ProcessId))
        {
            process = 0;
        }
        Release(control);
        return process;
    }

    private static void* CreateEnumerator()
    {
        void* enumerator;
        return CoCreateInstance(MmDeviceEnumeratorClass, null, ClsctxInprocServer, MmDeviceEnumeratorInterface, &enumerator) < 0 ? null : enumerator;
    }

    // IMMDevice::Activate
    private static void* Activate(void* device, Guid iid)
    {
        void* instance;
        return ((delegate* unmanaged<void*, Guid*, int, void*, void**, int>)Slot(device, 3))(device, &iid, ClsctxAll, null, &instance) < 0 ? null : instance;
    }

    // IAudioMeterInformation::GetPeakValue
    private static float Peak(void* meter)
    {
        float peak;
        return ((delegate* unmanaged<void*, float*, int>)Slot(meter, 3))(meter, &peak) < 0 ? 0 : peak;
    }

    private static void* Query(void* instance, Guid iid)
    {
        void* result;
        return ((delegate* unmanaged<void*, Guid*, void**, int>)Slot(instance, 0))(instance, &iid, &result) < 0 ? null : result;
    }

    private static void* Slot(void* instance, int slot) => (*(void***)instance)[slot];

    private static void Release(void* instance) => ((delegate* unmanaged<void*, uint>)Slot(instance, 2))(instance);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, void* outer, int context, in Guid interfaceId, void** instance);
}
