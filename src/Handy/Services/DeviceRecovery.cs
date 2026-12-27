using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Handy.Services;

internal static class DeviceRecovery
{
    internal static string SaveRecording(string dataDir, float[] samples)
    {
        var path = Path.Combine(dataDir, "recovered-audio", $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.wav");
        WavIo.WriteMonoFloat16k(path, samples);
        return path;
    }

    internal static bool IsDeviceLost(Exception error)
    {
        for (Exception? cause = error; cause != null; cause = cause.InnerException)
        {
            if ((uint)cause.HResult is >= 0x887A0005 and <= 0x887A0007 ||
                Regex.IsMatch(cause.Message, @"\b(?:0x)?887A000[567]\b|\bDXGI_ERROR_DEVICE_(?:REMOVED|HUNG|RESET)\b",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return true;
        }
        return false;
    }

    // The caller owns the replacement GPU service. CPU is scoped to this recording.
    internal static async Task<string> RetryAsync(float[] recording, TranscriptionOptions options,
        Func<bool> abandoned, Func<ITranscriptionService> reloadGpu, Func<ITranscriptionService> loadCpu)
    {
        void CheckActive()
        {
            if (abandoned()) throw new OperationCanceledException();
        }

        async Task<string> Decode(ITranscriptionService service)
        {
            CheckActive();
            if (!service.IsReady) throw new InvalidOperationException("Model unavailable.");
            var text = await service.TranscribeAsync(recording, options).ConfigureAwait(false);
            CheckActive();
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("No words recovered.");
            return text;
        }

        CheckActive();
        Log.Warn("GPU recovery: reloading graphics model for one retry.");
        try
        {
            var text = await Decode(reloadGpu()).ConfigureAwait(false);
            Log.Info("GPU recovery: graphics retry succeeded.");
            return text;
        }
        catch (Exception ex) when (!abandoned())
        {
            Log.Warn($"GPU recovery: graphics retry failed: {ex.Message}");
        }
        CheckActive();
        Log.Warn("GPU recovery: trying CPU for this recording.");
        using var cpu = loadCpu();
        var recovered = await Decode(cpu).ConfigureAwait(false);
        Log.Info("GPU recovery: CPU transcription succeeded.");
        return recovered;
    }
}
