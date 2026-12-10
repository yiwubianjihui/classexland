using ClassExland.Features.Duty.Models;

namespace ClassExland.Features.Duty.Reminders;

/// <summary>值日提醒标题与正文的公共文本规则。</summary>
public static class DutyReminderText
{
    public static string ResolveTitle(DutySettings settings)
        => string.IsNullOrWhiteSpace(settings.ReminderTitle) ? "值日提醒" : settings.ReminderTitle.Trim();

    public static string BuildBody(DutySettings settings, string dutyText)
    {
        var items = string.IsNullOrWhiteSpace(dutyText) ? "暂无安排" : dutyText;
        var template = string.IsNullOrWhiteSpace(settings.ReminderTemplate) ? "{items}" : settings.ReminderTemplate;
        return template.Contains("{items}", StringComparison.Ordinal)
            ? template.Replace("{items}", items)
            : items;
    }
}
