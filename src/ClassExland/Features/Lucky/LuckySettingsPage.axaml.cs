using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ClassExland.Contracts;
using ClassExland.Infra;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassIsland.Shared;
using Microsoft.Extensions.Hosting;

namespace ClassExland.Features.Lucky;

/// <summary>LuckyPicker 全部实际配置项与测试广播。仅作为统一 Class-Exland 设置页的标签内容。</summary>
[SettingsPageInfo("yibianhui.classexland.lucky", "幸运摇人", "\uE823", "\uE823")]
public partial class LuckySettingsPage : SettingsPageBase
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly LuckyConfigStore _store;
    private readonly IPluginPaths _paths;
    private string _loadedSnapshot = "";

    public LuckySettingsPage(LuckyConfigStore store, IPluginPaths paths)
    {
        _store = store;
        _paths = paths;
        InitializeComponent();
        DataContext = this;
        LoadToUi();
    }

    private void LoadToUi()
    {
        var config = LuckyConfig.Sanitize(_store.Load());
        EnabledToggle.IsChecked = config.Enabled;
        HistoryPathBox.Text = config.HistoryPath;
        PollIntervalBox.Value = config.PollIntervalSeconds;
        MaskDurationBox.Value = config.MaskDurationSeconds;
        OverlayDurationBox.Value = config.OverlayDurationSeconds;
        OverlayTemplateBox.Text = config.OverlayTemplate;
        EnableMaskToggle.IsChecked = config.EnableMask;
        MaskLeftIconBox.Text = config.MaskLeftIcon;
        MaskRightIconBox.Text = config.MaskRightIcon;
        EnableSpeechToggle.IsChecked = config.EnableSpeech;
        SkipExistingToggle.IsChecked = config.SkipExistingOnStart;
        _loadedSnapshot = JsonSerializer.Serialize(config, JsonOptions);
        RefreshHistoryStatus(config);
    }

    private LuckyConfig ReadFromUi()
    {
        var config = new LuckyConfig
        {
            Enabled = EnabledToggle.IsChecked == true,
            HistoryPath = (HistoryPathBox.Text ?? "").Trim(),
            PollIntervalSeconds = ToInt(PollIntervalBox.Value, 2),
            MaskDurationSeconds = ToInt(MaskDurationBox.Value, 5),
            OverlayDurationSeconds = ToInt(OverlayDurationBox.Value, 12),
            OverlayTemplate = OverlayTemplateBox.Text ?? "",
            EnableMask = EnableMaskToggle.IsChecked == true,
            MaskLeftIcon = MaskLeftIconBox.Text ?? "",
            MaskRightIcon = MaskRightIconBox.Text ?? "",
            EnableSpeech = EnableSpeechToggle.IsChecked == true,
            SkipExistingOnStart = SkipExistingToggle.IsChecked == true
        };
        return LuckyConfig.Sanitize(config);
    }

    private bool SaveFromUi(bool showStatus = true)
    {
        var config = ReadFromUi();
        var snapshot = JsonSerializer.Serialize(config, JsonOptions);
        if (snapshot == _loadedSnapshot) return true;
        if (!_store.Save(config))
        {
            if (showStatus) StatusText.Text = "保存失败：无法写入 lucky.json，请检查配置目录权限。";
            return false;
        }

        _loadedSnapshot = snapshot;
        RefreshHistoryStatus(config);
        if (showStatus) StatusText.Text = "LuckyPicker 设置已保存。";
        return true;
    }

    private void RefreshHistoryStatus(LuckyConfig config)
    {
        var path = config.ResolveHistoryPath();
        HistoryStatusText.Text = File.Exists(path)
            ? $"当前记录文件：{path}（存在）"
            : $"当前记录文件：{path}（尚不存在；LuckyPicker 首次抽选后会出现）";
    }

    private static int ToInt(decimal? value, int fallback)
        => value is null ? fallback : decimal.ToInt32(value.Value);

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        try { SaveFromUi(showStatus: false); }
        catch (Exception ex) { StatusText.Text = $"自动保存失败：{ex.Message}"; }
        base.OnDetachedFromVisualTree(e);
    }

    private void ButtonSave_OnClick(object? sender, RoutedEventArgs e)
    {
        try { SaveFromUi(); }
        catch (Exception ex) { StatusText.Text = $"保存失败：{ex.Message}"; }
    }

    private async void ButtonReset_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            if (!await SettingsConfirmation.ConfirmAsync(owner, "恢复 LuckyPicker 默认设置",
                    "将关闭联动并恢复默认路径、时长与模板，确定继续吗？", "恢复默认"))
                return;
            var defaults = LuckyConfig.Sanitize(new LuckyConfig());
            if (!_store.Save(defaults))
            {
                StatusText.Text = "恢复默认失败：无法写入 lucky.json。";
                return;
            }
            LoadToUi();
            StatusText.Text = "已恢复 LuckyPicker 默认设置。";
        }
        catch (Exception ex) { StatusText.Text = $"恢复默认失败：{ex.Message}"; }
    }

    private async void ButtonBrowseHistory_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog { Title = "选择 LuckyPicker history.json", AllowMultiple = false };
            var owner = TopLevel.GetTopLevel(this) as Window;
            if (owner is null)
            {
                StatusText.Text = "设置窗口尚未就绪，请稍后重试。";
                return;
            }
            var files = await dialog.ShowAsync(owner);
            if (files is { Length: > 0 }) HistoryPathBox.Text = files[0];
        }
        catch (Exception ex) { StatusText.Text = $"选择文件失败：{ex.Message}"; }
    }

    private async void ButtonTestBroadcast_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (!SaveFromUi(showStatus: false))
            {
                StatusText.Text = "请先修正并保存设置，再进行测试广播。";
                return;
            }
            var provider = IAppHost.TryGetService<IEnumerable<IHostedService>>()
                ?.OfType<LuckyBroadcastService>().FirstOrDefault();
            if (provider is null)
            {
                StatusText.Text = "广播服务尚未启动，请确认插件已启用。";
                return;
            }
            var text = (TestText.Text ?? "").Trim();
            if (text.Length == 0)
            {
                StatusText.Text = "请输入测试内容。";
                return;
            }
            StatusText.Text = await provider.AnnounceAsync(text);
        }
        catch (Exception ex) { StatusText.Text = $"测试广播失败：{ex.Message}"; }
    }

    private void ButtonOpenFolder_OnClick(object? sender, RoutedEventArgs e)
    {
        try { SettingsFileLauncher.OpenDirectory(_paths.ConfigDirectory); }
        catch (Exception ex) { StatusText.Text = $"打开配置目录失败：{ex.Message}"; }
    }

    private void ButtonOpenFile_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            _store.Load();
            SettingsFileLauncher.OpenFile(_store.ConfigPath);
        }
        catch (Exception ex) { StatusText.Text = $"打开配置文件失败：{ex.Message}"; }
    }
}
