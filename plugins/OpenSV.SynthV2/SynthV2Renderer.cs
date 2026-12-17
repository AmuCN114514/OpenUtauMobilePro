using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenUtau.Core.Render;
using OpenUtau.Core.Ustx;

namespace OpenSV.SynthV2;

/// <summary>用 OpenSV+ 原生引擎合成一个短句（duration → render）。</summary>
[Renderer(PluginEntry.RendererId, PluginEntry.BridgeValue)]
public sealed class SynthV2Renderer : IRenderer
{
    private const int NativeSampleRate = 48000;   // OpenSV+ 输出 48k 单声道
    private const double FrameSeconds = 0.005;    // 5ms 一帧，与 OPUM 音高刻度对齐
    private const int OutputSampleRate = 44100;   // 宿主混音采样率

    public USingerType SingerType => PluginEntry.BridgeValue;
    public bool SupportsRenderPitch => false;
    public bool SupportsExpression(UExpressionDescriptor descriptor) => false;

    public RenderResult Layout(RenderPhrase phrase) => new()
    {
        positionMs = phrase.positionMs,
        leadingMs = phrase.leadingMs,
        estimatedLengthMs = phrase.durationMs + phrase.leadingMs,
    };

    public async Task<RenderResult> Render(
        RenderPhrase phrase,
        Progress progress,
        int trackNo,
        CancellationTokenSource cancellation,
        bool isPreRender = false,
        RenderPhraseEvents? renderEvents = null)
    {
        if (phrase.singer is not SynthV2Singer singer)
        {
            return Layout(phrase);
        }
        AppLog.Info($"Render: singer={singer.Id} pos={phrase.position} notes={phrase.notes.Length} phones={phrase.phones.Length}");

        singer.EnsureLoaded();
        if (!singer.Loaded || singer.Manifest is null)
        {
            return Layout(phrase);
        }
        if (!singer.IsSupported)
        {
            AppLog.Warn("SynthV Flat 声库暂不支持合成");
            PluginNotifier.Warn("opensv.synthv2.flat-unsupported", "SynthV Flat 声库暂不支持合成");
            return Layout(phrase);
        }

        if (!OpensvNative.Available(out var error))
        {
            // 没原生库时安静返回静音，不抛异常、不打断整首歌的渲染。
            AppLog.Warn($"未加载 opensv_native: {error}");
            PluginNotifier.Warn("opensv.synthv2.native-missing",
                "找不到 libopensv_native.so：" + error);
            return Layout(phrase);
        }

        PluginNotifier.Clear("opensv.synthv2.native-missing");
        var handle = GetOrCreateHandle(singer);
        if (handle == IntPtr.Zero) return Layout(phrase);

        try
        {
            return await Task.Run(() => DoRender(phrase, singer, handle, cancellation), cancellation.Token);
        }
        catch (Exception e)
        {
            AppLog.Warn("DoRender exception: " + e);
            PluginNotifier.Warn("opensv.synthv2.render-exception", "渲染异常: " + e.Message);
            return Layout(phrase);
        }
    }

    public RenderPitchResult LoadRenderedPitch(RenderPhrase phrase) => new()
    {
        ticks = Array.Empty<float>(),
        tones = Array.Empty<float>(),
    };

    public UExpressionDescriptor[] GetSuggestedExpressions(USinger singer, URenderSettings renderSettings)
        => Array.Empty<UExpressionDescriptor>();

    private static string Shorten(string text) =>
        text.Length <= 200 ? text : text[..200] + "…";

