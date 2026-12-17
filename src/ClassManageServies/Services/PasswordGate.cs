using System.Security.Cryptography;
using System.Text;

namespace ClassManageServies.Services;

/// <summary>
/// 临时口令：开启自习监控时设置，停止时必须输入正确口令。
/// 使用带盐的 SHA-256 派生，口令不落明文。
/// </summary>
public static class PasswordGate
{
    public static string Hash(string password, out string salt)
    {
        salt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        return HashWithSalt(password, salt);
    }

    public static string HashWithSalt(string password, string salt)
    {
        var pbkdf2 = Rfc2898DeriveBytes.Pbkdf2(
            password,
            Encoding.UTF8.GetBytes(salt),
            100_000,
            HashAlgorithmName.SHA256,
            32);
        return Convert.ToBase64String(pbkdf2);
    }

    public static bool Verify(string password, string salt, string expectedHash)
    {
        try
        {
            var actual = HashWithSalt(password, salt);
            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(actual),
                Encoding.UTF8.GetBytes(expectedHash));
        }
        catch
        {
            return false;
        }
    }
}
