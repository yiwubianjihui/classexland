using Avalonia.Controls;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassExland.Features.Bell;
using ClassExland.Features.Duty.Views.SettingsPages;
using ClassExland.Features.Layout;
using ClassExland.Features.Lucky;
using ClassExland.Features.Remote;

namespace ClassExland.Views.SettingsPages;

/// <summary>
/// Class-Exland 唯一设置入口。SDK 2.x 只有内置分类，没有插件自定义分组，
/// 因此用一个扩展设置页承载五个模块标签，避免在导航栏散落多个入口。
/// </summary>
[SettingsPageInfo("yibianhui.classexland.settings", "Class-Exland", "\uE823", "\uE823")]
public partial class ClassExlandSettingsPage : SettingsPageBase
{
    public ClassExlandSettingsPage(
        BellSettingsPage bellPage,
        DutySettingsPage dutyPage,
        LayoutSettingsPage layoutPage,
        LuckySettingsPage luckyPage,
        RemoteSettingsPage remotePage)
    {
        InitializeComponent();
        DataContext = this;
        BellPage = bellPage;
        DutyPage = dutyPage;
        LayoutPage = layoutPage;
        LuckyPage = luckyPage;
        RemotePage = remotePage;
    }

    public BellSettingsPage BellPage { get; }
    public DutySettingsPage DutyPage { get; }
    public LayoutSettingsPage LayoutPage { get; }
    public LuckySettingsPage LuckyPage { get; }
    public RemoteSettingsPage RemotePage { get; }
}
