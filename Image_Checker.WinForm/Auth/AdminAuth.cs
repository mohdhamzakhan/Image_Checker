using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Image_Checker.WinForm.Auth;

/// <summary>
/// The ONE place that decides whether the administrator password is needed.
///
///  * No password in the source code. The first protected action asks the administrator to CREATE one.
///  * Only a salted PBKDF2-SHA256 hash is stored (210,000 iterations), never the password.
///  * A successful sign-in opens a settings session for 10 minutes (the timer restarts on every protected action),
///    so the password is not asked again and again. "Lock Settings" ends the session at once.
///  * After 5 wrong passwords in a row the dialog refuses for a while (15 s, then longer).
///  * The audit log records who did what (sign-in ok / failed, password changed), never a password.
///
/// Use:  if (!AdminAuth.Require(this)) return;   as the first line of anything that must be protected.
/// </summary>
public static class AdminAuth
{
    private const int Iterations = 210_000;
    private const int SaltSize = 16;
    private const int HashSize = 32;
    public const int MinPasswordLength = 8;

    private static readonly TimeSpan SessionLength = TimeSpan.FromMinutes(10);
    private static readonly object Gate = new();
    private static DateTime _sessionUntil = DateTime.MinValue;
    private static int _failures;
    private static DateTime _lockedUntil = DateTime.MinValue;

    private sealed class Credential
    {
        public int Version { get; set; } = 1;
        public int Iterations { get; set; }
        public string Salt { get; set; } = "";
        public string Hash { get; set; } = "";
        public string Updated { get; set; } = "";
    }

