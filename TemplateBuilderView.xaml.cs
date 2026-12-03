using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AHKManager;

public partial class TemplateBuilderView : UserControl
{
    private readonly ObservableCollection<RoleplayTemplateLine> _lines = [];
    private readonly ObservableCollection<RoleplayTemplateScenario> _scenarios = [];
    private RoleplayTemplateScenario? _selectedScenario;

    public event Action<string, string>? ScriptCreated;

    public TemplateBuilderView()
    {
        InitializeComponent();
        ScenarioSelectorBox.ItemsSource = _scenarios;
        ScenarioSelectorBox.DisplayMemberPath = nameof(RoleplayTemplateScenario.Name);
        ApplyRoleplayPreset();
        RebuildPreview();
    }

    private void TemplatePresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }

        if (TemplatePresetBox.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        ApplyRoleplayPreset();
        RebuildPreview();
    }

    private void ApplyRoleplayPreset()
    {
        ApplyBlankPreset();
        _selectedScenario!.Lines.Add(new RoleplayTemplateLine
        {
            Text = UiPreferences.Get("TemplateExampleLineExit"),
            DelayMs = "700"
        });
        _selectedScenario.Lines.Add(new RoleplayTemplateLine
        {
            Text = UiPreferences.Get("TemplateExampleLineEngine"),
            DelayMs = "900"
        });
        _selectedScenario.Lines.Add(new RoleplayTemplateLine
        {
            Text = UiPreferences.Get("TemplateExampleLineRoad"),
            DelayMs = "700"
        });
        TemplateNameBox.Text = UiPreferences.Get("TemplateRoleplayName");
    }

    private void ApplyBlankPreset()
    {
        _scenarios.Clear();
        AddScenario(UiPreferences.Get("TemplateScenarioDefault"), "Numpad0");
        SelectScenario(_scenarios.First());
        TemplateNameBox.Text = UiPreferences.Get("TemplateRoleplayName");
        ChatKeyBox.Text = "Enter";
        SendKeyBox.Text = "Enter";
        StartKeyBox.Text = "F1";
        MenuKeyBox.Text = "F2";
    }

    public void RefreshLocalizedState()
    {
        if (IsDefaultRoleplayName(TemplateNameBox.Text))
        {
            TemplateNameBox.Text = UiPreferences.Get("TemplateRoleplayName");
        }

        foreach (var scenario in _scenarios)
        {
            if (IsDefaultScenarioName(scenario.Name))
            {
                scenario.Name = UiPreferences.Get("TemplateScenarioDefault");
            }

            for (var index = 0; index < scenario.Lines.Count; index++)
            {
                var line = scenario.Lines[index];
                if (IsDefaultExampleLine(index, line.Text))
                {
                    line.Text = UiPreferences.Get(index switch
                    {
                        0 => "TemplateExampleLineExit",
                        1 => "TemplateExampleLineEngine",
                        _ => "TemplateExampleLineRoad"
                    });
                }
            }
        }

        RebuildPreview();
    }

    private static bool IsDefaultRoleplayName(string value) =>
        value is "RP Roleplay" or "RP roleplay" or "RP-отыгровка" or "RP-відігравання";

    private static bool IsDefaultScenarioName(string value) =>
        value is "Новый сценарий" or "Новий сценарій" or "New scenario";

    private static bool IsDefaultExampleLine(int index, string value) =>
        index switch
        {
            0 => value is "/me выходит из машины" or "/me gets out of the car" or "/me виходить з автомобіля",
            1 => value is "/do Двигатель заглушён" or "/do The engine is turned off" or "/do Двигун заглушено",
            2 => value is "/me осматривает дорогу" or "/me looks at the road" or "/me оглядає дорогу",
            _ => false
        };

    private void AddTemplateLineButton_Click(object sender, RoutedEventArgs e)
    {
        (_selectedScenario?.Lines ?? _lines).Add(new RoleplayTemplateLine());
        RebuildPreview();
    }

    private void RemoveTemplateLineButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is RoleplayTemplateLine line)
        {
            (_selectedScenario?.Lines ?? _lines).Remove(line);
            RebuildPreview();
        }
    }

    private void ScenarioSelectorBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SelectScenario(ScenarioSelectorBox.SelectedItem as RoleplayTemplateScenario);
    }

    private void ScenarioNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_selectedScenario is null || _selectedScenario.Name == ScenarioNameBox.Text)
        {
            return;
        }

        _selectedScenario.Name = ScenarioNameBox.Text;
        RebuildPreview();
    }

    private void ScenarioHotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_selectedScenario is null)
        {
            return;
        }

        e.Handled = true;
        var keyName = GetAhkKeyName(e.Key == Key.System ? e.SystemKey : e.Key);
        if (keyName is null)
        {
            TemplateStatusText.Text = UiPreferences.Get("TemplateUnsupportedKey");
            return;
        }

        _selectedScenario.Hotkey = keyName;
        ScenarioHotkeyBox.Text = keyName;
        RebuildPreview();
    }

    private void AddScenarioButton_Click(object sender, RoutedEventArgs e)
    {
        var number = _scenarios.Count;
        var scenario = AddScenario(
            string.Format(CultureInfo.CurrentCulture, UiPreferences.Get("TemplateScenarioNumber"), number + 1),
            $"Numpad{Math.Min(number, 9)}");
        SelectScenario(scenario);
        RebuildPreview();
    }

    private void RemoveScenarioButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedScenario is null)
        {
            return;
        }

        var index = _scenarios.IndexOf(_selectedScenario);
        _scenarios.Remove(_selectedScenario);
        if (_scenarios.Count == 0)
        {
            AddScenario(UiPreferences.Get("TemplateScenarioDefault"), "Numpad0");
        }

        SelectScenario(_scenarios[Math.Clamp(index, 0, _scenarios.Count - 1)]);
        RebuildPreview();
    }

    private RoleplayTemplateScenario AddScenario(
        string name,
        string hotkey,
        IEnumerable<RoleplayTemplateLine>? lines = null)
    {
        var scenario = new RoleplayTemplateScenario
        {
            Name = name,
            Hotkey = hotkey
        };
        if (lines is not null)
        {
            foreach (var line in lines)
            {
                line.PropertyChanged += (_, _) => RebuildPreview();
                scenario.Lines.Add(line);
            }
        }

        scenario.Lines.CollectionChanged += (_, _) => RebuildPreview();
        scenario.PropertyChanged += (_, _) => RebuildPreview();
        _scenarios.Add(scenario);
        return scenario;
    }

    private void SelectScenario(RoleplayTemplateScenario? scenario)
    {
        if (scenario is null)
        {
            _selectedScenario = null;
            ScenarioNameBox.Text = string.Empty;
            TemplateLinesList.ItemsSource = null;
            ScenarioHotkeyBox.Text = string.Empty;
            return;
        }

        _selectedScenario = scenario;
        ScenarioSelectorBox.SelectedItem = scenario;
        ScenarioNameBox.Text = scenario.Name;
        ScenarioHotkeyBox.Text = scenario.Hotkey;
        TemplateLinesList.ItemsSource = scenario.Lines;
        TemplateLinesList.Items.Refresh();
    }

    private void TemplateInput_TextChanged(object sender, TextChangedEventArgs e) => RebuildPreview();

    private void KeyBindingBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox textBox)
        {
            return;
        }

        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var keyName = GetAhkKeyName(key);
        if (keyName is null)
        {
            TemplateStatusText.Text = UiPreferences.Get("TemplateUnsupportedKey");
            return;
        }

        if (ReferenceEquals(textBox, StartKeyBox) || ReferenceEquals(textBox, MenuKeyBox))
        {
            var modifiers = Keyboard.Modifiers;
            var prefix = string.Concat(
                modifiers.HasFlag(ModifierKeys.Control) ? "^" : string.Empty,
                modifiers.HasFlag(ModifierKeys.Alt) ? "!" : string.Empty,
                modifiers.HasFlag(ModifierKeys.Shift) ? "+" : string.Empty,
                modifiers.HasFlag(ModifierKeys.Windows) ? "#" : string.Empty);
            keyName = prefix + keyName;
        }

        textBox.Text = keyName;
        TemplateStatusText.Text = string.Empty;
        RebuildPreview();
    }

    private void CreateTemplateScriptButton_Click(object sender, RoutedEventArgs e)
    {
        var name = TemplateNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            TemplateStatusText.Text = UiPreferences.Get("TemplateNameRequired");
            TemplateNameBox.Focus();
            return;
        }

        if (!IsValidHotkey(StartKeyBox.Text) || !IsValidHotkey(MenuKeyBox.Text))
        {
            TemplateStatusText.Text = UiPreferences.Get("TemplateInvalidHotkey");
            return;
        }

        if (string.Equals(StartKeyBox.Text, MenuKeyBox.Text, StringComparison.OrdinalIgnoreCase))
        {
            TemplateStatusText.Text = UiPreferences.Get("TemplateDuplicateHotkey");
            return;
        }

        if (!IsValidKeyName(ChatKeyBox.Text) || !IsValidKeyName(SendKeyBox.Text))
        {
            TemplateStatusText.Text = UiPreferences.Get("TemplateInvalidKey");
            return;
        }

        if (_scenarios.Any(scenario => !IsValidHotkey(scenario.Hotkey))
            || _scenarios.Select(scenario => scenario.Hotkey)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count() != _scenarios.Count)
        {
            TemplateStatusText.Text = UiPreferences.Get("TemplateInvalidScenarioHotkey");
            return;
        }

        if (_scenarios.Count == 0
            || _scenarios.All(scenario => scenario.Lines.Count == 0
                || scenario.Lines.All(line => string.IsNullOrWhiteSpace(line.Text))))
        {
            TemplateStatusText.Text = UiPreferences.Get("TemplateLineRequired");
            return;
        }

        ScriptCreated?.Invoke(name, GenerateCode());
    }

    private void RebuildPreview()
    {
        if (TemplateCodePreviewBox is not null)
        {
            TemplateCodePreviewBox.Text = GenerateCode();
        }
    }

    private string GenerateCode()
    {
        var builder = new StringBuilder();
        builder.AppendLine("#Requires AutoHotkey v2.0");
        builder.AppendLine("#SingleInstance Force");
        builder.AppendLine("#MaxThreadsPerHotkey 1");
        builder.AppendLine();
        builder.AppendLine("global Busy := false");
        builder.AppendLine("global Stop := false");
        builder.AppendLine("global Seq := []");
        builder.AppendLine("global Idx := 1");
        builder.AppendLine();
        builder.AppendLine("Wait(ms) {");
        builder.AppendLine("    t := 0");
        builder.AppendLine("    while (t < ms && !Stop) {");
        builder.AppendLine("        Sleep(25)");
        builder.AppendLine("        t += 25");
        builder.AppendLine("    }");
        builder.AppendLine("}");
        builder.AppendLine();
        builder.AppendLine("Say(text, delayMs) {");
        var chatKey = EscapeAhkString(ChatKeyBox?.Text.Trim() ?? "T");
        var sendKey = EscapeAhkString(SendKeyBox?.Text.Trim() ?? "Enter");
        builder.Append("    Send(\"{").Append(chatKey).AppendLine(" down}\")");
        builder.AppendLine("    Sleep(60)");
        builder.Append("    Send(\"{").Append(chatKey).AppendLine(" up}\")");
        builder.AppendLine("    Sleep(450)");
        builder.Append("    SendText(text)");
        builder.AppendLine();
        builder.AppendLine("    Sleep(250)");
        builder.Append("    Send(\"{").Append(sendKey).AppendLine(" down}\")");
        builder.AppendLine("    Sleep(60)");
        builder.Append("    Send(\"{").Append(sendKey).AppendLine(" up}\")");
        builder.AppendLine("    Wait(delayMs)");
        builder.AppendLine("}");
        builder.AppendLine();
        builder.AppendLine("StartSeq(lines, key) {");
        builder.AppendLine("    if (Busy)");
        builder.AppendLine("        return");
        builder.AppendLine("    Busy := true");
        builder.AppendLine("    Stop := false");
        builder.AppendLine("    KeyWait(key)");
        builder.AppendLine("    Seq := lines");
        builder.AppendLine("    Idx := 1");
        builder.AppendLine("    Play()");
        builder.AppendLine("}");
        builder.AppendLine();
        builder.AppendLine("Play() {");
        builder.AppendLine("    while (Idx <= Seq.Length && !Stop) {");
        builder.AppendLine("        Say(Seq[Idx], SeqDelays[Idx])");
        builder.AppendLine("        Idx++");
        builder.AppendLine("    }");
        builder.AppendLine("    Busy := false");
        builder.AppendLine("}");
        builder.AppendLine();
        builder.AppendLine("global SeqDelays := []");
        builder.AppendLine();
        foreach (var scenario in _scenarios)
        {
            var lines = scenario.Lines
                .Where(line => !string.IsNullOrWhiteSpace(line.Text))
                .ToArray();
            if (lines.Length == 0)
            {
                continue;
            }

            builder.Append(scenario.Hotkey).AppendLine(":: {");
            builder.Append("    global Seq, Idx, SeqDelays");
            builder.AppendLine();
            builder.AppendLine("    Seq := [");
            for (var index = 0; index < lines.Length; index++)
            {
                builder.Append("        \"")
                    .Append(EscapeAhkString(lines[index].Text.Trim()))
                    .Append('"');
                builder.Append(index == lines.Length - 1 ? "\n" : ",\n");
            }
            builder.AppendLine("    ]");
            builder.AppendLine("    SeqDelays := [");
            for (var index = 0; index < lines.Length; index++)
            {
                var delay = int.TryParse(lines[index].DelayMs, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDelay)
                    ? Math.Clamp(parsedDelay, 0, 10000)
                    : 1500;
                builder.Append("        ").Append(delay.ToString(CultureInfo.InvariantCulture));
                builder.Append(index == lines.Length - 1 ? "\n" : ",\n");
            }
            builder.AppendLine("    ]");
            builder.Append("    StartSeq(Seq, \"").Append(EscapeAhkString(scenario.Hotkey)).AppendLine("\")");
            builder.AppendLine("}");
            builder.AppendLine();
        }

        builder.Append(StartKeyBox.Text.Trim()).AppendLine(":: {");
        builder.AppendLine("    global Busy, Stop");
        builder.AppendLine("    if (!Busy)");
        builder.AppendLine("        ToolTip(\"Нічого не запущено\")");
        builder.AppendLine("    else");
        builder.AppendLine("        Stop := true");
        builder.AppendLine("}");
        builder.AppendLine();
        builder.Append(MenuKeyBox.Text.Trim()).AppendLine(":: {");
        builder.AppendLine("    global Busy, Stop, Seq, Idx");
        builder.AppendLine("    if (Busy)");
        builder.AppendLine("        return");
        builder.AppendLine("    if (Idx > Seq.Length)");
        builder.AppendLine("        return");
        builder.AppendLine("    Busy := true");
        builder.AppendLine("    Stop := false");
        builder.AppendLine("    Play()");
        builder.AppendLine("}");
        builder.AppendLine();
        builder.AppendLine("NumpadDot:: {");
        builder.AppendLine("    static helpGui := unset");
        builder.AppendLine("    if (IsSet(helpGui)) {");
        builder.AppendLine("        helpGui.Destroy()");
        builder.AppendLine("        helpGui := unset");
        builder.AppendLine("        return");
        builder.AppendLine("    }");
        builder.AppendLine("    helpGui := Gui(\"+AlwaysOnTop -Caption +ToolWindow\")");
        builder.AppendLine("    helpGui.BackColor := \"Black\"");
        builder.AppendLine("    helpGui.SetFont(\"s9 cWhite bold\")");
        foreach (var scenario in _scenarios)
        {
            builder.Append("    helpGui.AddText(\"xm\", \"")
                .Append(EscapeAhkString($"{scenario.Hotkey} - {scenario.Name}"))
                .AppendLine("\")");
        }
        builder.Append("    helpGui.AddText(\"xm\", \"")
            .Append(EscapeAhkString($"{StartKeyBox.Text.Trim()} - зупинити | {MenuKeyBox.Text.Trim()} - продовжити"))
            .AppendLine("\")");
        builder.AppendLine("    MonitorGetWorkArea(1, &left, &top, &right, &bottom)");
        builder.AppendLine("    helpGui.Show(\"x\" (right - 290) \" y\" (bottom - 260) \" NoActivate\")");
        builder.AppendLine("}");
        return builder.ToString();
    }

    private static string EscapeAhkString(string value) =>
        value.Replace("`", "``", StringComparison.Ordinal)
            .Replace("\"", "`\"", StringComparison.Ordinal)
            .Replace("\r", "`r", StringComparison.Ordinal)
            .Replace("\n", "`n", StringComparison.Ordinal);

    private static bool IsValidKeyName(string value) =>
        Regex.IsMatch(value, @"^[A-Za-z0-9]+$", RegexOptions.CultureInvariant)
        && value.Length <= 16;

    private static bool IsValidHotkey(string value) =>
        Regex.IsMatch(
            value,
            @"^[\^!+#]*(?:[A-Za-z0-9]+|F(?:[1-9]|1[0-9]|2[0-4])|Numpad(?:[0-9]|Add|Sub|Mult|Div|Enter|Dot))$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)
        && value.Length <= 24;

    private static string? GetAhkKeyName(Key key)
    {
        var keyValue = (int)key;
        if (keyValue >= (int)Key.A && keyValue <= (int)Key.Z)
        {
            return key.ToString();
        }

        if (keyValue >= (int)Key.D0 && keyValue <= (int)Key.D9)
        {
            return (keyValue - (int)Key.D0).ToString(CultureInfo.InvariantCulture);
        }

        if (keyValue >= (int)Key.F1 && keyValue <= (int)Key.F24)
        {
            return key.ToString();
        }

        return key switch
        {
            Key.Enter => "Enter",
            Key.Space => "Space",
            Key.Tab => "Tab",
            Key.Escape => "Escape",
            Key.Back => "Backspace",
            Key.Delete => "Delete",
            Key.Insert => "Insert",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PgUp",
            Key.PageDown => "PgDn",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            Key.NumPad0 => "Numpad0",
            Key.NumPad1 => "Numpad1",
            Key.NumPad2 => "Numpad2",
            Key.NumPad3 => "Numpad3",
            Key.NumPad4 => "Numpad4",
            Key.NumPad5 => "Numpad5",
            Key.NumPad6 => "Numpad6",
            Key.NumPad7 => "Numpad7",
            Key.NumPad8 => "Numpad8",
            Key.NumPad9 => "Numpad9",
            Key.Add => "NumpadAdd",
            Key.Subtract => "NumpadSub",
            Key.Multiply => "NumpadMult",
            Key.Divide => "NumpadDiv",
            _ => null
        };
    }
}
