using CommunityToolkit.Mvvm.ComponentModel;

namespace ClassExland.Features.Layout.Controls;

public sealed class CountdownComponentSettings : ObservableRecipient
{
    private string _title = "剩余";
    private bool _showAfterSchool = true;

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
