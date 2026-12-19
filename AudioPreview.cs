using System.Runtime.InteropServices;


namespace Godbert;

sealed class AudioPreview : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Header
    {
        public nint Data;
        public uint Size, Recorded;
        public nuint User;
        public uint Flags, Loops;
        public nint Next, Reserved;
    }
    [DllImport("winmm.dll")] static extern uint waveOutOpen(out nint handle, uint device, nint format, nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] static extern uint waveOutPrepareHeader(nint device, nint header, int size);
    [DllImport("winmm.dll")] static extern uint waveOutUnprepareHeader(nint device, nint header, int size);
    [DllImport("winmm.dll")] static extern uint waveOutWrite(nint device, nint header, int size);
    [DllImport("winmm.dll")] static extern uint waveOutReset(nint device);
    [DllImport("winmm.dll")] static extern uint waveOutClose(nint device);
    [DllImport("winmm.dll")] static extern uint waveOutPause(nint device);
    static readonly int HeaderSize = Marshal.SizeOf<Header>();
    nint device, header;
    GCHandle pinned;
    bool prepared;
    static void Check(uint code)
    {
        if (code != 0) throw new IOException($"Windows audio output failed ({code}). Check the playback device.");
    }

    internal static async Task<string> Decode(byte[] bytes, CancellationToken ct)
    {
        string wav = Path.Combine(Path.GetTempPath(), $"godbert-{Guid.NewGuid():N}.wav");
        try
        {
            using var output = File.Open(wav,FileMode.CreateNew);
            await WaveAudio.DecodeAsync(bytes,output,ct);
            return wav;
        }
        catch { File.Delete(wav); throw; }
    }

    public string Open(string wav)
    {
        Dispose();
        try
        {
            byte[] data = File.ReadAllBytes(wav);
            var (fmt,start,length,rate,_,_) = WaveAudio.ReadPcm(data);
            pinned = GCHandle.Alloc(data,GCHandleType.Pinned);
            var ptr = pinned.AddrOfPinnedObject();
            var format=Marshal.AllocHGlobal(18);
            try
            {
                Marshal.Copy(data,fmt,format,16);Marshal.WriteInt16(format,16,0);
                Check(waveOutOpen(out device,uint.MaxValue,format,0,0,0));
            }
            finally { Marshal.FreeHGlobal(format); }
            header = Marshal.AllocHGlobal(HeaderSize);
            Marshal.StructureToPtr(new Header { Data = ptr+start, Size = (uint)length }, header, false);
            Check(waveOutPrepareHeader(device,header,HeaderSize));
            prepared = true;
            return TimeSpan.FromSeconds((double)length/rate).ToString(@"mm\:ss");
        }
        catch { Dispose(); throw; }
        finally { File.Delete(wav); }
    }
    public void Play(bool paused = false)
    {
        if (paused) Check(waveOutPause(device));
        Check(waveOutWrite(device,header,HeaderSize));
    }
    public void Dispose()
    {
        if (device != 0)
        {
            waveOutReset(device);
            if (prepared && waveOutUnprepareHeader(device,header,HeaderSize) != 0) return;
            prepared = false;
            waveOutClose(device); device = 0;
        }
        if (header != 0) { Marshal.FreeHGlobal(header); header = 0; }
        if (pinned.IsAllocated) pinned.Free();
    }
}
