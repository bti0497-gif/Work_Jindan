using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Jindan.Infrastructure.Cloud;

// One CurrentUser DPAPI envelope per authenticated app member. Client changes require a new grant.
public sealed class DriveGrantVault(string directory, string member)
{
    public sealed record Grant(string Client, string Refresh, bool Writable);
    readonly string path = Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(member)))+".bin");
    public Grant? Read(string client)
    {
        if (!File.Exists(path)) return null;
        var raw = Transform(File.ReadAllBytes(path), false);
        try { var grant = JsonSerializer.Deserialize<Grant>(raw); return grant?.Client == client ? grant : null; }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }
    public void Save(Grant grant)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var raw = JsonSerializer.SerializeToUtf8Bytes(grant);
        var temp = path+"."+Guid.NewGuid().ToString("N");
        try { File.WriteAllBytes(temp, Transform(raw,true)); File.Move(temp,path,true); }
        finally { CryptographicOperations.ZeroMemory(raw); File.Delete(temp); }
    }
    public void Forget() { if(File.Exists(path)) File.Delete(path); }
    [StructLayout(LayoutKind.Sequential)] struct Blob { public int Count; public IntPtr Data; }
    [DllImport("crypt32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool CryptProtectData(ref Blob input,string? desc,IntPtr entropy,IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("crypt32.dll",SetLastError=true)] static extern bool CryptUnprotectData(ref Blob input,IntPtr desc,IntPtr entropy,IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr mem);
    static byte[] Transform(byte[] bytes,bool protect)
    {
        var pin=GCHandle.Alloc(bytes,GCHandleType.Pinned);
        try {
            var input=new Blob{Count=bytes.Length,Data=pin.AddrOfPinnedObject()};
            Blob result;
            bool ok=protect?CryptProtectData(ref input,null,0,0,0,1,out result):CryptUnprotectData(ref input,0,0,0,0,1,out result);
            if(!ok)throw new CryptographicException(Marshal.GetLastWin32Error());
            try { var copy=new byte[result.Count]; Marshal.Copy(result.Data,copy,0,copy.Length); return copy; }
            finally { LocalFree(result.Data); }
        } finally { pin.Free(); }
    }
}
