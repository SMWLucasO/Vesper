using System.Security.Cryptography;
using System.Text;

namespace Vesper.Player;

/// <summary>An empty file remembers an interrupted sound route without storing
/// window titles or executable paths. The owner holds the file exclusively.</summary>
internal sealed class RouteClaim : IDisposable
{
    private readonly FileStream lease;

    private RouteClaim(FileStream lease) => this.lease = lease;

    private static string FileName(string folder, string image, int role)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(image.ToUpperInvariant())));
        return Path.Combine(folder, $"{hash}.{role}.route");
    }

    internal static bool Exists(string folder, string image, int role) => File.Exists(FileName(folder, image, role));

    internal static RouteClaim Acquire(string folder, string image, int role, bool reopen = false)
    {
        if (!reopen) Directory.CreateDirectory(folder);
        string file = FileName(folder, image, role);
        return new(new FileStream(file, reopen ? FileMode.Open : FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
    }

    internal void Complete()
    {
        lease.Dispose();
        File.Delete(lease.Name);
    }

    public void Dispose() => lease.Dispose();
}
