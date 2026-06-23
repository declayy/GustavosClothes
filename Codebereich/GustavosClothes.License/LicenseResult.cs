namespace GustavosClothes.License;

public enum LicenseTier
{
    None,
    Basic,
    Pro
}

public class LicenseResult
{
    public bool IsValid { get; init; }
    public LicenseTier Tier { get; init; }
    public string? Username { get; init; }
    public DateTime? ExpiresAt { get; init; }
    public string? ErrorMessage { get; init; }

    /// <summary>Signed offline token returned by the server — persist it for offline validation.</summary>
    public string? Token { get; init; }

    /// <summary>True when this result came from offline token verification (server unreachable).</summary>
    public bool IsOffline { get; init; }

    public static LicenseResult Failure(string reason)
        => new() { IsValid = false, ErrorMessage = reason };

    public static LicenseResult Success(LicenseTier tier, string username, DateTime? expiresAt, string? token = null, bool isOffline = false)
        => new() { IsValid = true, Tier = tier, Username = username, ExpiresAt = expiresAt, Token = token, IsOffline = isOffline };
}
