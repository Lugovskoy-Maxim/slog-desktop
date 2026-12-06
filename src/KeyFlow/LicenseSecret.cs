namespace KeyFlow;

/// <summary>
/// REPLACE BEFORE SHIP. This development secret only lets Slog check license keys offline.
/// It is not a payment credential. Before selling licenses, replace the value and issue new keys
/// from a secret that is not stored in this repository.
/// </summary>
internal static class LicenseSecret
{
    internal const string DevelopmentHmac = "slog-dev-hmac-replace-before-ship-v1";
}
