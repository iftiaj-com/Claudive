using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Claudive.Core.Safety;

/// <summary>
/// Files only Claudive, run by this Windows user on this PC, can read. Uses the Windows Data
/// Protection API (DPAPI, user scope) with Claudive's own extra key. A copy of the file on another
/// PC or another Windows account cannot be read, and a person or program that opens it sees no
/// text. It is not proof against a program that runs as this same user and is written to
/// imitate Claudive. Hashing is not used: a hash cannot be read back.
/// </summary>
public static class SecureFile
{
    private static readonly byte[] Magic = "CLDV1\n"u8.ToArray();
    // Claudive's extra key. It ties the data to Claudive, on top of the Windows user.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Claudive.SecureFile.v1|7d0f6a8e-3c2b-4f55-9a61-2be1d4c8f0a3");

    public static void WriteText(string path, string text)
    {
        byte[] sealedBytes = Protect(Encoding.UTF8.GetBytes(text));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, [.. Magic, .. sealedBytes]);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>The text, or null when the file is missing or cannot be read by this user.</summary>
    public static string? ReadText(string path)
    {
        if (!File.Exists(path)) return null;
        byte[] all = File.ReadAllBytes(path);
        if (all.Length < Magic.Length || !all.AsSpan(0, Magic.Length).SequenceEqual(Magic)) return null;
        try { return Encoding.UTF8.GetString(Unprotect(all[Magic.Length..])); }
        catch (CryptographicFailure) { return null; }
    }

    private sealed class CryptographicFailure(string m) : Exception(m);

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public nint Data; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref Blob data, string? description, ref Blob entropy, nint reserved, nint prompt, int flags, out Blob output);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref Blob data, nint description, ref Blob entropy, nint reserved, nint prompt, int flags, out Blob output);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint mem);

    private const int UiForbidden = 0x1;

    private static byte[] Protect(byte[] plain) => Run(plain, protect: true);
    private static byte[] Unprotect(byte[] data) => Run(data, protect: false);

    private static byte[] Run(byte[] input, bool protect)
    {
        var inH = GCHandle.Alloc(input, GCHandleType.Pinned);
        var enH = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var inBlob = new Blob { Size = input.Length, Data = inH.AddrOfPinnedObject() };
            var enBlob = new Blob { Size = Entropy.Length, Data = enH.AddrOfPinnedObject() };
            bool ok = protect
                ? CryptProtectData(ref inBlob, "Claudive", ref enBlob, 0, 0, UiForbidden, out var outBlob)
                : CryptUnprotectData(ref inBlob, 0, ref enBlob, 0, 0, UiForbidden, out outBlob);
            if (!ok) throw new CryptographicFailure("Windows data protection failed: error " + Marshal.GetLastWin32Error());
            try
            {
                var result = new byte[outBlob.Size];
                Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
                return result;
            }
            finally { LocalFree(outBlob.Data); }
        }
        finally { inH.Free(); enH.Free(); }
    }
}
