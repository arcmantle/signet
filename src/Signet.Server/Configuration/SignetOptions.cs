namespace Signet.Server.Configuration;

public sealed class SignetOptions
{
    public const string SectionName = "Signet";

    public string DataDir { get; set; } = "/data";
    public string Passphrase { get; set; } = "signet-dev-passphrase";
    public bool TrustTailscale { get; set; } = false;
    public int InitialSyncDays { get; set; } = 90;

    public string EmlDir => Path.Combine(DataDir, "eml");
    public string KeysDir => Path.Combine(DataDir, "keys");
    public string BackgroundsDir => Path.Combine(DataDir, "backgrounds");
}
