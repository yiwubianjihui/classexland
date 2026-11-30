using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ClassExland.Contracts;
using ClassExland.Infra;
using ClassIsland.Core.Abstractions.Controls;

namespace ClassExland.Features.Remote;

/// <summary>轻量远程设置页：脱敏状态、同步/上传、版本管理及 remote.json 文件入口。</summary>
public partial class RemoteSettingsPage : SettingsPageBase
{
    private readonly IRemoteSyncService _sync;
    private readonly RemoteConfigStore _configStore;
    private readonly IPluginPaths _paths;
    private RemoteVersionPage? _versionPage;
    private bool _busy;

    public RemoteSettingsPage(
        IRemoteSyncService sync,
        RemoteConfigStore configStore,
        IPluginPaths paths)
    {
        _sync = sync;
        _configStore = configStore;
        _paths = paths;
        InitializeComponent();
        DataContext = this;
        PluginVersionText.Text = $"ClassExland 插件版本：{typeof(RemoteSettingsPage).Assembly.GetName().Version}";
        ConfigPathText.Text = $"配置文件：{GetConfigPath()}";
        RefreshStatus();
    }

    public ObservableCollection<RemoteVersionRow> Versions { get; } = new();

    private string GetConfigPath() => _paths.Get(ConfigFiles.Remote);

    private void RefreshStatus()
    {
        var status = _sync.Status;
        var cfg = _configStore.Load();
        StatusText.Text = RemoteSettingsRedaction.Sanitize(status.StatusText, cfg);
        VersionText.Text = $"本机配置版本：{Display(status.ConfigurationVersion)}；服务器版本：{Display(status.ServerVersion)}"
                           + (status.UpdateAvailable ? "；有可用更新" : "")
                           + (status.LocalDirty ? "；本机有未上传改动" : "");
        SyncTimeText.Text = $"上次成功同步：{FormatTime(status.LastSuccessfulSyncAt)}；最近检查：{FormatTime(status.LastRunAt)}";
        UploadTimeText.Text = $"上次成功上传：{FormatTime(status.LastSuccessfulUploadAt)}";
        OptionsText.Text = $"自动上传：{(status.AutoUpload ? "开" : "关")}；插件快照：{(status.SnapshotSyncEnabled ? "开" : "关")}；"
                            + $"核心配置同步：{(status.CoreSyncEnabled ? "开" : "关")}；远程指令：{(status.CommandQueueEnabled ? "开" : "关")}；"
                            + $"轮询：{status.PollIntervalSeconds} 秒；失败指令：{status.FailedCommandCount}";
        var message = string.Join("；", new[] { status.LastMessage, status.LastConflict }
            .Where(text => !string.IsNullOrWhiteSpace(text)));
        MessageText.Text = RemoteSettingsRedaction.Sanitize(message, cfg);
        MessageText.IsVisible = !string.IsNullOrWhiteSpace(MessageText.Text);
    }

    private void SetBusy(bool value)
    {
        _busy = value;
        RefreshButton.IsEnabled = !value;
        PollButton.IsEnabled = !value;
        SyncButton.IsEnabled = !value;
        UploadButton.IsEnabled = !value;
        LoadVersionsButton.IsEnabled = !value;
        DiffButton.IsEnabled = !value;
        RollbackButton.IsEnabled = !value;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        SetBusy(true);
        try { await action(); }
        catch (Exception ex)
        {
            VersionStatusText.Text = "操作失败：" + RemoteSettingsRedaction.Sanitize(ex.Message, _configStore.Load());
        }
        finally
        {
            RefreshStatus();
            SetBusy(false);
        }
    }

    private void ButtonRefresh_OnClick(object? sender, RoutedEventArgs e) => RefreshStatus();

    private async void ButtonPoll_OnClick(object? sender, RoutedEventArgs e)
    {
        await RunAsync(async () =>
        {
            VersionStatusText.Text = RemoteSettingsRedaction.Sanitize(await _sync.PollOnceAsync(), _configStore.Load());
        });
    }

