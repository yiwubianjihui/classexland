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
