namespace ClassExland.Updater;

public sealed class UpdaterRequest
{
    public string PluginDirectory { get; set; } = "";
    public string StagingDirectory { get; set; } = "";
    public string BackupDirectory { get; set; } = "";
    public string StatePath { get; set; } = "";
    public string Version { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public int HostProcessId { get; set; }
    public string HostExecutable { get; set; } = "";
    public bool HostUsesDotnet { get; set; }
    public List<string> HostArguments { get; set; } = new();
    public string HostWorkingDirectory { get; set; } = "";
    public DateTimeOffset? SwitchDeadline { get; set; }
}