    private async void ButtonSync_OnClick(object? sender, RoutedEventArgs e)
    {
        await RunAsync(async () =>
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            if (!await SettingsConfirmation.ConfirmAsync(owner, "立即同步",
                    "将下载、校验并应用服务器配置，可能覆盖本机配置。确定继续吗？", "确认同步"))
                return;
            VersionStatusText.Text = RemoteSettingsRedaction.Sanitize(await _sync.SyncNowAsync(), _configStore.Load());
        });
    }

    private async void ButtonUpload_OnClick(object? sender, RoutedEventArgs e)
    {
        await RunAsync(async () =>
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            if (!await SettingsConfirmation.ConfirmAsync(owner, "上传本机配置",
                    "将把本机配置上传到服务器，是否包含核心配置由 remote.json 的开关决定。确定继续吗？", "确认上传"))
                return;
            VersionStatusText.Text = RemoteSettingsRedaction.Sanitize(await _sync.UploadNowAsync(), _configStore.Load());
        });
    }

    private async void ButtonLoadVersions_OnClick(object? sender, RoutedEventArgs e)
    {
        await RunAsync(LoadVersionsAsync);
    }

    private async Task LoadVersionsAsync()
    {
        var page = await _sync.GetVersionsAsync(0, 50);
        _versionPage = page;
        if (!page.Ok)
        {
            VersionStatusText.Text = RemoteSettingsRedaction.Sanitize(page.Message, _configStore.Load());
            return;
        }

        Versions.Clear();
        foreach (var entry in page.Items ?? Array.Empty<RemoteVersionEntry>())
        {
            if (entry is null) continue;
            var row = RemoteVersionRow.Create(entry, _configStore.Load());
            Versions.Add(row);
        }
        FromVersionCombo.SelectedItem = Versions.Skip(1).FirstOrDefault() ?? Versions.FirstOrDefault();
        ToVersionCombo.SelectedItem = Versions.FirstOrDefault();
        VersionSummaryText.Text = $"服务端版本 {page.Total} 个，本页显示 {Versions.Count} 个；待审上传 {page.Pending?.Count ?? 0} 个。";
        VersionStatusText.Text = page.Total == 0 ? "服务器暂无历史版本。" : "版本历史已刷新。";
    }

    private async void ButtonDiff_OnClick(object? sender, RoutedEventArgs e)
    {
        if (FromVersionCombo.SelectedItem is not RemoteVersionRow from ||
            ToVersionCombo.SelectedItem is not RemoteVersionRow to)
        {
            VersionStatusText.Text = "请先选择起始版本和目标版本。";
            return;
        }
        await RunAsync(async () =>
        {
            var diff = await _sync.GetVersionDiffAsync(from.Entry.Id, to.Entry.Id);
            if (!diff.Ok)
            {
                DiffText.Text = "";
                VersionStatusText.Text = RemoteSettingsRedaction.Sanitize(diff.Message, _configStore.Load());
                return;
            }
            var text = string.Join("\n\n", (diff.Changes ?? new Dictionary<string, string>())
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => $"===== {pair.Key} =====\n{pair.Value}"));
            DiffText.Text = RemoteSettingsRedaction.Sanitize(text, _configStore.Load());
            VersionStatusText.Text = $"已比较 {from.Display} → {to.Display}。";
        });
    }

    private async void ButtonRollback_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ToVersionCombo.SelectedItem is not RemoteVersionRow target)
        {
            VersionStatusText.Text = "请先选择要回滚到的目标版本。";
            return;
        }
        if (_versionPage is null || string.IsNullOrWhiteSpace(_versionPage.Head))
        {
            VersionStatusText.Text = "缺少服务端当前版本信息，请先刷新版本历史。";
            return;
        }
        await RunAsync(async () =>
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            if (!await SettingsConfirmation.ConfirmAsync(owner, "发布回滚版本",
                    $"将回滚到版本 {target.Display}。服务端会生成一个新版本，历史不会删除，本机需再次同步。确定继续吗？", "确认回滚"))
                return;
            var cfg = _configStore.Load();
            var result = await _sync.RollbackVersionAsync(new RemoteRollbackRequest
            {
                Device = cfg.DeviceName,
                TargetVersion = target.Entry.Id,
                ExpectedHead = _versionPage.Head,
                Confirm = true
            });
            VersionStatusText.Text = RemoteSettingsRedaction.Sanitize(result.Message, cfg);
            if (result.Ok) await LoadVersionsAsync().ConfigureAwait(true);
        });
    }

    private void ButtonOpenFolder_OnClick(object? sender, RoutedEventArgs e)
    {
        try { SettingsFileLauncher.OpenDirectory(_paths.ConfigDirectory); }
        catch (Exception ex) { VersionStatusText.Text = "打开配置目录失败：" + RemoteSettingsRedaction.Sanitize(ex.Message); }
    }

    private void ButtonOpenFile_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            _configStore.Load();
            SettingsFileLauncher.OpenFile(GetConfigPath());
        }
        catch (Exception ex) { VersionStatusText.Text = "打开配置文件失败：" + RemoteSettingsRedaction.Sanitize(ex.Message); }
    }

    private void ButtonOpenBackups_OnClick(object? sender, RoutedEventArgs e)
    {
        try { SettingsFileLauncher.OpenDirectory(_paths.BackupDirectory); }
        catch (Exception ex) { VersionStatusText.Text = "打开备份目录失败：" + RemoteSettingsRedaction.Sanitize(ex.Message); }
    }

    private void ButtonOpenAudit_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (!File.Exists(_paths.AuditLogPath))
            {
                VersionStatusText.Text = "尚无审计日志。";
                return;
            }
            SettingsFileLauncher.OpenFile(_paths.AuditLogPath);
        }
        catch (Exception ex) { VersionStatusText.Text = "打开审计日志失败：" + RemoteSettingsRedaction.Sanitize(ex.Message); }
    }

    private static string Display(string? value)
        => string.IsNullOrWhiteSpace(value) ? "尚无" : RemoteSettingsRedaction.Sanitize(value);

    private static string FormatTime(DateTimeOffset? value)
        => value?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture) ?? "尚无";

    public sealed record RemoteVersionRow(RemoteVersionEntry Entry, string Display, string Detail)
    {
        public static RemoteVersionRow Create(RemoteVersionEntry entry, RemoteConfig config)
        {
            var id = entry.Id ?? "";
            var shortId = RemoteSettingsRedaction.Sanitize(id.Length <= 12 ? id : id[..12], config);
            var version = RemoteSettingsRedaction.Sanitize(entry.Version, config);
            var created = entry.CreatedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture) ?? "时间未知";
            var message = RemoteSettingsRedaction.Sanitize(entry.Message, config);
            var author = RemoteSettingsRedaction.Sanitize(entry.Author, config);
            var display = $"{shortId}  {version}  {created}" + (entry.IsHead ? "  [当前]" : "");
            var detail = string.Join("；", new[] { message, string.IsNullOrWhiteSpace(author) ? "" : "作者：" + author,
                $"变更 {entry.ChangedFiles?.Count ?? 0} 个文件" }.Where(text => !string.IsNullOrWhiteSpace(text)));
            return new RemoteVersionRow(entry, display, detail);
        }
    }
}
