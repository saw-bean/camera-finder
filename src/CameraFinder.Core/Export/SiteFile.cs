using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CameraFinder.Core.Data;

namespace CameraFinder.Core.Export;

/// <summary>A login kept for a device or a site: the key it is filed under, user name and password.</summary>
public sealed record SavedLogin(string Key, string User, string Password);

/// <summary>Everything about one customer site, to move it to another laptop or give it to a coworker.</summary>
public sealed record SitePackage
{
    public Site Site { get; init; } = new();
    public List<DeviceProfile> Devices { get; init; } = new();
    /// <summary>Logins of the site and its devices (only in the encrypted file).</summary>
    public List<SavedLogin> Logins { get; init; } = new();
    public string? SnmpCommunity { get; init; }
    public DateTime Exported { get; init; }
}

/// <summary>
/// The site file (.cfsite): the site, its devices, notes and logins, encrypted with a password the technician chooses
/// (AES-256-GCM, key from PBKDF2-SHA256 with 600,000 rounds and a random salt). Without the password the file shows
/// nothing, not even the site's name; a wrong password or a changed file is refused.
/// </summary>
public static class SiteFile
{
    public const string Extension = ".cfsite";
    private const string Header = "CAMERA-FINDER-SITE 1";
    private const int Iterations = 600_000, SaltBytes = 16, NonceBytes = 12, TagBytes = 16, KeyBytes = 32;
    public const int MinPasswordLength = 8;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Why a password is not good enough for a site file, or null.</summary>
    public static string? PasswordProblem(string password) =>
        password.Length < MinPasswordLength ? $"Use at least {MinPasswordLength} characters: the file holds the site's logins." : null;

    public static string Write(SitePackage package, string password, int iterations = Iterations)
    {
        if (PasswordProblem(password) is { } why) throw new ArgumentException(why);
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(package, Json);
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes), nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, KeyBytes);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagBytes];
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Encrypt(nonce, plain, cipher, tag, Encoding.ASCII.GetBytes(Header));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
        var envelope = new Dictionary<string, object>
        {
            ["kdf"] = "PBKDF2-SHA256", ["iterations"] = iterations, ["cipher"] = "AES-256-GCM",
            ["salt"] = Convert.ToBase64String(salt), ["nonce"] = Convert.ToBase64String(nonce),
            ["tag"] = Convert.ToBase64String(tag), ["data"] = Convert.ToBase64String(cipher),
        };
        return Header + "\n" + JsonSerializer.Serialize(envelope) + "\n";
    }

    /// <exception cref="ArgumentException">Not a site file, wrong password, or the file was changed.</exception>
    public static SitePackage Read(string text, string password)
    {
        if (text.Length > 50 * 1024 * 1024) throw new ArgumentException("File too large (over 50 MB).");
        int nl = text.IndexOf('\n');
        if (nl < 0 || text[..nl].Trim() != Header) throw new ArgumentException("Not a Camera Finder site file.");
        byte[] salt, nonce, tag, cipher;
        int iterations;
        try
        {
            using var doc = JsonDocument.Parse(text[(nl + 1)..], new JsonDocumentOptions { MaxDepth = 4 });
            var r = doc.RootElement;
            if (r.GetProperty("kdf").GetString() != "PBKDF2-SHA256" || r.GetProperty("cipher").GetString() != "AES-256-GCM")
                throw new ArgumentException("This site file was made by a newer Camera Finder.");
            iterations = r.GetProperty("iterations").GetInt32();
            salt = Convert.FromBase64String(r.GetProperty("salt").GetString()!);
            nonce = Convert.FromBase64String(r.GetProperty("nonce").GetString()!);
            tag = Convert.FromBase64String(r.GetProperty("tag").GetString()!);
            cipher = Convert.FromBase64String(r.GetProperty("data").GetString()!);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            throw new ArgumentException("The site file is damaged.");
        }
        if (iterations is < 100_000 or > 10_000_000 || salt.Length != SaltBytes || nonce.Length != NonceBytes || tag.Length != TagBytes)
            throw new ArgumentException("The site file is damaged.");

        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, KeyBytes);
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(nonce, cipher, tag, plain, Encoding.ASCII.GetBytes(Header));
            return JsonSerializer.Deserialize<SitePackage>(plain, Json) ?? throw new ArgumentException("The site file is empty.");
        }
        catch (CryptographicException) { throw new ArgumentException("Wrong password, or the file was changed after it was saved."); }
        catch (JsonException) { throw new ArgumentException("The site file is damaged."); }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}
