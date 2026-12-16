using System.Reflection;
using System.Runtime.InteropServices;

namespace OpenSV.SynthV2;

/// <summary>OpenSV+ C ABI（opensv.h，api version 3）的托管封装。</summary>
internal static unsafe class OpensvNative
{
    private const string LibName = "opensv_native";
    private static string? loadError;
    private static bool resolverInstalled;

    /// <summary>宿主 APK 里带了 libopensv_native.so 时，普通 DllImport 就能解析。</summary>
    public static bool Available(out string? error)
    {
        EnsureResolver();
        error = loadError;
        try
        {
            return ApiVersion() >= 3;
        }
        catch (Exception e)
        {
            loadError = e.Message;
            error = loadError;
            return false;
        }
    }

    /// <summary>找不到时按插件目录、native 子目录、环境变量等顺序再试一次。</summary>
    private static void EnsureResolver()
    {
        if (resolverInstalled) return;
        resolverInstalled = true;
        NativeLibrary.SetDllImportResolver(typeof(OpensvNative).Assembly, static (name, assembly, searchPath) =>
        {
            if (name != LibName) return IntPtr.Zero;

            var candidates = new List<string>();
            var env = Environment.GetEnvironmentVariable("OPENSV_NATIVE_PATH");
            if (!string.IsNullOrEmpty(env)) candidates.Add(env);

            var pluginDir = Path.GetDirectoryName(assembly.Location);
            if (!string.IsNullOrEmpty(pluginDir))
            {
                candidates.Add(Path.Combine(pluginDir, "libopensv_native.so"));
                candidates.Add(Path.Combine(pluginDir, "native", "libopensv_native.so"));
            }

            foreach (var candidate in candidates)
            {
                if (!File.Exists(candidate)) continue;
                if (NativeLibrary.TryLoad(candidate, out var handle))
                {
                    return handle;
                }
                loadError = $"加载失败: {candidate}";
            }

            // 最后交给系统的 native library 目录（APK 内置库）。
            if (NativeLibrary.TryLoad(name, assembly, searchPath, out var fallback))
            {
                return fallback;
            }
            loadError ??= "宿主未内置 libopensv_native.so，且插件目录里也没有";
            return IntPtr.Zero;
        });
    }

    [DllImport(LibName, EntryPoint = "opensv_api_version", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ApiVersion();

    [DllImport(LibName, EntryPoint = "opensv_create", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CreateCore(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string voicePath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string modelsPath,
        byte* errorBuffer,
        int errorCapacity);

    [DllImport(LibName, EntryPoint = "opensv_destroy", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void Destroy(IntPtr handle);

    [DllImport(LibName, EntryPoint = "opensv_execute", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr ExecuteCore(
        IntPtr handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string operation,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string requestJson,
        IntPtr cancelCallback,
        IntPtr cancelContext);

    [DllImport(LibName, EntryPoint = "opensv_result_json", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr ResultJsonCore(IntPtr result);

    [DllImport(LibName, EntryPoint = "opensv_result_samples", CallingConvention = CallingConvention.Cdecl)]
    private static extern float* ResultSamplesCore(IntPtr result);

    [DllImport(LibName, EntryPoint = "opensv_result_count", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ResultCountCore(IntPtr result);

    [DllImport(LibName, EntryPoint = "opensv_result_rate", CallingConvention = CallingConvention.Cdecl)]
    private static extern double ResultRateCore(IntPtr result);

    [DllImport(LibName, EntryPoint = "opensv_result_free", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void ResultFree(IntPtr result);

    public static IntPtr Create(string voicePath, string modelsPath, out string error)
    {
        const int capacity = 2048;
        var buffer = new byte[capacity];
        fixed (byte* p = buffer)
        {
            var handle = CreateCore(voicePath, modelsPath, p, capacity);
            error = handle == IntPtr.Zero
                ? System.Text.Encoding.UTF8.GetString(buffer).TrimEnd('\0')
                : string.Empty;
            return handle;
        }
    }

    public static IntPtr Execute(IntPtr handle, string operation, string requestJson)
        => ExecuteCore(handle, operation, requestJson, IntPtr.Zero, IntPtr.Zero);

    public static string ResultJson(IntPtr result)
    {
        var ptr = ResultJsonCore(result);
        return ptr == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUTF8(ptr) ?? string.Empty;
    }

    public static float[] ResultSamples(IntPtr result)
    {
        int count = ResultCountCore(result);
        if (count <= 0) return Array.Empty<float>();
        var src = ResultSamplesCore(result);
        var dst = new float[count];
        for (int i = 0; i < count; i++) dst[i] = src[i];
        return dst;
    }

    public static double ResultRate(IntPtr result) => ResultRateCore(result);
}
