using System.Collections.Immutable;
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
