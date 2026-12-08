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
    public bool IsEditableChoice { get; }
    public bool IsRequired { get; }
    public bool IsUnsupported { get; }
    public bool IsEnabled { get; }
    public bool IsMultiline { get; }
    public int MaxLength { get; }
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
        bool isEditableChoice = false,
        bool isRequired = false,
        bool isUnsupported = false,
        bool isEnabled = true,
        bool isMultiline = false,
        int maxLength = 0,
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
        IsEditableChoice = isEditableChoice;
        IsRequired = isRequired;
        IsUnsupported = isUnsupported;
        IsEnabled = isEnabled;
        IsMultiline = isMultiline;
        MaxLength = Math.Max(0, maxLength);

        foreach (string option in options ?? [])
            Options.Add(option);
    }

    public void AcceptChanges() => IsModified = false;
}
