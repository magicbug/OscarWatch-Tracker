using System.Runtime.Versioning;
using System.Speech.Synthesis;
using OscarWatch.Core.Services;

namespace OscarWatch.Speech;

[SupportedOSPlatform("windows")]
internal static class WindowsSpeechHelper
{
    /// <summary>
    /// Some playback devices drop the start of a new stream while they wake.
    /// Silence here is what gets dropped, and the satellite name starts after that.
    /// </summary>
    private static readonly TimeSpan StartupLeadIn = TimeSpan.FromMilliseconds(300);

    public static IReadOnlyList<SpeechVoiceOption> GetVoices()
    {
        using var synth = new SpeechSynthesizer();
        return synth.GetInstalledVoices()
            .Where(v => v.Enabled)
            .Select(v => new SpeechVoiceOption(
                v.VoiceInfo.Name,
                string.IsNullOrWhiteSpace(v.VoiceInfo.Description)
                    ? v.VoiceInfo.Name
                    : v.VoiceInfo.Description))
            .OrderBy(v => v.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static void Speak(string text, string? voiceName)
    {
        using var synth = new SpeechSynthesizer();
        if (!string.IsNullOrWhiteSpace(voiceName))
        {
            try
            {
                synth.SelectVoice(voiceName);
            }
            catch
            {
                // fall back to default voice
            }
        }

        var prompt = new PromptBuilder();
        prompt.AppendBreak(StartupLeadIn);
        prompt.AppendText(text);
        synth.Speak(prompt);
    }

    public static Task SpeakAsync(string text, string? voiceName, CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                tcs.TrySetCanceled(cancellationToken);
                return;
            }

            try
            {
                Speak(text, voiceName);
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }
}
