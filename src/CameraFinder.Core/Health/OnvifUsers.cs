using System.Net;
using System.Xml.Linq;

namespace CameraFinder.Core.Health;

/// <summary>A user account on a camera: its name and level (Administrator, Operator, User, Anonymous).</summary>
public sealed record OnvifUser(string Name, string Level);

public static partial class OnvifAdmin
{
    // ---------- Users and passwords ----------

    /// <summary>The camera's user accounts (ONVIF GetUsers; needs an administrator login).</summary>
    public static async Task<(List<OnvifUser>? Users, string? Problem)> GetUsersAsync(IPAddress camera, int port, Credentials? login, IPAddress? source, CancellationToken ct)
    {
        using var s = await OpenAsync(camera, port, login, source, ct);
        if (s == null) return (null, "The camera does not answer over ONVIF.");
        var r = await s.Call(OnvifClient.Device("GetUsers"), ct);
        if (r.Doc == null) return (null, Refused(r, "list its users"));
        return (ReadUsers(r.Doc), null);
    }

    public static List<OnvifUser> ReadUsers(XDocument doc) =>
        doc.Descendants().Where(e => e.Name.LocalName == "User")
            .Select(u => new OnvifUser(
                u.Elements().FirstOrDefault(e => e.Name.LocalName == "Username")?.Value.Trim() ?? "",
                u.Elements().FirstOrDefault(e => e.Name.LocalName == "UserLevel")?.Value.Trim() ?? "User"))
            .Where(u => u.Name.Length > 0).ToList();

    /// <summary>Why a new camera password is not good enough, or null. Cameras often have stricter rules of their own.</summary>
    public static string? PasswordProblem(string user, string password)
    {
        if (password.Length < 8) return "Use at least 8 characters.";
        if (password.Length > 64) return "Use at most 64 characters (many cameras refuse longer ones).";
        if (password.Equals(user, StringComparison.OrdinalIgnoreCase)) return "The password must not be the user name.";
        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit)) return "Use letters and numbers (most cameras require both).";
        string[] common = { "password", "12345678", "123456789", "admin123", "admin1234", "qwerty123", "password1", "abc12345" };
        if (common.Contains(password, StringComparer.OrdinalIgnoreCase)) return "That password is on every list of common passwords. Choose another.";
        if (password.Any(c => c < 0x20 || c > 0x7E)) return "Use only letters, numbers and ordinary symbols (cameras refuse others).";
        return null;
    }

    public static string SetUserBody(string user, string password, string level) =>
        $"<tds:SetUser xmlns:tds=\"{Tds}\" xmlns:tt=\"{Tt}\"><tds:User>" +
        $"<tt:Username>{OnvifClient.SecurityElement(user)}</tt:Username><tt:Password>{OnvifClient.SecurityElement(password)}</tt:Password>" +
        $"<tt:UserLevel>{OnvifClient.SecurityElement(level)}</tt:UserLevel></tds:User></tds:SetUser>";

    /// <summary>
    /// Changes one user's password on the camera (ONVIF SetUser), keeping the user's level. When it is the login in use,
    /// the caller should save the new password for the camera.
    /// </summary>
    public static async Task<OnvifChangeResult> SetPasswordAsync(IPAddress camera, int port, Credentials? login, IPAddress? source,
        string user, string newPassword, CancellationToken ct)
    {
        if (PasswordProblem(user, newPassword) is { } why) return new(false, why);
        using var s = await OpenAsync(camera, port, login, source, ct);
        if (s == null) return new(false, "The camera does not answer over ONVIF.");
        var users = await s.Call(OnvifClient.Device("GetUsers"), ct);
        if (users.Doc == null) return new(false, Refused(users, "list its users"));
        var match = ReadUsers(users.Doc).FirstOrDefault(u => u.Name.Equals(user, StringComparison.Ordinal));
        if (match == null) return new(false, $"The camera has no user \"{user}\".");
        var r = await s.Call(SetUserBody(match.Name, newPassword, match.Level), ct);
        if (r.Doc == null) return new(false, Refused(r, "change the password"));
        return new(true, $"Done. The password of \"{match.Name}\" is changed.");
    }
}
