namespace OpenSV.SynthV2;

/// <summary>只写进程内日志，避免插件依赖宿主日志库。</summary>
internal static class AppLog
{
    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    private static void Write(string level, string message)
    {
        try
        {
            Console.Error.WriteLine($"[OpenSV.SynthV2] {level} {message}");
        }
        catch
        {
            // 日志失败不影响合成
        }
    }
}