    // ProgramData first (shared by all Windows users of this PC), the program folder as a fallback
    private static readonly string[] Locations =
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Image_Checker"),
        AppContext.BaseDirectory
    };

    private const string FileName = "admin.cred";

    // ─────────────────────────────────────────────────────────────
    //  State
    // ─────────────────────────────────────────────────────────────
    public static bool IsConfigured => FindCredentialFile() != null;

    public static bool IsUnlocked
    {
        get { lock (Gate) return DateTime.UtcNow < _sessionUntil; }
    }

    public static void Lock()
    {
        lock (Gate) _sessionUntil = DateTime.MinValue;
        Audit("settings locked");
    }

    private static void StartSession()
    {
        lock (Gate)
        {
            _sessionUntil = DateTime.UtcNow + SessionLength;
            _failures = 0;
        }
    }

    // ─────────────────────────────────────────────────────────────
    //  Public entry points
    // ─────────────────────────────────────────────────────────────

    /// <summary>true = the caller may continue. false = cancelled or not authenticated: do NOT open the form.</summary>
    public static bool Require(IWin32Window? owner = null)
    {
        lock (Gate)
        {
            if (DateTime.UtcNow < _sessionUntil)
            {
                _sessionUntil = DateTime.UtcNow + SessionLength;      // sliding: using settings keeps the session alive
                return true;
            }
        }

        if (!IsConfigured) return RunSetup(owner);

        using var dlg = new PasswordDialog(PasswordDialog.Mode.Login, v => TryLogin(v[0]));
        return dlg.ShowDialog(owner) == DialogResult.OK;
    }

    /// <summary>Asks for the current password, then for a new one.</summary>
    public static bool ChangePassword(IWin32Window? owner = null)
    {
        if (!IsConfigured) return RunSetup(owner);

        using var dlg = new PasswordDialog(PasswordDialog.Mode.Change, v =>
        {
            string? login = TryLogin(v[0]);                 // checks the current password (same throttling)
            if (login != null) return login;

            string? rule = CheckRules(v[1]);
            if (rule != null) return rule;
            if (v[1] != v[2]) return "The two new passwords are not the same.";

            try { SaveCredential(v[1]); }
            catch (Exception ex) { return ex.Message; }
            Audit("administrator password changed");
            return null;
        });
        return dlg.ShowDialog(owner) == DialogResult.OK;
    }

    // ─────────────────────────────────────────────────────────────
    //  Set-up and sign-in
    // ─────────────────────────────────────────────────────────────
    private static bool RunSetup(IWin32Window? owner)
    {
        using var dlg = new PasswordDialog(PasswordDialog.Mode.Setup, v =>
        {
            string? rule = CheckRules(v[0]);
            if (rule != null) return rule;
            if (v[0] != v[1]) return "The two passwords are not the same.";

            try { SaveCredential(v[0]); }
            catch (Exception ex) { return ex.Message; }

            StartSession();
            Audit("administrator password created");
            return null;
        });
        return dlg.ShowDialog(owner) == DialogResult.OK;
    }

    private static string? CheckRules(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < MinPasswordLength)
            return $"The password must have at least {MinPasswordLength} characters.";
        return null;
    }

    /// <summary>null = signed in. Otherwise the text to show. Never contains the password.</summary>
    private static string? TryLogin(string password)
    {
        lock (Gate)
        {
            if (DateTime.UtcNow < _lockedUntil)
                return $"Too many wrong passwords. Try again in {Math.Ceiling((_lockedUntil - DateTime.UtcNow).TotalSeconds):0} s.";
        }

        bool ok;
        try { ok = Verify(password); }
        catch { return "The saved administrator credential could not be read. Ask the administrator to reset it."; }

        lock (Gate)
        {
            if (ok)
            {
                _failures = 0;
                _sessionUntil = DateTime.UtcNow + SessionLength;
                Audit("sign-in ok");
                return null;
            }

            _failures++;
            Audit("sign-in failed");
            if (_failures >= 5)
            {
                int steps = Math.Min(5, _failures - 4);                       // 15, 30, 60, 120, 240 seconds
                _lockedUntil = DateTime.UtcNow.AddSeconds(15 * (1 << (steps - 1)));
                return "Too many wrong passwords. Please wait before trying again.";
            }
            return "Incorrect password.";
        }
    }

    // ─────────────────────────────────────────────────────────────
    //  Hashing and storage
    // ─────────────────────────────────────────────────────────────
    private static bool Verify(string password)
    {
        string? path = FindCredentialFile();
        if (path == null) return false;

        var cred = JsonSerializer.Deserialize<Credential>(File.ReadAllText(path))
                   ?? throw new InvalidDataException("Empty credential file.");
        byte[] salt = Convert.FromBase64String(cred.Salt);
        byte[] expected = Convert.FromBase64String(cred.Hash);
        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, cred.Iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static void SaveCredential(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashSize);
        var cred = new Credential
        {
            Iterations = Iterations,
            Salt = Convert.ToBase64String(salt),
            Hash = Convert.ToBase64String(hash),
            Updated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        };
        string json = JsonSerializer.Serialize(cred, new JsonSerializerOptions { WriteIndented = true });

        Exception? last = null;
        foreach (var dir in Locations)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string target = Path.Combine(dir, FileName);
                string tmp = target + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, target, true);

                foreach (var other in Locations)               // only ONE credential file may exist
                    if (!string.Equals(other, dir, StringComparison.OrdinalIgnoreCase))
                        TryDelete(Path.Combine(other, FileName));
                return;
            }
            catch (Exception ex) { last = ex; }
        }
        throw new IOException("The administrator password could not be saved: " + last?.Message);
    }

    private static string? FindCredentialFile() =>
        Locations.Select(d => Path.Combine(d, FileName)).FirstOrDefault(File.Exists);

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    // ─────────────────────────────────────────────────────────────
    //  Audit trail (who, when, what - never a password)
    // ─────────────────────────────────────────────────────────────
    private static void Audit(string what)
    {
        foreach (var dir in Locations)
        {
            try
            {
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "admin_audit.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | {Environment.UserName} | {what}{Environment.NewLine}",
                    Encoding.UTF8);
                return;
            }
            catch { /* try the next place; auditing must never break the application */ }
        }
    }
}
