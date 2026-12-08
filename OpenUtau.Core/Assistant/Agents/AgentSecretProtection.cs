using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OpenUtau.Core.Util;

namespace OpenUtau.Core.Assistant.Agents {
    /// <summary>
    /// 凭据保护。Windows 使用当前用户的 DPAPI；移动端没有等价系统接口，
    /// 改用本机随机密钥做 AES-GCM，密钥文件放在应用私有目录，避免明文落进配置 JSON。
    /// </summary>
    public static class AgentSecretProtection {
        [StructLayout(LayoutKind.Sequential)]
        struct Blob { public int Size; public IntPtr Data; }
        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy, IntPtr reserved,
            IntPtr prompt, int flags, out Blob output);
        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved,
            IntPtr prompt, int flags, out Blob output);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr mem);

        const int NonceSize = 12;
        const int TagSize = 16;
        static readonly object keyGate = new object();

        public static string Protect(string text) => Convert.ToBase64String(Transform(Encoding.UTF8.GetBytes(text), true));
        public static string Unprotect(string text) {
            var bytes = Transform(Convert.FromBase64String(text), false);
            try { return Encoding.UTF8.GetString(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }

        static byte[] Transform(byte[] bytes, bool protect) {
            if (OperatingSystem.IsWindows()) {
                return WindowsTransform(bytes, protect);
            }
            if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                return LocalTransform(bytes, protect);
            }
            throw new PlatformNotSupportedException("当前平台暂不支持保存 API Key，请改用环境变量。");
        }

        static byte[] LocalTransform(byte[] bytes, bool protect) {
            var key = LoadOrCreateKey();
            try {
                if (protect) {
                    var nonce = RandomNumberGenerator.GetBytes(NonceSize);
                    var cipher = new byte[bytes.Length];
                    var tag = new byte[TagSize];
                    using var aes = new AesGcm(key, TagSize);
                    aes.Encrypt(nonce, bytes, cipher, tag);
                    var result = new byte[NonceSize + TagSize + cipher.Length];
                    Buffer.BlockCopy(nonce, 0, result, 0, NonceSize);
                    Buffer.BlockCopy(tag, 0, result, NonceSize, TagSize);
                    Buffer.BlockCopy(cipher, 0, result, NonceSize + TagSize, cipher.Length);
                    return result;
                } else {
                    if (bytes.Length < NonceSize + TagSize) {
                        throw new CryptographicException("凭据数据不完整。");
                    }
                    var nonce = bytes.AsSpan(0, NonceSize);
                    var tag = bytes.AsSpan(NonceSize, TagSize);
                    var cipher = bytes.AsSpan(NonceSize + TagSize);
                    var plain = new byte[cipher.Length];
                    using var aes = new AesGcm(key, TagSize);
                    aes.Decrypt(nonce, cipher, tag, plain);
                    return plain;
                }
            } finally {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        static byte[] LoadOrCreateKey() {
            var path = Path.Combine(PathManager.Inst.DataPath, "assistant.key");
            lock (keyGate) {
                if (File.Exists(path)) {
                    var existing = File.ReadAllBytes(path);
                    if (existing.Length == 32) {
                        return existing;
                    }
                }
                var key = RandomNumberGenerator.GetBytes(32);
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllBytes(path, key);
                return key;
            }
        }

        static byte[] WindowsTransform(byte[] bytes, bool protect) {
            var input = new Blob { Size = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length) };
            Blob output = default;
            try {
                Marshal.Copy(bytes, 0, input.Data, bytes.Length);
                bool ok = protect ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output)
                    : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output);
                if (!ok) throw new CryptographicException("无法读取或保护当前 Windows 用户的密钥。");
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            } finally {
                CryptographicOperations.ZeroMemory(bytes);
                Marshal.Copy(bytes, 0, input.Data, input.Size);
                Marshal.FreeHGlobal(input.Data);
                if (output.Data != IntPtr.Zero) {
                    if (!protect && output.Size > 0) Marshal.Copy(new byte[output.Size], 0, output.Data, output.Size);
                    LocalFree(output.Data);
                }
            }
        }
    }
}
