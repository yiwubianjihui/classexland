using CommunityToolkit.Mvvm.ComponentModel;

namespace ClassExland.Features.Layout.Controls;

public sealed class RemoteStatusComponentSettings : ObservableRecipient
{
    private bool _showIcon = true;
    private int _refreshSeconds = 5;

    /// <summary>关闭后只显示短文字。</summary>
    public bool ShowIcon
    {
        get => _showIcon;
        set
        {
            if (value == _showIcon) return;
            _showIcon = value;
            OnPropertyChanged();
        }
    }

    /// <summary>状态读取间隔；主计时器仍每秒触发，但真正读状态限制在 5~10 秒一次。</summary>
    public int RefreshSeconds
    {
        get => _refreshSeconds;
        set
        {
            var clamped = Math.Clamp(value, 5, 10);
            if (clamped == _refreshSeconds) return;
            _refreshSeconds = clamped;
            OnPropertyChanged();
        }
    }
}
