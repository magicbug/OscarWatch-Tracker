using System.Security.Cryptography;
using System.Text;

namespace OscarWatch.Core.Models;

/// <summary>Optional authenticated Remote Link WebSocket for a phone FT4/FT8 console.</summary>
public sealed class RemoteLinkSettings
{
    public const int DefaultPort = 7374;
    public const int TokenBytes = 16;

    /// <summary>Off by default. When false, Remote Link does not listen.</summary>
    public bool Enabled { get; set; }

    public int Port { get; set; } = DefaultPort;

    /// <summary>When false, listen on 127.0.0.1 only. When true, listen on all interfaces.</summary>
    public bool AllowLanClients { get; set; }

    /// <summary>Shared secret the phone sends in its first message.</summary>
    public string Token { get; set; } = "";

    public static int NormalizePort(int port) => Math.Clamp(port, 1024, 65535);

    public static string NormalizeToken(string? token) => (token ?? "").Trim();

    public static string CreateToken()
    {
        Span<byte> bytes = stackalloc byte[TokenBytes];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static bool TokensMatch(string? expected, string? supplied)
    {
        var left = Encoding.UTF8.GetBytes(NormalizeToken(expected));
        var right = Encoding.UTF8.GetBytes(NormalizeToken(supplied));
        if (left.Length == 0 || left.Length != right.Length)
            return false;
        return CryptographicOperations.FixedTimeEquals(left, right);
    }

    public RemoteLinkSettings Clone() => new()
    {
        Enabled = Enabled,
        Port = Port,
        AllowLanClients = AllowLanClients,
        Token = Token
    };
}
