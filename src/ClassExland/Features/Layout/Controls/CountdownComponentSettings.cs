using CommunityToolkit.Mvvm.ComponentModel;

namespace ClassExland.Features.Layout.Controls;

public sealed class CountdownComponentSettings : ObservableRecipient
{
    private string _title = "剩余";
    private bool _showAfterSchool = true;
    private bool _showLabel = true;
    private bool _largeMode;
    private double _largeFontSize = 64;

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

    /// <summary>是否显示「课间/本课节」标签；紧凑倒计时关闭只留标题与数字。</summary>
    public bool ShowLabel
    {
        get => _showLabel;
        set
        {
            if (value == _showLabel) return;
            _showLabel = value;
            OnPropertyChanged();
        }
    }

    /// <summary>大号紧凑模式（晚间食最后 5 分钟的右上角倒计时）。</summary>
    public bool LargeMode
    {
        get => _largeMode;
        set
        {
            if (value == _largeMode) return;
            _largeMode = value;
            OnPropertyChanged();
        }
    }

    /// <summary>大号模式下的倒计时数字字号（24-160）。</summary>
    public double LargeFontSize
    {
        get => _largeFontSize;
        set
        {
            var v = Math.Clamp(value, 24, 160);
            if (Math.Abs(v - _largeFontSize) < 0.01) return;
            _largeFontSize = v;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 已停用（保留字段以兼容旧配置，不做删除）：1.0.0.40 起倒计时组件按真实课段全时段显示，
    /// <c>CountdownComponentPolicy.ShouldShow</c> 恒为 true，渲染分支里没有任何「放学后」特判再读这个值。
    /// </summary>
    public bool ShowAfterSchool
    {
        get => _showAfterSchool;
        set
        {
            if (value == _showAfterSchool) return;
            _showAfterSchool = value;
            OnPropertyChanged();
        }
    }
}
