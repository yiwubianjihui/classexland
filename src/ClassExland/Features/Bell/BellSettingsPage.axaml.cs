using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared.Models.Profile;
using ClassExland.Infra;

namespace ClassExland.Features.Bell;

/// <summary>
/// 预备铃设置页：全局参数、每节课单独提前量、Harmony 开关、铃声试听、档案写入预览/确认/回滚。
/// 所有事件处理器都包 try/catch，避免插件异常导致 ClassIsland 自动禁用插件。
/// </summary>
[SettingsPageInfo("yibianhui.classexland.bell", "预备铃", "\uE823", "\uE823")]
public partial class BellSettingsPage : SettingsPageBase
{
    private readonly BellSettings _settings;
    private readonly BellProfileWriter _writer;
    private readonly BellSoundService _sound;
    private readonly BellTimelineService _timeline;
    private readonly HarmonyPatcher _patcher;
    private readonly IProfileService _profileService;
    private readonly ObservableCollection<BellSlotRow> _slotRows = new();

    public BellSettingsPage(
        BellSettings settings,
        BellProfileWriter writer,
        BellSoundService sound,
        BellTimelineService timeline,
        HarmonyPatcher patcher,
        IProfileService profileService)
    {
        _settings = settings;
        _writer = writer;
        _sound = sound;
        _timeline = timeline;
        _patcher = patcher;
        _profileService = profileService;
        InitializeComponent();
        DataContext = this;
        SlotList.ItemsSource = _slotRows;
        PopulateBuiltInSounds(SoundBuiltInCombo);
        PopulateBuiltInSounds(PreNoticeBuiltInCombo);
        LoadToUi();
        LoadSlotRows();
    }

    private void LoadToUi()
    {
        try
        {
            EnableBellCheck.IsChecked = _settings.EnableBell;
            HostOverrideCheck.IsChecked = _settings.EnableHostStateOverride;
            SuppressClassOffBannerCheck.IsChecked = _settings.SuppressClassOffBanner;
            PrepSecondsBox.Text = _settings.DefaultPrepSeconds.ToString();
            ClassEndDelayBox.Text = _settings.ClassEndDelaySeconds.ToString();
            PreNoticeLeadBox.Text = _settings.PreNoticeLeadSeconds.ToString();
            TenMinutePreNoticeCheck.IsChecked = _settings.EnablePreNoticeFor10MinuteBreaks;
            MakeupWindowBox.Text = _settings.MakeupWindowSeconds.ToString();
            OverflowCombo.SelectedIndex = (int)_settings.PreNoticeOverflow;
            EnableSoundCheck.IsChecked = _settings.EnableBellSound;
            // 内置铃声不把 "builtin:xxx" 写进路径框；切回自定义时由用户填写或选择文件。
            SoundPathBox.Text = BuiltInBellSounds.TryParse(_settings.BellSoundPath, out _) ? "" : _settings.BellSoundPath;
            SelectBuiltInSound(SoundBuiltInCombo, _settings.BellSoundPath);
            UpdateSoundCustomVisibility();
            VolumeBox.Text = _settings.BellVolume.ToString("0.##");
            RandomSoundCheck.IsChecked = _settings.RandomBellSoundEnabled;
            RandomSoundPoolBox.Text = string.Join(",", _settings.RandomBellSoundPool);
            PreNoticeSoundCheck.IsChecked = _settings.PreNoticeSoundEnabled;
            PreNoticeSoundPathBox.Text = BuiltInBellSounds.TryParse(_settings.PreNoticeSoundPath, out _) ? "" : _settings.PreNoticeSoundPath;
            SelectBuiltInSound(PreNoticeBuiltInCombo, _settings.PreNoticeSoundPath);
            UpdatePreNoticeCustomVisibility();
            PreNoticeVolumeBox.Text = _settings.PreNoticeVolume.ToString("0.##");
            BreakRulesBox.Text = string.Join(",", _settings.BreakPrepRules
                .OrderBy(r => r.BreakMinutes)
                .Select(r => $"{r.BreakMinutes}={r.PrepSeconds}"));
            LunchBreakBox.Text = _settings.LunchBreakMinutes.ToString();
            LongBreakToleranceBox.Text = _settings.LongBreakToleranceMinutes.ToString();
            NoPrepNamesBox.Text = string.Join(",", _settings.NoPrepBreakNames);
            NoPrepWindowsBox.Text = string.Join(",", _settings.NoPrepBreakWindows);
            ClassPrepareCheck.IsChecked = _settings.EnableClassPrepare;
            ClassPrepareLeadBox.Text = _settings.ClassPrepareLeadSeconds.ToString();
            UpdatePatchStatus();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"载入设置失败：{ex.Message}";
        }
    }

