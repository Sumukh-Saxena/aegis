using System.Runtime.InteropServices;

namespace Aegis.Windows
{
    public enum AudioOutputState
    {
        Active,
        Silent,
        Unknown
    }

    public static class AudioOutput
    {
        public static AudioOutputState GetState(out int errorCode)
        {
            uint volume;
            errorCode = waveOutGetVolume(System.IntPtr.Zero, out volume);
            if (errorCode != 0)
                return AudioOutputState.Unknown;
            return volume == 0 ? AudioOutputState.Silent : AudioOutputState.Active;
        }

        [DllImport("winmm.dll", EntryPoint = "waveOutGetVolume")]
        private static extern int waveOutGetVolume(System.IntPtr device, out uint volume);
    }
}
