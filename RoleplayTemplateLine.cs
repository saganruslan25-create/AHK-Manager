using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AHKManager;

public sealed class RoleplayTemplateLine : INotifyPropertyChanged
{
    private string _text = string.Empty;
    private string _delayMs = "700";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value)
            {
                return;
            }

            _text = value;
            OnPropertyChanged();
        }
    }

    public string DelayMs
    {
        get => _delayMs;
        set
        {
            if (_delayMs == value)
            {
                return;
            }

            _delayMs = value;
            OnPropertyChanged();
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
