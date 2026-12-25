using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using ClassIsland.Shared.Enums;

namespace ClassExland.Features.Duty.Models;

/// <summary>
/// 值日表全局配置（ConfigFiles.Duty）。
/// </summary>
public sealed class DutySettings : ObservableRecipient
{
    private ObservableCollection<DutyPlan> _plans = new();
    private RotationSettings _rotation = new();
    private int _activePlanIndex;
    private bool _enabled = true;

    // 显示与提醒
    private int _classEndDelaySeconds = 120;
    private int _maskDurationSeconds = 5;
    private int _overlayDurationSeconds = 15;
    private bool _enableClassEndReminder = true;
    private bool _enableTtsSpeech;
    private bool _enableReminderSound;
    private string _reminderSoundPath = "builtin:冰冰冰";
    private double _reminderSoundVolume = 0.8;
    private string _reminderTitle = "值日提醒";
    private string _reminderTemplate = "{items}";
    private bool _showSlotBadge = true;

    // 创意功能
    private bool _enableHolidaySkip;
    private ObservableCollection<HolidayRange> _holidays = new();
    private string _luckyPickerNamesFile = "";
    private ObservableCollection<string> _checks = new();
    private ObservableCollection<string> _deferReminderWindows = new();

    [JsonIgnore]
    public string? ConfigPath { get; set; }

