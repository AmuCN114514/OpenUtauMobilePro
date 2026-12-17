using System.Collections.Immutable;
using OpenUtau.Api;
using OpenUtau.Core.Api;
using OpenUtau.Core.Ustx;
using OpenUtauMobile.Plugin.Abstractions;

[assembly: SingerPlugin(typeof(OpenSV.SynthV2.PluginEntry), contractVersion: 4)]

namespace OpenSV.SynthV2;

/// <summary>SynthV 2（OpenSV+ 引擎）歌手插件入口。</summary>
public sealed class PluginEntry : ISingerPlugin
{
    public const string PluginId = "opensv.synthv2";
    public const string SingerTypeId = PluginId + ":voice";
    public const string ProviderId = PluginId + ":provider";
    public const string RendererId = PluginId + ":render";
    public const string InstallerId = PluginId + ":svpk";
    public const string FlatInstallerId = PluginId + ":sfpk";

    // 插件只能用 0x10000000 起的桥接值，不能改宿主 USingerType 枚举。
    public const USingerType BridgeValue = (USingerType)0x10010001;

    public SingerPluginDescriptor Descriptor => new(PluginId, "SynthV");

    public void Register(ISingerPluginRegistrar registrar)
    {
        // 宿主只扫描 Plugins 目录里的 DLL；内置插件需要自己把音素器注册进工厂。
        foreach (var type in typeof(PluginEntry).Assembly.GetExportedTypes())
        {
            if (!type.IsAbstract && type.IsSubclassOf(typeof(Phonemizer)))
            {
                PhonemizerFactory.Get(type);
            }
        }
        PhonemizerFactory.BuildList();
        AppLog.Info("插件已注册：音素器 SV JA/SV ZH/SV EN、歌手类型、渲染器 " + RendererId);

        registrar.RegisterSingerType(new SingerTypeDescriptor(
            Id: SingerTypeId,
            BridgeValue: BridgeValue,
            DisplayName: "SynthV",
            RendererIds: ImmutableArray.Create(RendererId),
            DefaultRendererId: RendererId));

        registrar.RegisterProvider(new SynthV2SingerProvider());
        registrar.RegisterInstaller(new SvpkInstaller());
        registrar.RegisterInstaller(new SynthVFlatInstaller());
    }
}
