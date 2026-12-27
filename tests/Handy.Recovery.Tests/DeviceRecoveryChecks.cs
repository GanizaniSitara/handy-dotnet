using System;
using System.IO;
using System.Threading.Tasks;
using Handy.Services;

internal static class DeviceRecoveryChecks
{
    private sealed class Fake(Func<float[], string> decode) : ITranscriptionService
    {
        public int Calls;
        public bool Disposed;
        public bool IsReady => !Disposed;
        public Task<string> TranscribeAsync(float[] samples, TranscriptionOptions? options)
        {
            Calls++;
            return Task.FromResult(decode(samples));
        }
        public void Dispose() => Disposed = true;
    }

    internal static async Task Run()
    {
        foreach (var code in new[] { "887A0005", "0x887a0006", "887A0007", "DXGI_ERROR_DEVICE_RESET" })
            Check(DeviceRecovery.IsDeviceLost(new Exception("ORT", new Exception(code))), code);
        Check(DeviceRecovery.IsDeviceLost(new System.Runtime.InteropServices.COMException("driver", unchecked((int)0x887A0005))), "native HRESULT");
        Check(!DeviceRecovery.IsDeviceLost(new Exception("887A0004")), "unrelated HRESULT");

        float[] audio = [0.25f, -0.5f];
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var first = DeviceRecovery.SaveRecording(directory.FullName, audio);
            var second = DeviceRecovery.SaveRecording(directory.FullName, audio);
            Check(first != second && File.Exists(first), "preserve consecutive recordings");
            var restored = WavIo.ReadMonoFloat16k(first);
            Check(restored.Length == audio.Length, "retain entire recording");
            for (int i = 0; i < audio.Length; ++i)
                Check(Math.Abs(restored[i] - audio[i]) < 0.0001, "PCM round trip");
        }
        finally { directory.Delete(true); }
        foreach (var mode in new[] { "gpu", "reload-fails", "decode-fails", "both-fail", "cancel", "shutdown" })
        {
            bool stopped = mode == "shutdown";
            int reloads = 0, cpuLoads = 0;
            string Decode(float[] received)
            {
                Check(ReferenceEquals(audio, received), "same full recording");
                return "recovered words";
            }
            using var gpu = new Fake(received =>
            {
                if (mode == "cancel") stopped = true;
                if (mode is "decode-fails" or "both-fail") throw new Exception("887A0005");
                return Decode(received);
            });
            var cpu = new Fake(received => mode == "both-fail" ? throw new InvalidOperationException("cpu failed") : Decode(received));
            try
            {
                var text = await DeviceRecovery.RetryAsync(audio, TranscriptionOptions.None, () => stopped,
                    () =>
                    {
                        reloads++;
                        if (mode == "reload-fails") throw new Exception("load failed");
                        return gpu;
                    },
                    () => { cpuLoads++; return cpu; });
                Check(text == "recovered words" && !stopped && mode != "both-fail", mode);
            }
            catch (OperationCanceledException) when (stopped) { }
            catch (InvalidOperationException ex) when (mode == "both-fail" && ex.Message == "cpu failed") { }
            var fallback = mode is "reload-fails" or "decode-fails" or "both-fail";
            Check(reloads == (mode == "shutdown" ? 0 : 1), "one reload");
            Check(gpu.Calls == (mode is "shutdown" or "reload-fails" ? 0 : 1), "one GPU retry");
            Check(cpuLoads == (fallback ? 1 : 0) && cpu.Calls == cpuLoads && cpu.Disposed == fallback, "temporary CPU");
        }
        Console.WriteLine("Device loss, bounded retries, cancellation and shutdown checks passed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
