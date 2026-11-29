using System.Security.Cryptography;
using System.Text;

namespace DriverLift.Sources;

/// <summary>
/// On-disk cache of source responses, so repeated checks don't hammer the source.
/// Only responses that parsed successfully are stored. Entries expire after <see cref="Ttl"/>.
/// </summary>
public sealed class ResponseCache
{
    public ResponseCache(string directory, TimeSpan ttl)
    {
        Directory = directory;
        Ttl = ttl;
    }

    public string Directory { get; }

    public TimeSpan Ttl { get; }

    /// <summary><c>%LOCALAPPDATA%\DriverLift\cache\&lt;name&gt;</c> with a 24 h TTL.</summary>
    public static ResponseCache Default(string name) => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriverLift", "cache", name),
        TimeSpan.FromHours(24));

    public bool TryGet(string key, out string value)
    {
        value = "";
        string path = PathFor(key);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || DateTime.UtcNow - info.LastWriteTimeUtc > Ttl)
            {
                return false;
            }

            value = File.ReadAllText(path, Encoding.UTF8);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Set(string key, string value)
    {
        string path = PathFor(key);
        try
        {
            System.IO.Directory.CreateDirectory(Directory);

            // Write then rename, so a parallel reader or a crash never sees a half-written entry.
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, value, Encoding.UTF8);
            File.Move(temp, path, overwrite: true);
        }
        catch (IOException)
        {
            // A cache that can't be written is only slower, never wrong.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>WHY a hash: keys are URLs with characters that aren't valid in file names.</summary>
    private string PathFor(string key) =>
        Path.Combine(Directory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".html");
}
