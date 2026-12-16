using Rwml.Win.Launcher.Localization;
using System.Windows;
using System.Windows.Controls;
using Rwml.Win.Launcher.Services;
using Wpf.Ui.Controls;
using WpfTextBlock = System.Windows.Controls.TextBlock;

namespace Rwml.Win.Launcher.Dialogs;

/// <summary>
/// Lets the user pin one archive per extension ID when several versions are installed. RWML
/// refuses to start without a resolution, so the launcher must settle this before handing over.
/// </summary>
public partial class VersionDialog : FluentWindow
{
    private readonly IReadOnlyList<VersionGroup> _groups;
    private readonly Dictionary<string, List<RadioButton>> _buttons = new(StringComparer.Ordinal);

    public VersionDialog(IReadOnlyList<VersionGroup> groups, Window? owner)
    {
        InitializeComponent();
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentUICulture.IetfLanguageTag);
        _groups = groups;

        if (owner is not null)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            if (owner is FluentWindow fluentOwner)
                WindowBackdropType = fluentOwner.WindowBackdropType;
        }

        Build();
    }

    public IReadOnlyList<string> SelectedArchives { get; private set; } = Array.Empty<string>();

    private void Build()
    {
        foreach (var group in _groups)
        {
            var card = new Border
            {
                Style = (Style)FindResource("ListCard"),
            };
            var panel = new StackPanel();
            var heading = new WpfTextBlock { Text = group.Name };
            heading.SetResourceReference(FrameworkElement.StyleProperty, "BodyStrong");
            panel.Children.Add(heading);
            var identifier = new WpfTextBlock
            {
                Text = group.Id,
                Margin = new Thickness(0, 4, 0, 8),
            };
            identifier.SetResourceReference(FrameworkElement.StyleProperty, "Muted");
            panel.Children.Add(identifier);

            var radios = new List<RadioButton>();
            foreach (var choice in group.Choices)
            {
                var radio = new RadioButton
                {
                    Content = choice.Display,
                    Tag = choice,
                    GroupName = "version-" + group.Id,
                    Margin = new Thickness(0, 0, 0, 4),
                    IsChecked = choice.Selected,
                };
                radio.Checked += (_, _) => UpdateAccept();
                radios.Add(radio);
                panel.Children.Add(radio);
            }

            if (radios.Count > 0 && radios.All(radio => radio.IsChecked != true))
            {
                radios[0].IsChecked = true;
            }

            _buttons[group.Id] = radios;
            card.Child = panel;
            GroupsPanel.Children.Add(card);
        }

        UpdateAccept();
    }

    private void UpdateAccept()
    {
        AcceptButton.IsEnabled = _groups.Count > 0
            && _groups.All(group => _buttons.TryGetValue(group.Id, out var radios)
                && radios.Any(radio => radio.IsChecked == true));
    }

    private void AcceptClick(object sender, RoutedEventArgs e)
    {
        var selected = new List<string>();
        foreach (var group in _groups)
        {
            if (!_buttons.TryGetValue(group.Id, out var radios))
            {
                continue;
            }

            var choice = radios.FirstOrDefault(radio => radio.IsChecked == true)?.Tag as VersionChoice;
            if (choice is not null)
            {
                selected.Add(choice.Archive);
            }
        }

        SelectedArchives = selected;
        DialogResult = true;
    }

    private void CancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
