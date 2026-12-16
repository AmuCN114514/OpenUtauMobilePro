using OpenUtauMobile.Plugin.Abstractions;

namespace OpenSV.SynthV2;

/// <summary>把渲染阶段的严重问题转成宿主界面能看到的插件警告（缺少原生库等）。</summary>
internal static class PluginNotifier
{
    public static IPluginNotifications? Current { get; set; }

    public static void Warn(string code, string message)
    {
        try
        {
            Current?.PublishWarning(new PluginWarning(code, message));
        }
        catch
        {
            // 通知失败不影响渲染流程
        }
    }

    public static void Clear(string code)
    {
        try
        {
            Current?.ClearWarning(code);
        }
        catch
        {
            // 同上
        }
    }
}
