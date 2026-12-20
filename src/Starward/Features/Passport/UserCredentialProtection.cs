using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Starward.Features.Passport;

internal static class UserCredentialProtection
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("StarwardPlus.Passport.v1");

    internal static byte[] Protect(string value)
    {
        byte[] plain = Encoding.UTF8.GetBytes(value);
        try { return Transform(plain, protect: true); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal static string Unprotect(byte[] value)
    {
        byte[] plain = Transform(value, protect: false);
        try { return Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private static unsafe byte[] Transform(byte[] input, bool protect)
    {
        fixed (byte* data = input, entropy = Entropy)
        {
            var source = new Blob { Length = input.Length, Data = (nint)data };
            var purpose = new Blob { Length = Entropy.Length, Data = (nint)entropy };
            Blob output;
            bool success = protect
                ? CryptProtectData(ref source, "Starward Plus passport", ref purpose, 0, 0, 1, out output)
                : CryptUnprotectData(ref source, 0, ref purpose, 0, 0, 1, out output);
            if (!success) throw new CryptographicException(Marshal.GetLastWin32Error());
            try
            {
                byte[] result = new byte[output.Length];
                Marshal.Copy(output.Data, result, 0, result.Length);
                return result;
            }
            finally { LocalFree(output.Data); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { internal int Length; internal nint Data; }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, string description, ref Blob entropy, nint reserved, nint prompt, uint flags, out Blob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, nint description, ref Blob entropy, nint reserved, nint prompt, uint flags, out Blob output);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
