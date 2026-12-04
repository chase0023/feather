namespace Feather.Core.Android;

public sealed record DeviceInfo(
    string Serial,
    int Sdk,
    string Release,
    string Model,
    IReadOnlyList<string> Abis,
    bool IsEmulator)
{
    public string DisplayName => $"{Model} · Android {Release} (API {Sdk})";
}
