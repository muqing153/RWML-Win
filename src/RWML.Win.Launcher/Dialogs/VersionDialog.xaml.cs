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
    private readonly UiText _text;
    private readonly Dictionary<string, List<RadioButton>> _buttons = new(StringComparer.Ordinal);

    public VersionDialog(IReadOnlyList<VersionGroup> groups, UiText text, Window? owner)
    {
        InitializeComponent();
        _groups = groups;
        _text = text;

        var title = text.M("extensions.chooseVersion");
        Title = title;
        Bar.Title = title;
        IntroText.Text = text.T(
            "Choose one archive for every extension that has several versions. "
            + "The selection applies the next time the game starts.",
            "为存在多个版本的扩展各选择一个档案。选择将在下次启动游戏时生效。");
        AcceptButton.Content = text.M("extensions.useVersion");
        CancelButton.Content = text.M("common.cancel");

        if (owner is not null)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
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
                Style = (Style)FindResource("Card"),
                Margin = new Thickness(0, 0, 0, 10),
                Padding = new Thickness(14),
            };
            var panel = new StackPanel();
            panel.Children.Add(new WpfTextBlock
            {
                Text = group.Name,
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
            });
            var identifier = new WpfTextBlock
            {
                Text = group.Id,
                FontSize = 11.5,
                Margin = new Thickness(0, 2, 0, 8),
            };
            identifier.SetResourceReference(WpfTextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            panel.Children.Add(identifier);

            var radios = new List<RadioButton>();
            foreach (var choice in group.Choices)
            {
                var radio = new RadioButton
                {
                    Content = choice.Display,
                    Tag = choice,
                    GroupName = "version-" + group.Id,
                    Margin = new Thickness(0, 2, 0, 2),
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
