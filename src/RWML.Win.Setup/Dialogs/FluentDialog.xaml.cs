using System.Windows;
using Wpf.Ui.Controls;

namespace Rwml.Win.Setup.Dialogs;

/// <summary>WinUI3-style message/confirmation window used instead of the system MessageBox.</summary>
public partial class FluentDialog : FluentWindow
{
    private bool _accepted;

    public FluentDialog(string title, string message, Window? owner, string confirm,
        string? cancel = null, bool danger = false)
    {
        InitializeComponent();
        Title = title;
        Bar.Title = title;
        MessageText.Text = message;
        if (owner is not null)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        var accept = new Wpf.Ui.Controls.Button
        {
            Content = confirm,
            Appearance = danger ? ControlAppearance.Danger : ControlAppearance.Primary,
            MinWidth = 108,
            Padding = new Thickness(16, 8, 16, 8),
            IsDefault = true,
        };
        accept.Click += (_, _) =>
        {
            _accepted = true;
            DialogResult = true;
        };
        Buttons.Children.Add(accept);

        if (cancel is not null)
        {
            var reject = new Wpf.Ui.Controls.Button
            {
                Content = cancel,
                Appearance = ControlAppearance.Secondary,
                MinWidth = 92,
                Padding = new Thickness(16, 8, 16, 8),
                Margin = new Thickness(10, 0, 0, 0),
                IsCancel = true,
            };
            reject.Click += (_, _) => DialogResult = false;
            Buttons.Children.Add(reject);
        }
        else
        {
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Escape)
                {
                    _accepted = true;
                    DialogResult = true;
                }
            };
        }
    }

    public bool Accepted => _accepted;

    public static void ShowInfo(Window? owner, string title, string message, string close) =>
        new FluentDialog(title, message, owner, close).ShowDialog();

    public static bool Confirm(Window? owner, string title, string message, string confirm,
        string cancel, bool danger = false) =>
        new FluentDialog(title, message, owner, confirm, cancel, danger).ShowDialog() == true;
}