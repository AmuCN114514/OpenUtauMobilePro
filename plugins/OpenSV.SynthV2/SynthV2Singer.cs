using System.Text;
using Newtonsoft.Json;
using OpenUtau.Core.Ustx;

namespace OpenSV.SynthV2;

/// <summary>一个 SynthV 声库目录：容器模式（voice.nofs）或 OpenSV voice document 模式（voice.json + models/）。</summary>
public sealed class SynthV2Singer : USinger
{
    private static readonly List<USubbank> EmptySubbanks = new();

    private readonly string voiceDir;
    private readonly List<string> errors = new();
    private SynthV2Voice? manifest;
    private byte[]? avatarData;

    public SynthV2Singer(string voiceDir)
    {
        this.voiceDir = voiceDir;
        found = true;
    }

    public override string Id => voiceDir;
    public override string Name => manifest?.Name ?? Path.GetFileName(voiceDir);
    public override USingerType SingerType => PluginEntry.BridgeValue;
    public override string BasePath => voiceDir;
    public override string Location => voiceDir;
    public override string Author => manifest?.Vendor ?? string.Empty;
    public override string Version => manifest?.Version ?? string.Empty;
    public override IList<string> Errors => errors;
    public override byte[] AvatarData => avatarData!;
    public override IList<USubbank> Subbanks => EmptySubbanks;

    public string VoiceDir => voiceDir;
    /// <summary>声库清单（与 USinger.Voice 字符串成员区分）。</summary>
    public SynthV2Voice? Manifest => manifest;
    public string DefaultLanguage => manifest?.Language ?? "japanese";

    /// <summary>按声库语言选择插件自带的 SV 音素器（SV JA / SV ZH / SV EN）。</summary>
    public override string DefaultPhonemizer
    {
        get
        {
            var language = (manifest?.Language ?? string.Empty).Trim().ToLowerInvariant();
            return language switch
            {
                "japanese" or "ja" or "jp" => typeof(OpenSvJaPhonemizer).FullName!,
                "mandarin" or "chinese" or "zh" or "zh-cn" => typeof(OpenSvZhPhonemizer).FullName!,
                "english" or "en" => typeof(OpenSvEnPhonemizer).FullName!,
                _ => "OpenUtau.Core.DefaultPhonemizer",
            };
        }
    }

    /// <summary>传给 opensv_create 的声库路径：容器模式为 voice.nofs，document 模式为 voice.json。</summary>
    public string NativeVoicePath { get; private set; } = string.Empty;
    /// <summary>document 模式的模型根目录（opensv 按 models/&lt;角色&gt;/&lt;id&gt;.dnni 查找）；容器模式为空。</summary>
    public string ModelsDir { get; private set; } = string.Empty;
    public bool IsContainer { get; private set; }
    /// <summary>SynthV Flat 包目前只能导入与列出，尚不能交给 opensv 合成。</summary>
    public bool IsSupported { get; private set; } = true;

    /// <summary>opensv_create 返回的原生句柄，由渲染器懒创建，FreeMemory 释放。</summary>
    internal IntPtr NativeHandle { get; set; } = IntPtr.Zero;
    internal object HandleLock { get; } = new();

    public override void EnsureLoaded()
    {
        if (loaded) return;
        Reload();
    }