    private void UpdatePatchStatus()
    {
        var status = HarmonyPatcher.IsPatched
            ? "已启用（宿主 T−N 即进入 OnClass）"
            : HarmonyPatcher.LastPatchFailed
                ? "失败，已自动降级为虚拟状态"
                : "未启用";
        PatchStatusText.Text = $"宿主状态覆盖：{status}";
        var bannerStatus = ClassOffBannerSuppressor.IsPatched
            ? "已启用（去掉下课横幅，保留课间休息遮罩）"
            : ClassOffBannerSuppressor.LastPatchFailed
                ? "失败，已跳过（仍会显示横幅）"
                : "未启用";
        BannerSuppressStatusText.Text = $"下课横幅抑制：{bannerStatus}";
    }

    /// <summary>
    /// 从当前档案读取全部上课段，重建表格。未勾选「单独设置」的行显示全局默认值，
    /// 勾选的行显示档案或 bell.json 里的实际覆盖值。
    /// </summary>
    private void LoadSlotRows()
    {
        _slotRows.Clear();
        try
        {
            var slots = BellSlotCatalog.Enumerate(_profileService?.Profile, _settings);
            foreach (var slot in slots)
            {
                // 始终显示「按当前模式计算的实际提前量」：
                // ByBreak 下 10 分钟课间为 120、15 分钟为 180，无预备铃为 -1。
                var row = new BellSlotRow(
                    slot.SlotKey,
                    slot.LayoutName,
                    slot.IndexInLayout,
                    $"{slot.Start:hh\\:mm}-{slot.End:hh\\:mm}",
                    slot.EffectivePrep)
                {
                    UseOverride = slot.Overridden
                };
                _slotRows.Add(row);
            }

            if (_slotRows.Count == 0)
                StatusText.Text = "当前时间表里没有上课段（TimeType=0），请先在 ClassIsland 课表中添加课程。";
            else
                StatusText.Text = $"已读取 {_slotRows.Count} 节课；表格显示按课间时长计算的实际值（10 分钟→120、15 分钟→180；-1 表示无预备铃）。需要固定值时勾选「单独设置」再填写秒数，最后点「应用每节课设置」。";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"读取课表失败：{ex.Message}";
        }
    }