    private static RenderResult DoRender(
        RenderPhrase phrase, SynthV2Singer singer, IntPtr handle, CancellationTokenSource cancellation)
    {
        var result = new RenderResult
        {
            positionMs = phrase.positionMs,
            leadingMs = phrase.leadingMs,
            estimatedLengthMs = phrase.durationMs + phrase.leadingMs,
        };

        var request = BuildDurationRequest(phrase, singer.DefaultLanguage);
        AppLog.Info("duration request: " + (request.Length > 400 ? request[..400] : request));
        var durationResult = OpensvNative.Execute(handle, "duration", request);
        if (durationResult == IntPtr.Zero)
        {
            AppLog.Warn("duration 返回 null");
            PluginNotifier.Warn("opensv.synthv2.duration-error", "opensv duration 调用失败");
            return result;
        }

        List<DurationPhone>? phones;
        try
        {
            phones = ParseDuration(OpensvNative.ResultJson(durationResult));
        }
        finally
        {
            OpensvNative.ResultFree(durationResult);
        }
        if (phones is null || phones.Count == 0)
        {
            AppLog.Warn("duration 解析失败或无音素");
            PluginNotifier.Warn("opensv.synthv2.duration-error", "opensv duration 解析失败");
            return result;
        }

        cancellation.Token.ThrowIfCancellationRequested();

        int totalFrames = phones.Sum(p => p.Frames);
        AppLog.Info($"duration ok: phones={phones.Count} frames={totalFrames}");
        var pitch = ResamplePitch(phrase, totalFrames);
        var audioResult = OpensvNative.Execute(handle, "render", BuildRenderRequest(phones, pitch));
        if (audioResult == IntPtr.Zero) return result;

        float[] samples;
        double rate;
        try
        {
            var json = OpensvNative.ResultJson(audioResult);
            if (json.Contains("\"error\"", StringComparison.Ordinal))
            {
                AppLog.Warn($"opensv render 失败: {json}");
                PluginNotifier.Warn("opensv.synthv2.render-error", "opensv render 失败: " + Shorten(json));
                return result;
            }
            samples = OpensvNative.ResultSamples(audioResult);
            rate = OpensvNative.ResultRate(audioResult);
        }
        finally
        {
            OpensvNative.ResultFree(audioResult);
        }

        if (samples.Length == 0)
        {
            AppLog.Warn("render 返回空音频");
            return result;
        }
        AppLog.Info($"render ok: samples={samples.Length} rate={rate}");
        result.samples = Math.Abs(rate - OutputSampleRate) > 1.0
            ? ResampleLinear(samples, (int)rate, OutputSampleRate)
            : samples;
        return result;
    }

    // ── 请求构造 ───────────────────────────────────────────────

    private static string BuildDurationRequest(RenderPhrase phrase, string language)
    {
        var byNote = new Dictionary<int, List<string>>();
        foreach (var phone in phrase.phones)
        {
            var symbols = ToSynthVPhone(phone.phoneme, language);
            if (symbols.Count == 0) continue;
            if (!byNote.TryGetValue(phone.noteIndex, out var list))
            {
                list = new List<string>();
                byNote[phone.noteIndex] = list;
            }
            list.AddRange(symbols);
        }

        // 多语声库：按音素集合判断这句歌词的语言；引擎用 language 选对应 phoneset。
        language = SvPhonemes.DetectLanguage(byNote.Values.SelectMany(item => item), language);

        // RenderPhone.noteIndex 是 phrase.notes 中的下标（不是 tick 位置）。
        // 没有音素的续音音符（"+"）把时值并到前一个音节上。
        var entries = new List<(double DurationMs, int Tone, List<string> Phones, string Language)>();
        for (int i = 0; i < phrase.notes.Length; i++)
        {
            var note = phrase.notes[i];
            if (byNote.TryGetValue(i, out var phones) && phones.Count > 0)
            {
                var noteLanguage = SvPhonemes.TryParseTag(note.lyric, out var tagged, out _)
                    ? tagged
                    : SvPhonemes.DetectLanguage(phones, language);
                entries.Add((note.durationMs, note.tone, phones, noteLanguage));
            }
            else if (entries.Count > 0 && (note.lyric ?? string.Empty).StartsWith("+"))
            {
                var last = entries[^1];
                last.DurationMs += note.durationMs;
                entries[^1] = last;
            }
        }

        var notes = new JArray();
        foreach (var entry in entries)
        {
            var symbols = new JArray(entry.Phones.Select(p => (JToken)p));
            notes.Add(new JObject
            {
                ["language"] = entry.Language,
                ["duration"] = Math.Max(0.01, entry.DurationMs / 1000.0),
                ["tone"] = entry.Tone,
                ["phones"] = symbols,
            });
        }

        return new JObject { ["notes"] = notes }.ToString(Formatting.None);
    }

