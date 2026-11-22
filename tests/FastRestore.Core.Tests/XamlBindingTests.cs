using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace FastRestore.Core.Tests;

/// <summary>
/// A binding that is TwoWay by default on a read-only property throws InvalidOperationException on the UI thread,
/// which is SSMS's: it kills SSMS. Every binding of these properties must therefore state its Mode.
/// </summary>
public class XamlBindingTests
{
    /// <summary>Properties WPF binds TwoWay by default (element or attribute name, attribute).</summary>
    private static readonly (string Element, string Attribute)[] TwoWayByDefault =
    {
        ("*", "Text"),                 // TextBox.Text, Run.Text, ComboBox.Text
        ("*", "IsChecked"),
        ("*", "SelectedItem"),
        ("*", "SelectedValue"),
        ("*", "SelectedIndex"),
        ("*", "SelectedDate"),
        ("*", "DisplayDate"),
        ("*", "Value"),
        ("*", "IsExpanded"),
        ("*", "IsOpen"),
        ("*", "IsSelected"),
        ("DataGridCheckBoxColumn", "Binding"),
        ("DataGridTextColumn", "Binding"),
        ("DataGridComboBoxColumn", "SelectedItemBinding"),
    };

    private static readonly string[] SafeOneWayElements = { "TextBlock" };

    public static IEnumerable<object[]> XamlFiles()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "FastRestore.slnx"))) directory = Path.GetDirectoryName(directory);
        Assert.NotNull(directory);
        return Directory.GetFiles(Path.Combine(directory!, "src"), "*.xaml", SearchOption.AllDirectories).Select(f => new object[] { f });
    }

    [Theory]
    [MemberData(nameof(XamlFiles))]
    public void TwoWay_by_default_bindings_state_their_mode(string file)
    {
        var problems = new List<string>();
        foreach (XElement element in XDocument.Load(file, LoadOptions.SetLineInfo).Descendants())
        {
            string name = element.Name.LocalName;
            if (SafeOneWayElements.Contains(name)) continue;
            foreach (XAttribute attribute in element.Attributes())
            {
                string value = attribute.Value.Trim();
                if (!value.StartsWith("{Binding", StringComparison.Ordinal) || value.Contains("Mode=")) continue;

                // A Setter binds the property it names, not "Value".
                string target = name == "Setter" && attribute.Name.LocalName == "Value"
                    ? (element.Attribute("Property")?.Value ?? string.Empty).Split('.').Last()
                    : attribute.Name.LocalName;
                bool risky = TwoWayByDefault.Any(r => (r.Element == "*" || r.Element == name) && r.Attribute == target);
                if (risky) problems.Add($"line {((System.Xml.IXmlLineInfo)element).LineNumber}: <{name} {attribute.Name.LocalName}=\"{value}\">");
            }
        }

        Assert.True(problems.Count == 0, $"{Path.GetFileName(file)}: bindings without Mode=OneWay/TwoWay:\n" + string.Join("\n", problems));
    }
}
