using System.IO;
using PdfSharp.Pdf;
using PdfSharp.Pdf.AcroForms;
using PdfSharp.Pdf.IO;
using UniversalPdfStudio.Models;

namespace UniversalPdfStudio.Services;

/// <summary>
/// Reads and fills existing AcroForm fields. It does not claim support for XFA forms
/// or interactive controls that PDFsharp cannot safely identify.
/// </summary>
public static class PdfFormService
{
    public static IReadOnlyList<PdfFormFieldViewModel> ReadFields(byte[] pdfBytes)
    {
        if (pdfBytes is null || pdfBytes.Length == 0)
            throw new InvalidDataException("Open a PDF before loading its form fields.");

        PdfFontHelper.EnsureInitialized();
        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var acroForm = document.Internals.Catalog.Elements.GetValue("/AcroForm", PdfSharp.Pdf.VCF.None) as PdfAcroForm;
        if (acroForm is null)
            return [];

        var result = new List<PdfFormFieldViewModel>();
        foreach (string name in acroForm.Fields.DescendantNames)
        {
            var field = acroForm.Fields[name];
            if (field is null)
                continue;
            string alternateName = field.Elements.GetString("/TU");
            string displayName = string.IsNullOrWhiteSpace(alternateName) ? name : alternateName;

            bool enabled = !field.ReadOnly;
            bool required = (field.Flags & PdfAcroFieldFlags.Required) != 0;
            switch (field)
            {
                case PdfTextField text when text.Password:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "Password field (protected)",
                        isUnsupported: true, isEnabled: false, isRequired: required));
                    break;

                case PdfTextField text:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "Text", value: text.Text,
                        isTextField: true, isEnabled: enabled, isRequired: required,
                        isMultiline: text.MultiLine, maxLength: text.MaxLength));
                    break;

                case PdfCheckBoxField checkBox:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "Checkbox", isChecked: checkBox.Checked,
                        isCheckBox: true, isEnabled: enabled, isRequired: required));
                    break;

                case PdfComboBoxField combo:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "Dropdown",
                        value: combo.Elements.GetString(PdfAcroField.Keys.V),
                        isChoiceField: true,
                        isEditableChoice: (combo.Flags & PdfAcroFieldFlags.Edit) != 0,
                        isEnabled: enabled, isRequired: required,
                        options: ReadChoiceOptions(combo)));
                    break;

                case PdfListBoxField list when (list.Flags & PdfAcroFieldFlags.MultiSelect) != 0:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "Multi-select list (read-only)",
                        isUnsupported: true, isEnabled: false, isRequired: required));
                    break;

                case PdfListBoxField list:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "List (single selection)",
                        value: list.Elements.GetString(PdfAcroField.Keys.V),
                        isChoiceField: true, isEnabled: enabled, isRequired: required,
                        options: ReadChoiceOptions(list)));
                    break;

                case PdfRadioButtonField:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "Radio group (read-only)",
                        isUnsupported: true, isEnabled: false, isRequired: required));
                    break;

                default:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "Unsupported field", isUnsupported: true, isEnabled: false, isRequired: required));
                    break;
            }
        }

        return result;
    }

    private static List<string> ReadChoiceOptions(PdfAcroField field)
    {
        var options = new List<string>();
        var optionArray = field.Elements.GetArray(PdfChoiceField.Keys.Opt);
        if (optionArray is null)
            return options;

        foreach (var item in optionArray.Elements)
        {
            if (item is PdfArray pair && pair.Elements.Count > 0)
                options.Add(pair.Elements[0].ToString() ?? string.Empty);
            else
                options.Add(item.ToString() ?? string.Empty);
        }

        return options;
    }

    /// <summary>Validates required values, text limits, and supported choice options before writing form data.</summary>
    public static IReadOnlyList<string> ValidateFields(IEnumerable<PdfFormFieldViewModel> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var errors = new List<string>();

        foreach (var field in fields.Where(item => item.IsEnabled && !item.IsUnsupported))
        {
            string label = string.IsNullOrWhiteSpace(field.DisplayName) ? field.Name : field.DisplayName;
            if (field.IsRequired &&
                (field.IsCheckBox ? !field.IsChecked : string.IsNullOrWhiteSpace(field.Value)))
            {
                errors.Add($"{label}: a value is required.");
                continue;
            }

            if (field.IsTextField && field.MaxLength > 0 && field.Value.Length > field.MaxLength)
                errors.Add($"{label}: enter no more than {field.MaxLength} characters.");

            if (field.IsChoiceField && !field.IsEditableChoice && field.Options.Count > 0 &&
                !field.Options.Contains(field.Value, StringComparer.Ordinal))
                errors.Add($"{label}: select one of the available options.");
        }

        return errors;
    }

    public static byte[] FillFields(byte[] pdfBytes, IEnumerable<PdfFormFieldViewModel> fields)
    {
        if (pdfBytes is null || pdfBytes.Length == 0)
            throw new InvalidDataException("The active PDF is empty.");
        ArgumentNullException.ThrowIfNull(fields);

        // Keep validation at the service boundary as well as in the UI so
        // non-UI callers cannot write invalid values into a PDF form.
        var fieldItems = fields.ToList();
        var validationErrors = ValidateFields(fieldItems);
        if (validationErrors.Count > 0)
            throw new InvalidOperationException(
                "PDF form validation failed: " + string.Join(" ", validationErrors));

        PdfFontHelper.EnsureInitialized();
        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var acroForm = document.Internals.Catalog.Elements.GetValue("/AcroForm", PdfSharp.Pdf.VCF.None) as PdfAcroForm
            ?? throw new InvalidOperationException("This PDF does not contain interactive AcroForm fields.");

        foreach (var item in fieldItems.Where(field => field.IsModified && field.IsEnabled && !field.IsUnsupported))
        {
            var field = acroForm.Fields[item.Name];
            if (field is null || field.ReadOnly)
                continue;

            switch (field)
            {
                case PdfTextField text:
                    text.Text = item.Value;
                    break;

                case PdfCheckBoxField checkBox:
                    checkBox.Checked = item.IsChecked;
                    break;

                case PdfComboBoxField combo:
                {
                    var options = ReadChoiceOptions(combo);
                    int selectedIndex = options.IndexOf(item.Value);
                    if (selectedIndex >= 0)
                        combo.SelectedIndex = selectedIndex;
                    else if (item.IsEditableChoice && !string.IsNullOrWhiteSpace(item.Value))
                        combo.Value = new PdfString(item.Value);
                    break;
                }

                case PdfListBoxField list:
                {
                    var options = ReadChoiceOptions(list);
                    int selectedIndex = options.IndexOf(item.Value);
                    if (selectedIndex >= 0)
                        list.SelectedIndex = selectedIndex;
                    break;
                }
            }
        }

        // Ask compatible PDF viewers to refresh widget appearances for choice fields.
        acroForm.Elements.SetBoolean(PdfAcroForm.Keys.NeedAppearances, true);

        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }
}
