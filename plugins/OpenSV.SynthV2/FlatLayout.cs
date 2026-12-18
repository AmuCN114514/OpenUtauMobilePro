using Newtonsoft.Json.Linq;

namespace OpenSV.SynthV2;

/// <summary>把 SynthV Flat 声库摆成 opensv 能读的 voice document（按模型大小推断角色）。</summary>
internal static class FlatLayout
{
    public static string? Ensure(string dir, SynthV2Voice manifest)
    {
        try
        {
            var models = Path.Combine(dir, "models");
            var doc = Path.Combine(dir, "opensv-voice.json");
            if (File.Exists(doc)) return doc;
            if (!Directory.Exists(models)) return null;

            var files = manifest.Models
                .Select(id => new FileInfo(Path.Combine(models, id + ".dnni")))
                .Where(info => info.Exists)
                .OrderByDescending(info => info.Length)
                .Take(4)
                .ToList();
            if (files.Count < 4) return null;

            // 与 SV1 声库的模型体积特征一致：最大的是 duration(gen2a)，
            // 然后 f0、vocoder(nhv)、acoustic(dds)。
            var roles = new[] { "duration", "f0", "vocoder", "acoustic" };
            var ids = new Dictionary<string, string>();
            for (int i = 0; i < 4; i++)
            {
                var id = Path.GetFileNameWithoutExtension(files[i].Name);
                var roleDir = Path.Combine(models, roles[i]);
                Directory.CreateDirectory(roleDir);
                File.Move(files[i].FullName, Path.Combine(roleDir, files[i].Name), overwrite: true);
                ids[roles[i]] = id;
            }
            var obj = new JObject
            {
                ["name"] = manifest.Name,
                ["vendor"] = manifest.Vendor,
                ["language"] = manifest.Language,
                ["phoneset"] = manifest.Phoneset,
                ["version"] = manifest.Version,
                ["support_languages"] = new JArray(manifest.SupportLanguages),
                ["duration"] = ids["duration"],
                ["f0"] = ids["f0"],
                ["vocoder"] = ids["vocoder"],
                ["acoustic"] = ids["acoustic"],
            };
            File.WriteAllText(doc, obj.ToString());
            return doc;
        }
        catch (Exception e)
        {
            AppLog.Warn("FlatLayout 失败: " + e.Message);
            return null;
        }
    }
}
