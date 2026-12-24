#if LOCAL_DEVELOPER
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace San14Tenkazu;

internal static partial class GameMemory
{
    internal sealed partial class AdvancedPermit
    {
        // DPAPI uses the current Windows user's profile. Do not accept plaintext
        // diagnostics, configuration imports or a machine-wide key as receipts.
        private static class ReloadStore
        {
            private const int MaxSize = 8192;
            private const int NoUi = 1;

            [StructLayout(LayoutKind.Sequential)]
            private struct Blob
            {
                internal int Size;
                internal IntPtr Data;
            }

            [DllImport("crypt32.dll", SetLastError = true)]
            private static extern bool CryptProtectData(ref Blob input, IntPtr description, IntPtr entropy,
                IntPtr reserved, IntPtr prompt, int flags, out Blob output);

            [DllImport("crypt32.dll", SetLastError = true)]
            private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy,
                IntPtr reserved, IntPtr prompt, int flags, out Blob output);

            [DllImport("kernel32.dll")]
            private static extern IntPtr LocalFree(IntPtr address);

            private static byte[] Transform(byte[] bytes, bool protect)
            {
                var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                Blob output = default;
                try
                {
                    var input = new Blob { Size = bytes.Length, Data = pinned.AddrOfPinnedObject() };
                    bool ok = protect
                        ? CryptProtectData(ref input, 0, 0, 0, 0, NoUi, out output)
                        : CryptUnprotectData(ref input, 0, 0, 0, 0, NoUi, out output);
                    if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
                    if (output.Size is <= 0 or > MaxSize || output.Data == 0)
                        throw new InvalidDataException("Invalid protected receipt size.");
                    byte[] result = new byte[output.Size];
                    Marshal.Copy(output.Data, result, 0, result.Length);
                    return result;
                }
                finally
                {
                    if (output.Data != 0) LocalFree(output.Data);
                    pinned.Free();
                }
            }

            internal static string Location(string root, GameIdentity reader, AdvancedTrial kind)
            {
                if (!ReloadRecord.Supports(reader) || AdvancedTrialPolicy.ReloadCommand(kind) is null)
                    throw new InvalidDataException(L.Compatibility.Unavailable);
                return Path.Combine(root, "compatibility", "command-receipts", reader.ExeHash, kind + ".dpapi");
            }

            internal static ReloadRecord? Read(string path) => ReadValue<ReloadRecord>(path);

            internal static T? ReadValue<T>(string path) where T : class
            {
                try
                {
                    using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (input.Length is <= 32 or > MaxSize + 32) throw new InvalidDataException("Invalid receipt length.");
                    byte[] envelope = new byte[input.Length];
                    input.ReadExactly(envelope);
                    var data = envelope.AsSpan(32);
                    // Require an exact file boundary even if a platform decoder
                    // tolerates trailing bytes. DPAPI authenticates the payload.
                    if (!SHA256.HashData(data).AsSpan().SequenceEqual(envelope.AsSpan(0, 32)))
                        throw new InvalidDataException("Incomplete receipt.");
                    return JsonSerializer.Deserialize<T>(Transform(data.ToArray(), false))
                        ?? throw new InvalidDataException("Empty receipt.");
                }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
            }

            internal static void Write(string path, ReloadRecord receipt) => WriteValue(path, receipt);

            internal static void WriteValue<T>(string path, T receipt) where T : class
            {
                byte[] payload = Transform(JsonSerializer.SerializeToUtf8Bytes(receipt), true);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        file.Write(SHA256.HashData(payload));
                        file.Write(payload);
                        file.Flush(true);
                    }
                    if (!receipt.Equals(ReadValue<T>(temporary))) throw new InvalidDataException("Receipt round trip failed.");
                    File.Move(temporary, path, true);
                }
                finally { File.Delete(temporary); }
            }
        }
    }
}
#endif
