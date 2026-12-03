namespace AHKManager;

public sealed class ScriptEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Version { get; set; } = "AutoHotkey v2";
    public Guid? StoreProductId { get; set; }
    public string StoreCodeSha256 { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public int IntegrityVersion { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public string DisplayVersion => UiPreferences.Get(Version == "AutoHotkey v1" ? "AhkV1" : "AhkV2");
}