    /// <summary>音素器已经给出 SV 音素；假名（默认音素器）在这里兜底转换。</summary>
    private static IReadOnlyList<string> ToSynthVPhone(string phoneme, string language)
    {
        if (string.IsNullOrWhiteSpace(phoneme) || phoneme == "+") return Array.Empty<string>();
        if (SvPhonemes.TryParseTag(phoneme, out var tagged, out var body))
            return SvPhonemes.ConvertByLanguage(body, tagged);
        if (!SvPhonemes.IsAscii(phoneme)) return SvPhonemes.Japanese(phoneme);
        return new[] { phoneme };
    }

    private static string BuildRenderRequest(List<DurationPhone> phones, float[] pitchMidi)
    {
        var phoneArray = new JArray(phones.Select(p => new JObject
        {
            ["language"] = p.Language,
            ["symbol"] = p.Symbol,
            ["frames"] = p.Frames,
        }));
        var pitchArray = new JArray(pitchMidi.Select(v => (JToken)(double)v));

        return new JObject
        {
            ["phones"] = phoneArray,
            ["pitch"] = pitchArray,
            ["controls"] = new JObject(),
        }.ToString(Formatting.None);
    }

    private static List<DurationPhone>? ParseDuration(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var root = JObject.Parse(json);
            if (root.ContainsKey("error")) return null;
            if (root["phones"] is not JArray array) return null;

            var list = new List<DurationPhone>(array.Count);
            foreach (var item in array.OfType<JObject>())
            {
                double seconds = (double?)item["duration"] ?? 0.1;
                list.Add(new DurationPhone
                {
                    Language = (string?)item["language"] ?? "english",
                    Symbol = (string?)item["symbol"] ?? "SP",
                    Frames = Math.Max(1, (int)Math.Round(seconds / FrameSeconds)),
                });
            }
            return list;
        }
        catch (Exception e)
        {
            AppLog.Warn($"解析 duration 响应失败: {e.Message}");
            return null;
        }
    }

    // ── 辅助 ───────────────────────────────────────────────────

    /// <summary>把宿主的 centitone 音高曲线按 5ms 一帧采样成 MIDI 整数音高。</summary>
    private static float[] ResamplePitch(RenderPhrase phrase, int frames)
    {
        var output = new float[frames];
        if (phrase.pitches is null || phrase.pitches.Length == 0)
        {
            Array.Fill(output, 60f);
            return output;
        }

        const int pitchInterval = 5;
        int pitchStart = phrase.position - phrase.leading;
        var axis = phrase.timeAxis;
        double frameStartMs = phrase.positionMs - phrase.leadingMs;

        for (int frame = 0; frame < frames; frame++)
        {
            double frameMs = frameStartMs + frame * FrameSeconds * 1000.0;
            int tick = axis.MsPosToTickPos(frameMs);
            int index = Math.Clamp((tick - pitchStart) / pitchInterval, 0, phrase.pitches.Length - 1);
            output[frame] = phrase.pitches[index] / 100f;
        }
        return output;
    }

    private static float[] ResampleLinear(float[] source, int sourceRate, int targetRate)
    {
        if (sourceRate == targetRate) return source;
        int length = (int)((long)source.Length * targetRate / sourceRate);
        if (length <= 0) return Array.Empty<float>();
        var output = new float[length];
        double ratio = (double)source.Length / length;
        for (int i = 0; i < length; i++)
        {
            double pos = i * ratio;
            int lo = (int)pos;
            int hi = Math.Min(lo + 1, source.Length - 1);
            double t = pos - lo;
            output[i] = (float)(source[lo] * (1 - t) + source[hi] * t);
        }
        return output;
    }

    private static IntPtr GetOrCreateHandle(SynthV2Singer singer)
    {
        lock (singer.HandleLock)
        {
            if (singer.NativeHandle != IntPtr.Zero) return singer.NativeHandle;

            AppLog.Info($"opensv_create: voice={singer.NativeVoicePath} models={singer.ModelsDir}");
            var handle = OpensvNative.Create(singer.NativeVoicePath, singer.ModelsDir, out var error);
            if (handle == IntPtr.Zero)
            {
                AppLog.Warn($"opensv_create 失败: {error}");
                PluginNotifier.Warn("opensv.synthv2.create-error", "opensv_create 失败: " + error);
                return IntPtr.Zero;
            }
            singer.NativeHandle = handle;
            return handle;
        }
    }

    private sealed class DurationPhone
    {
        public string Language { get; set; } = "english";
        public string Symbol { get; set; } = "SP";
        public int Frames { get; set; } = 1;
    }
}
