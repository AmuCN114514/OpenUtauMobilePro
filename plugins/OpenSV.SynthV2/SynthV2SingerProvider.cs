using System.Collections.Immutable;
using OpenUtauMobile.Plugin.Abstractions;

namespace OpenSV.SynthV2;

/// <summary>扫描歌手根目录下的 SynthV 声库（最深两级）。</summary>
public sealed class SynthV2SingerProvider : ISingerProvider
{
    public string Id => PluginEntry.ProviderId;

    public ImmutableArray<string> SingerTypeIds => ImmutableArray.Create(PluginEntry.SingerTypeId);

    public ValueTask<SingerDiscoveryResult> DiscoverAsync(
        SingerDiscoveryContext context,
        IProgress<SingerDiscoveryProgress> progress,
        CancellationToken cancellationToken)
    {
        PluginNotifier.Current = context.Notifications;
        var entries = ImmutableArray.CreateBuilder<SingerDiscoveryEntry>();
        foreach (var root in context.Roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(root.Path)) continue;

            foreach (var dir in EnumerateDirectories(root.Path, context))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsVoiceBank(dir))
                {
                    entries.Add(Load(dir, context));
                    continue;
                }
                foreach (var sub in EnumerateDirectories(dir, context))
                {
                    if (IsVoiceBank(sub)) entries.Add(Load(sub, context));
                }
            }
        }
        return ValueTask.FromResult(new SingerDiscoveryResult(entries.ToImmutable()));
    }

    private static IEnumerable<string> EnumerateDirectories(string path, SingerDiscoveryContext context)
    {
        try
        {
            return Directory.EnumerateDirectories(path).ToArray();
        }
        catch (Exception e)
        {
            context.Log.Write(new PluginDiagnostic(
                "opensv.synthv2.scan", $"无法读取目录: {path}", PluginDiagnosticSeverity.Warning, path), e);
            return Array.Empty<string>();
        }
    }

    private static bool IsVoiceBank(string dir) =>
        File.Exists(Path.Combine(dir, "voice.nofs")) || File.Exists(Path.Combine(dir, "voice.json"));

    private static SingerDiscoveryEntry Load(string dir, SingerDiscoveryContext context)
    {
        try
        {
            var singer = new SynthV2Singer(dir);
            singer.EnsureLoaded();
            var name = singer.Name;
            var availability = !singer.IsSupported
                ? SingerAvailability.Unsupported
                : singer.Errors.Count == 0 ? SingerAvailability.Ready : SingerAvailability.Invalid;
            if (availability == SingerAvailability.Unsupported)
            {
                context.Log.Write(new PluginDiagnostic(
                    "opensv.synthv2.flat-unsupported", $"SynthV Flat 声库暂不支持合成: {dir}",
                    PluginDiagnosticSeverity.Warning, dir));
            }
            if (availability == SingerAvailability.Invalid)
            {
                context.Log.Write(new PluginDiagnostic(
                    "opensv.synthv2.load", $"声库不可用: {dir}: {string.Join("; ", singer.Errors)}",
                    PluginDiagnosticSeverity.Warning, dir));
            }
            return new SingerDiscoveryEntry(dir, name, availability, singer);
        }
        catch (Exception e)
        {
            context.Log.Write(new PluginDiagnostic(
                "opensv.synthv2.load", $"声库加载失败: {dir}", PluginDiagnosticSeverity.Error, dir), e);
            return new SingerDiscoveryEntry(dir, Path.GetFileName(dir), SingerAvailability.Invalid);
        }
    }
}
