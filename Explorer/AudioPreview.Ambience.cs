using System.Runtime.InteropServices;
using SaintCoinach.Sound;

namespace Godbert.Explorer;

sealed partial class AudioPreview
{
    // Keep three short stereo buffers queued. Only refill a buffer returned by the driver.
    internal static Task StreamAmbience(
        AmbienceMixer mixer,
        Func<AmbientSource[]> sample,
        CancellationToken token
    ) => StreamStereo(AmbienceMixer.SampleRate, 3072, block => mixer.Render(sample(), block, token), token);

    internal static async Task StreamStereo(
        int sampleRate,
        int frames,
        Action<short[]> render,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        var format = WaveAudio.WrapPcm16(new byte[4], 2, sampleRate);
        var descriptor = Marshal.AllocHGlobal(18);
        nint output;
        try
        {
            Marshal.Copy(format, 20, descriptor, 16);
            Marshal.WriteInt16(descriptor, 16, 0);
            Check(waveOutOpen(out output, uint.MaxValue, descriptor, 0, 0, 0));
        }
        finally
        {
            Marshal.FreeHGlobal(descriptor);
        }

        const int done = 1;
        var block = new short[frames * 2];
        var buffers = new nint[3];
        int prepared = 0;
        try
        {
            int index = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (prepared < buffers.Length)
                {
                    var address = Marshal.AllocHGlobal(HeaderSize + block.Length * 2);
                    buffers[index] = address;
                    Marshal.StructureToPtr(
                        new Header { Data = address + HeaderSize, Size = (uint)block.Length * 2 },
                        address,
                        false
                    );
                    Check(waveOutPrepareHeader(output, address, HeaderSize));
                    prepared++;
                }
                else
                {
                    while ((Marshal.PtrToStructure<Header>(buffers[index]).Flags & done) == 0)
                        await Task.Delay(Math.Clamp(frames * 250 / sampleRate, 1, 10), token)
                            .ConfigureAwait(false);
                }
                render(block);
                token.ThrowIfCancellationRequested();
                Marshal.Copy(block, 0, buffers[index] + HeaderSize, block.Length);
                Check(waveOutWrite(output, buffers[index], HeaderSize));
                index = (index + 1) % buffers.Length;
            }
        }
        finally
        {
            waveOutReset(output);
            for (int index = 0; index < buffers.Length; index++)
            {
                if (index >= prepared || waveOutUnprepareHeader(output, buffers[index], HeaderSize) == 0)
                    Marshal.FreeHGlobal(buffers[index]);
            }
            waveOutClose(output);
        }
    }
}
