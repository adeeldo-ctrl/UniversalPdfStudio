using System.Collections.ObjectModel;
using UniversalPdfStudio.Infrastructure;

namespace UniversalPdfStudio.Models;

public sealed class PdfFormFieldViewModel : ObservableObject
{
    private string _value;
    private bool _isChecked;
    private bool _isModified;

    public string Name { get; }
    public string DisplayName { get; }
    public string FieldType { get; }
    public bool IsTextField { get; }
    public bool IsCheckBox { get; }
    public bool IsChoiceField { get; }
    public bool IsUnsupported { get; }
    public bool IsEnabled { get; }
    public ObservableCollection<string> Options { get; } = [];

    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value ?? string.Empty))
                IsModified = true;
        }
    }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
                IsModified = true;
        }
    }

    public bool IsModified
    {
        get => _isModified;
        private set => SetProperty(ref _isModified, value);
    }

    public PdfFormFieldViewModel(
        string name,
        string displayName,
        string fieldType,
        string? value = null,
        bool isChecked = false,
        bool isTextField = false,
        bool isCheckBox = false,
        bool isChoiceField = false,
        bool isUnsupported = false,
        bool isEnabled = true,
        IEnumerable<string>? options = null)
    {
        Name = name;
        DisplayName = displayName;
        FieldType = fieldType;
        _value = value ?? string.Empty;
        _isChecked = isChecked;
        IsTextField = isTextField;
        IsCheckBox = isCheckBox;
        IsChoiceField = isChoiceField;
        IsUnsupported = isUnsupported;
        IsEnabled = isEnabled;

        foreach (string option in options ?? [])
            Options.Add(option);
    }

    public void AcceptChanges() => IsModified = false;
}
