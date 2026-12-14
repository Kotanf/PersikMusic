using System.IO;
using System.Runtime.InteropServices;

namespace PersikMusic.Core;

internal static class NativePeaks
{
    private delegate void Measure([In] float[] samples, int offset, int frames, out float left, out float right);
    private static readonly Measure? Stereo = Load();
    internal static bool Available => Stereo != null;

    private static Measure? Load()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            !NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, "PersikPeaks.dll"), out var module))
            return null;

        if (NativeLibrary.TryGetExport(module, "StereoPeaks", out var entry))
            return Marshal.GetDelegateForFunctionPointer<Measure>(entry);

        NativeLibrary.Free(module);
        return null;
    }

    internal static bool TryMeasure(float[] samples, int offset, int frames, out float left, out float right)
    {
        left = right = 0;
        if (Stereo == null || frames < 64 || (uint)offset > (uint)samples.Length ||
            frames > (samples.Length - offset) / 2)
            return false;

        Stereo(samples, offset, frames, out left, out right);
        return true;
    }
}
