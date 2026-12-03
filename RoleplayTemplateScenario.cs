using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AHKManager;

public sealed class RoleplayTemplateScenario : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _hotkey = "Numpad0";

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<RoleplayTemplateLine> Lines { get; } = [];

    public string Name
    {
        get => _name;
        set
        {
            if (_name != value)
            {
                _name = value;
                OnPropertyChanged();
            }
        }
    }

    public string Hotkey
    {
        get => _hotkey;
        set
        {
            if (_hotkey != value)
            {
                _hotkey = value;
                OnPropertyChanged();
            }
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