    private void ButtonReloadSlots_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            _settings.Reload();
            LoadToUi();
            LoadSlotRows();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"刷新失败：{ex.Message}";
        }
    }

    private void ButtonApplySlots_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            // TextBox 默认按 PropertyChanged 回写，不依赖 DataGrid 的提交语义。
            if (_slotRows.Count == 0)
            {
                StatusText.Text = "没有可应用的上课段。";
                return;
            }

            var preps = new Dictionary<string, int?>();
            var labels = new Dictionary<string, string?>();
            var removeKeys = new List<string>();
            foreach (var row in _slotRows)
            {
                if (!row.UseOverride)
                {
                    preps[row.SlotKey] = null;
                    removeKeys.Add(row.SlotKey);
                    continue;
                }

                var value = row.TryParsePrep();
                if (value is null)
                {
                    StatusText.Text = $"「{row.Display}」的提前量必须是 0–600 的整数。";
                    return;
                }

                preps[row.SlotKey] = value;
                labels[row.SlotKey] = row.Display;
            }

            _settings.ApplyPreps(preps, labels);
            var ok = _writer.ApplySlotPreps(removeKeys);
            _timeline.InvalidateSchedule();
            LoadSlotRows();

            var overridden = preps.Count(p => p.Value is not null);
            StatusText.Text = ok
                ? $"已应用 {preps.Count} 节课的设置（{overridden} 节单独覆盖，其余回到默认 {_settings.DefaultPrepSeconds} 秒）。"
                : "已保存到 bell.json，但写入档案失败，请查看日志。";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"应用失败：{ex.Message}";
        }
    }

    private void SaveFromUi()
    {
        // 一次性赋值 + 单次落盘：以前每个属性都写一遍磁盘，UI 线程上连写十几遍，
        // 点保存会明显卡一下，中途还可能被远程同步读到写了一半的配置。
        var batch = _settings.BeginBatch();
        try
        {
            _settings.EnableBell = EnableBellCheck.IsChecked == true;
            _settings.EnableHostStateOverride = HostOverrideCheck.IsChecked == true;
            _settings.SuppressClassOffBanner = SuppressClassOffBannerCheck.IsChecked == true;
            _settings.DefaultPrepSeconds = Math.Clamp(ParseInt(PrepSecondsBox.Text, 120), 0, 3600);
            _settings.ClassEndDelaySeconds = Math.Clamp(ParseInt(ClassEndDelayBox.Text, 120), 0, 300);
            _settings.PreNoticeLeadSeconds = Math.Clamp(ParseInt(PreNoticeLeadBox.Text, 60), 0, 600);
            _settings.EnablePreNoticeFor10MinuteBreaks = TenMinutePreNoticeCheck.IsChecked == true;
            _settings.MakeupWindowSeconds = Math.Clamp(ParseInt(MakeupWindowBox.Text, 1800), 0, 86400);
            _settings.PreNoticeOverflow = (PreNoticeOverflowPolicy)Math.Clamp(OverflowCombo.SelectedIndex, 0, 2);
            _settings.EnableBellSound = EnableSoundCheck.IsChecked == true;
            _settings.BellSoundPath = ResolveSoundPath(SoundBuiltInCombo, SoundPathBox.Text);
            _settings.BellVolume = Math.Clamp(ParseFloat(VolumeBox.Text, 0.8f), 0f, 1f);
            _settings.RandomBellSoundEnabled = RandomSoundCheck.IsChecked == true;
            _settings.RandomBellSoundPool = SplitList(RandomSoundPoolBox.Text);
            _settings.PreNoticeSoundEnabled = PreNoticeSoundCheck.IsChecked == true;
            _settings.PreNoticeSoundPath = ResolveSoundPath(PreNoticeBuiltInCombo, PreNoticeSoundPathBox.Text);
            _settings.PreNoticeVolume = Math.Clamp(ParseFloat(PreNoticeVolumeBox.Text, 0.8f), 0f, 1f);
            _settings.SetBreakPrepRules(ParseBreakRules(BreakRulesBox.Text));
            _settings.LunchBreakMinutes = Math.Clamp(ParseInt(LunchBreakBox.Text, 60), 1, 600);
            _settings.LongBreakToleranceMinutes = Math.Clamp(ParseInt(LongBreakToleranceBox.Text, 5), 0, 120);
            _settings.NoPrepBreakNames = SplitList(NoPrepNamesBox.Text);
            _settings.NoPrepBreakWindows = SplitList(NoPrepWindowsBox.Text);
            _settings.EnableClassPrepare = ClassPrepareCheck.IsChecked == true;
            _settings.ClassPrepareLeadSeconds = Math.Clamp(ParseInt(ClassPrepareLeadBox.Text, 60), 0, 600);
        }
        finally
        {
            // 先落盘再重建时间轴：Dispose 里只写一次文件，且必须在 InvalidateSchedule 之前完成，
            // 否则重载可能读到上一版配置。异常也要退出作用域，不然批量计数会一直挂着。
            batch.Dispose();
        }

        // 配置变更后立即重算时间轴，并按新开关应用/撤销 Harmony patch。
        _timeline.InvalidateSchedule();
        _patcher.Refresh();
        UpdatePatchStatus();
    }

    private static void PopulateBuiltInSounds(ComboBox combo)
    {
        foreach (var sound in BuiltInBellSounds.All)
        {
            combo.Items.Add(new ComboBoxItem
            {
                Content = sound.Name,
                Tag = BuiltInBellSounds.GetPath(sound.Name)
            });
        }
    }

    private static void SelectBuiltInSound(ComboBox combo, string path)
    {
        combo.SelectedIndex = 0;
        for (var i = 1; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag as string, path, StringComparison.Ordinal))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
    }

    private static string ResolveSoundPath(ComboBox combo, string? customPath)
    {
        if (combo.SelectedItem is ComboBoxItem item &&
            !string.IsNullOrEmpty(item.Tag as string))
        {
            return item.Tag!.ToString()!;
        }

        return customPath?.Trim() ?? "";
    }

    private static bool IsCustomSoundSelected(ComboBox combo) =>
        combo.SelectedItem is not ComboBoxItem item || string.IsNullOrEmpty(item.Tag as string);

    /// <summary>只有「自定义（使用下方路径）」项才显示路径框、选择文件与试听按钮。</summary>
    private void UpdateSoundCustomVisibility()
    {
        var visible = IsCustomSoundSelected(SoundBuiltInCombo);
        SoundCustomPanel.IsVisible = visible;
        SoundPathBox.IsVisible = visible;
        ButtonPickSound.IsVisible = visible;
        ButtonTestSound.IsVisible = visible;
    }

    private void UpdatePreNoticeCustomVisibility()
    {
        var visible = IsCustomSoundSelected(PreNoticeBuiltInCombo);
        PreNoticeCustomPanel.IsVisible = visible;
        PreNoticeSoundPathBox.IsVisible = visible;
        ButtonPickPreNotice.IsVisible = visible;
        ButtonTestPreNotice.IsVisible = visible;
    }

    private void SoundBuiltInCombo_OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        UpdateSoundCustomVisibility();

    private void PreNoticeBuiltInCombo_OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        UpdatePreNoticeCustomVisibility();

    private async void ButtonPickSound_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog { Title = "选择铃声文件", AllowMultiple = false };
            var files = await dialog.ShowAsync(TopLevel.GetTopLevel(this) as Window);
            if (files is { Length: > 0 }) SoundPathBox.Text = files[0];
        }
        catch (Exception ex)
        {
            StatusText.Text = $"选择铃声文件失败：{ex.Message}";
        }
    }

    private async void ButtonPickPreNotice_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog { Title = "选择预备铃前提示音文件", AllowMultiple = false };
            var files = await dialog.ShowAsync(TopLevel.GetTopLevel(this) as Window);
            if (files is { Length: > 0 }) PreNoticeSoundPathBox.Text = files[0];
        }
        catch (Exception ex)
        {
            StatusText.Text = $"选择提示音文件失败：{ex.Message}";
        }
    }

    private static int ParseInt(string? text, int fallback) =>
        int.TryParse(text?.Trim(), out var value) ? value : fallback;

    private static float ParseFloat(string? text, float fallback) =>
        float.TryParse(text?.Trim(), out var value) ? value : fallback;

    private void ButtonSave_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            SaveFromUi();
            StatusText.Text = "设置已保存。";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"保存失败：{ex.Message}";
        }
    }

    private void ButtonTestPreNotice_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            SaveFromUi();
            _sound.PlayPreNotice();
            var resolved = _sound.ResolvePreNoticePath();
            StatusText.Text = string.IsNullOrEmpty(resolved)
                ? "提示音未启用或路径为空，未播放。"
                : $"已尝试试听：{resolved}（若未出声，请检查文件与宿主音频设备）。";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"试听提示音失败：{ex.Message}";
        }
    }

    private void ButtonTestSound_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            SaveFromUi();
            _sound.PlayTest();
            StatusText.Text = "已尝试试听；若未出声，请检查铃声路径与宿主音频设备。";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"试听失败：{ex.Message}";
        }
    }

    private void ButtonSaveAdvanced_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            SaveFromUi();
            _timeline.InvalidateSchedule();
            LoadSlotRows();
            StatusText.Text = "高级规则已保存，时间轴已重算。";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"保存高级规则失败：{ex.Message}";
        }
    }

    /// <summary>解析「分钟=秒」规则表；非法项跳过，空表回退默认。</summary>
    private static IReadOnlyList<BellBreakPrepRule> ParseBreakRules(string? text)
    {
        var list = new List<BellBreakPrepRule>();
        foreach (var part in (text ?? "").Split(new[] { ',', '，', ';', '；' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split(new[] { '=', ':', '：' }, StringSplitOptions.RemoveEmptyEntries);
            if (pair.Length != 2) continue;
            if (!int.TryParse(pair[0].Trim(), out var minutes)) continue;
            if (!int.TryParse(pair[1].Trim(), out var seconds)) continue;
            if (minutes is < 1 or > 180 || seconds is < 0 or > 600) continue;
            list.Add(new BellBreakPrepRule { BreakMinutes = minutes, PrepSeconds = seconds });
        }
        return list.Count > 0 ? list : BellBreakPrepRule.Defaults.ToList();
    }

    private static IReadOnlyList<string> SplitList(string? text)
        => (text ?? "").Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(v => v.Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private void ButtonPreview_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var preview = _writer.BuildPreview();
            PreviewList.ItemsSource = preview;
            StatusText.Text = preview.Count == 0
                ? "没有可配置的上课段。"
                : $"预览 {preview.Count} 条变更；确认后才会写入档案。";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"生成预览失败：{ex.Message}";
        }
    }

    private async void ButtonApply_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            if (!await SettingsConfirmation.ConfirmAsync(owner, "写入档案",
                    "即将把预览中的预备铃设置写入当前课表档案，并关闭重复的宿主提醒。确定继续吗？", "确认写入"))
                return;
            StatusText.Text = _writer.Apply()
                ? "已写入档案，可随时点「回滚」恢复。"
                : "写入失败，请查看日志。";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"写入失败：{ex.Message}";
        }
    }

    private async void ButtonRollback_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            if (!await SettingsConfirmation.ConfirmAsync(owner, "回滚档案写入",
                    "将恢复上一次「确认写入」前的档案状态。此操作不会撤销之后的手动修改，确定继续吗？", "确认回滚"))
                return;
            StatusText.Text = _writer.Rollback()
                ? "已回滚到写入前的状态。"
                : "当前没有可回滚的写入。";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"回滚失败：{ex.Message}";
        }
    }
}
