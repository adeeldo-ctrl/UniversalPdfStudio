using System.IO;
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
        var acroForm = document.AcroForm;
        if (acroForm is null)
            return [];

        var result = new List<PdfFormFieldViewModel>();
        foreach (string name in acroForm.Fields.DescendantNames)
        {
            var field = acroForm.Fields[name];
            if (field is null)
                continue;
            string displayName = string.IsNullOrWhiteSpace(field.AlternateName)
                ? name
                : field.AlternateName;

            bool enabled = !field.ReadOnly;
            switch (field)
            {
                case PdfTextField text:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "Text", value: text.Text,
                        isTextField: true, isEnabled: enabled,
                        isMultiline: text.MultiLine, maxLength: text.MaxLength));
                    break;

                case PdfCheckBoxField checkBox:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "Checkbox", isChecked: checkBox.Checked,
                        isCheckBox: true, isEnabled: enabled));
                    break;

                case PdfComboBoxField combo:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "Dropdown", value: combo.Value,
                        isChoiceField: true, isEnabled: enabled, options: combo.Options));
                    break;

                case PdfListBoxField list:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "List", value: list.Value?.FirstOrDefault(),
                        isChoiceField: true, isEnabled: enabled, options: list.Options));
                    break;

                case PdfRadioButtonField radio:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "Radio group", value: radio.Value,
                        isChoiceField: true, isEnabled: enabled, options: radio.Options));
                    break;

                default:
                    result.Add(new PdfFormFieldViewModel(
                        name, displayName, "Unsupported field", isUnsupported: true, isEnabled: false));
                    break;
            }
        }

        return result;
    }

    public static byte[] FillFields(byte[] pdfBytes, IEnumerable<PdfFormFieldViewModel> fields)
    {
        if (pdfBytes is null || pdfBytes.Length == 0)
            throw new InvalidDataException("The active PDF is empty.");

        PdfFontHelper.EnsureInitialized();
        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var acroForm = document.AcroForm
            ?? throw new InvalidOperationException("This PDF does not contain interactive AcroForm fields.");

        foreach (var item in fields.Where(field => field.IsModified && field.IsEnabled && !field.IsUnsupported))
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
                    if (combo.Options.Contains(item.Value))
                        combo.Value = item.Value;
                    else if (string.IsNullOrEmpty(item.Value))
                        combo.Value = string.Empty;
                    break;

                case PdfListBoxField list:
                    list.Value = string.IsNullOrEmpty(item.Value)
                        ? Array.Empty<string>()
                        : new[] { item.Value };
                    break;

                case PdfRadioButtonField radio:
                    if (radio.Options.Contains(item.Value))
                        radio.Value = item.Value;
                    break;
            }
        }

        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }
}