    [JsonPropertyName("enabled")]
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (value == _enabled) return;
            _enabled = value;
            OnPropertyChanged();
        }
    }

    [JsonPropertyName("plans")]
    public ObservableCollection<DutyPlan> Plans
    {
        get => _plans;
        set
        {
            if (Equals(value, _plans)) return;
            _plans = value ?? new ObservableCollection<DutyPlan>();
            OnPropertyChanged();
        }
    }

    /// <summary>批次轮换（跨多个 DutyPlan）。</summary>
    [JsonPropertyName("rotation")]
    public RotationSettings Rotation
    {
        get => _rotation;
        set
        {
            if (Equals(value, _rotation)) return;
            _rotation = value ?? new RotationSettings();
            OnPropertyChanged();
        }
    }

    /// <summary>CLI 契约：duty.json 根级 activePlanIndex，由 `cex duty.rotate` 直接写入。</summary>
    [JsonPropertyName("activePlanIndex")]
    public int ActivePlanIndex
    {
        get => _activePlanIndex;
        set
        {
            if (value == _activePlanIndex) return;
            _activePlanIndex = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 兼容旧配置字段。下课延迟现由 BellModule 统一控制（BellSettings.ClassEndDelaySeconds），
    /// 值日提醒直接使用 BellMoment.ClassEnd.At，不再叠加本字段。保留仅为读取旧配置不报错。
    /// </summary>
    public int ClassEndDelaySeconds
    {
        get => _classEndDelaySeconds;
        set
        {
            if (value == _classEndDelaySeconds) return;
            _classEndDelaySeconds = Math.Clamp(value, 0, 300);
            OnPropertyChanged();
        }
    }

    public int MaskDurationSeconds
    {
        get => _maskDurationSeconds;
        set
        {
            if (value == _maskDurationSeconds) return;
            _maskDurationSeconds = Math.Clamp(value, 1, 60);
            OnPropertyChanged();
        }
    }

    public int OverlayDurationSeconds
    {
        get => _overlayDurationSeconds;
        set
        {
            if (value == _overlayDurationSeconds) return;
            _overlayDurationSeconds = Math.Clamp(value, 1, 120);
            OnPropertyChanged();
        }
    }

    public bool EnableClassEndReminder
    {
        get => _enableClassEndReminder;
        set
        {
            if (value == _enableClassEndReminder) return;
            _enableClassEndReminder = value;
            OnPropertyChanged();
        }
    }

    /// <summary>人名朗读：通过宿主语音通道（NotificationContent.IsSpeechEnabled），默认关。</summary>
    public bool EnableTtsSpeech
    {
        get => _enableTtsSpeech;
        set
        {
            if (value == _enableTtsSpeech) return;
            _enableTtsSpeech = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 值日提醒音效：弹出值日提醒时用与预备铃相同的音效库播一段提示音。默认关。
    /// </summary>
    public bool EnableReminderSound
    {
        get => _enableReminderSound;
        set
        {
            if (value == _enableReminderSound) return;
            _enableReminderSound = value;
            OnPropertyChanged();
        }
    }

    /// <summary>值日提醒音效路径：<c>builtin:名称</c>（内置铃声库）、相对配置目录路径或绝对路径。</summary>
    public string ReminderSoundPath
    {
        get => _reminderSoundPath;
        set
        {
            var text = value ?? "";
            if (text == _reminderSoundPath) return;
            _reminderSoundPath = text;
            OnPropertyChanged();
        }
    }

    /// <summary>值日提醒音效音量（0-1）。</summary>
    public double ReminderSoundVolume
    {
        get => _reminderSoundVolume;
        set
        {
            var v = Math.Clamp(value, 0d, 1d);
            if (Math.Abs(v - _reminderSoundVolume) < 0.0001) return;
            _reminderSoundVolume = v;
            OnPropertyChanged();
        }
    }

    public string ReminderTitle
    {
        get => _reminderTitle;
        set
        {
            if (value == _reminderTitle) return;
            _reminderTitle = value;
            OnPropertyChanged();
        }
    }

    /// <summary>{items} 会替换为项目与名单文本。</summary>
    public string ReminderTemplate
    {
        get => _reminderTemplate;
        set
        {
            if (value == _reminderTemplate) return;
            _reminderTemplate = value;
            OnPropertyChanged();
        }
    }

    public bool ShowSlotBadge
    {
        get => _showSlotBadge;
        set
        {
            if (value == _showSlotBadge) return;
            _showSlotBadge = value;
            OnPropertyChanged();
        }
    }

    public bool EnableHolidaySkip
    {
        get => _enableHolidaySkip;
        set
        {
            if (value == _enableHolidaySkip) return;
            _enableHolidaySkip = value;
            OnPropertyChanged();
        }
    }

    public ObservableCollection<HolidayRange> Holidays
    {
        get => _holidays;
        set
        {
            if (Equals(value, _holidays)) return;
            _holidays = value ?? new ObservableCollection<HolidayRange>();
            OnPropertyChanged();
        }
    }

    /// <summary>本地随机抽签名单文件路径；仅读取本地文件，绝不上传。</summary>
    public string LuckyPickerNamesFile
    {
        get => _luckyPickerNamesFile;
        set
        {
            if (value == _luckyPickerNamesFile) return;
            _luckyPickerNamesFile = value;
            OnPropertyChanged();
        }
    }

    /// <summary>值日完成勾选记录：yyyy-MM-dd|项目|姓名。</summary>
    public ObservableCollection<string> Checks
    {
        get => _checks;
        set
        {
            if (Equals(value, _checks)) return;
            _checks = value ?? new ObservableCollection<string>();
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 值日提醒延后窗口（HH:mm-HH:mm）：下课事件落在窗口内时不在当下弹窗，
    /// 等到窗口结束即时再弹（如眼保健操 15:10-15:15 期间不弹，15:15 眼操结束后弹）。
    /// </summary>
    public ObservableCollection<string> DeferReminderWindows
    {
        get => _deferReminderWindows;
        set
        {
            if (Equals(value, _deferReminderWindows)) return;
            _deferReminderWindows = value ?? new ObservableCollection<string>();
            OnPropertyChanged();
        }
    }
}

/// <summary>值日功能的总开关策略，供设置页、组件和提醒统一使用。</summary>
public static class DutyFeaturePolicy
{
    public static bool IsSettingsPageVisible(DutySettings settings) => settings.Enabled;

    public static bool IsComponentVisible(
        DutySettings duty,
        DutyComponentSettings component,
        TimeState state,
        bool isManagementMode)
    {
        if (!duty.Enabled) return false;
        if (isManagementMode) return true;
        if (component.ShowOnlyOnBreak && state == TimeState.OnClass) return false;
        if (state == TimeState.AfterSchool && !component.ShowOnAfterSchool) return false;
        return true;
    }

    /// <summary>没有值日人员时整块隐藏；编辑模式保留占位以便调整布局。</summary>
    public static bool ShouldRenderComponent(bool hasContent, bool isManagementMode)
        => hasContent || isManagementMode;

    public static bool CanShowDutyReminder(DutySettings settings) => settings.Enabled;

    public static bool CanShowClassEndReminder(DutySettings settings)
        => settings.Enabled && settings.EnableClassEndReminder;
}

/// <summary>本地节假日区间，仅用于离线跳过判断。</summary>
public sealed class HolidayRange : ObservableRecipient
{
    private DateTime _start;
    private DateTime _end;
    private string _name = "假期";

    public DateTime Start
    {
        get => _start;
        set
        {
            if (value == _start) return;
            _start = value;
            OnPropertyChanged();
        }
    }

    public DateTime End
    {
        get => _end;
        set
        {
            if (value == _end) return;
            _end = value;
            OnPropertyChanged();
        }
    }

    public string Name
    {
        get => _name;
        set
        {
            if (value == _name) return;
            _name = value;
            OnPropertyChanged();
        }
    }
}

/// <summary>主界面组件设置。</summary>
public sealed class DutyComponentSettings : ObservableRecipient
{
    private string _title = "今日值日";
    private bool _showOnlyOnBreak = true;
    private bool _showOnAfterSchool;
    private int _maxItems = 3;

    public string Title
    {
        get => _title;
        set
        {
            if (value == _title) return;
            _title = value;
            OnPropertyChanged();
        }
    }

    public bool ShowOnlyOnBreak
    {
        get => _showOnlyOnBreak;
        set
        {
            if (value == _showOnlyOnBreak) return;
            _showOnlyOnBreak = value;
            OnPropertyChanged();
        }
    }

    public bool ShowOnAfterSchool
    {
        get => _showOnAfterSchool;
        set
        {
            if (value == _showOnAfterSchool) return;
            _showOnAfterSchool = value;
            OnPropertyChanged();
        }
    }

    /// <summary>单行最多显示的项目数，其余省略。</summary>
    public int MaxItems
    {
        get => _maxItems;
        set
        {
            if (value == _maxItems) return;
            _maxItems = Math.Clamp(value, 1, 10);
            OnPropertyChanged();
        }
    }
}