    public override void Reload()
    {
        errors.Clear();
        manifest = null;
        avatarData = null;
        loaded = false;

        var jsonPath = Path.Combine(voiceDir, "voice.json");
        var nofsPath = Path.Combine(voiceDir, "voice.nofs");
        var configPath = Path.Combine(voiceDir, "config.json");
        var modelsDir = Path.Combine(voiceDir, "models");
        IsSupported = true;

        if (File.Exists(nofsPath))
        {
            IsContainer = true;
            NativeVoicePath = nofsPath;
            ModelsDir = string.Empty;
        }
        else if (File.Exists(jsonPath))
        {
            IsContainer = false;
            NativeVoicePath = jsonPath;
            ModelsDir = Path.Combine(voiceDir, "models");
        }
        else
        {
            errors.Add("缺少 voice.nofs / voice.json");
            return;
        }

        try
        {
            if (File.Exists(jsonPath))
                manifest = JsonConvert.DeserializeObject<SynthV2Voice>(
                    File.ReadAllText(jsonPath, Encoding.UTF8));
        }
        catch (Exception e)
        {
            errors.Add("voice.json 解析失败: " + e.Message);
        }

        if (manifest?.Format == "sfpk" || (manifest is null && File.Exists(configPath) && Directory.Exists(modelsDir)))
        {
            if (manifest is null) manifest = ReadFlatManifest(configPath);
            var flatDoc = Path.Combine(voiceDir, "opensv-voice.json");
            if (!File.Exists(flatDoc)) flatDoc = FlatLayout.Ensure(voiceDir, manifest) ?? string.Empty;
            IsContainer = true;
            IsSupported = File.Exists(flatDoc);
            NativeVoicePath = flatDoc;
            ModelsDir = modelsDir;
            TryLoadAvatar();
            loaded = true;
            return;
        }

        if (IsContainer)
        {
            try
            {
                using var nofs = NofsContainer.Open(nofsPath);
                if (manifest is null)
                {
                    // 没有清单时从 NOFS 元数据补全基本信息。
                    var meta = nofs.ReadMetadata();
                    manifest = new SynthV2Voice
                    {
                        Name = meta.GetValueOrDefault(".name", Path.GetFileName(voiceDir)),
                        Vendor = meta.GetValueOrDefault(".vendor", string.Empty),
                        Language = meta.GetValueOrDefault(".language", "japanese"),
                        Phoneset = meta.GetValueOrDefault(".phoneset", "romaji"),
                        Version = meta.GetValueOrDefault(".version", string.Empty),
                        Container = "voice.nofs",
                    };
                    if (meta.TryGetValue(".multi", out var languages))
                        manifest.SupportLanguages = languages.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
                }
                var roles = nofs.ReadModelRoles();
                if (!roles.ContainsKey("model_duration") || !roles.ContainsKey("model_timbre_pred")
                    || !roles.ContainsKey("model_vocoder"))
                    errors.Add("voice.nofs 缺少 0x91 声库配置或模型角色");
            }
            catch (Exception e)
            {
                errors.Add(e.Message);
            }
        }
        else
        {
            if (manifest is null || string.IsNullOrEmpty(manifest.Duration)
                || string.IsNullOrEmpty(manifest.Acoustic) || string.IsNullOrEmpty(manifest.Vocoder))
            {
                errors.Add("voice.json 不是 OpenSV voice document（缺少 duration/acoustic/vocoder）");
            }
            else if (!Directory.Exists(ModelsDir))
            {
                errors.Add("缺少 models 目录");
            }
        }

        TryLoadAvatar();
        loaded = true;
    }

    public override void FreeMemory()
    {
        lock (HandleLock)
        {
            if (NativeHandle == IntPtr.Zero) return;
            try
            {
                OpensvNative.Destroy(NativeHandle);
            }
            catch
            {
                // 原生库不可用时忽略
            }
            NativeHandle = IntPtr.Zero;
        }
    }

    private static SynthV2Voice ReadFlatManifest(string configPath)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(configPath, Encoding.UTF8));
            var root = doc.RootElement;
            var manifest = new SynthV2Voice
            {
                Name = root.TryGetProperty("name", out var n) ? n.GetString() ?? "Unknown" : "Unknown",
                Version = root.TryGetProperty("version", out var v) ? v.GetString() ?? string.Empty : string.Empty,
                Format = "sfpk",
                Container = "voice.nofs",
            };
            if (root.TryGetProperty("models", out var models) && models.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var item in models.EnumerateArray())
                {
                    if (item.GetString() is { } id) manifest.Models.Add(id);
                }
            }
            return manifest;
        }
        catch
        {
            return new SynthV2Voice { Name = Path.GetFileName(Path.GetDirectoryName(configPath) ?? string.Empty), Format = "sfpk" };
        }
    }

    private void TryLoadAvatar()
    {
        foreach (var name in new[] { "portrait.png", "portrait.jpg", "avatar.png", "avatar.jpg", "profile.png" })
        {
            var path = Path.Combine(voiceDir, name);
            if (!File.Exists(path)) continue;
            try
            {
                avatarData = File.ReadAllBytes(path);
                return;
            }
            catch
            {
                // 头像不是必需的
            }
        }
    }
}
