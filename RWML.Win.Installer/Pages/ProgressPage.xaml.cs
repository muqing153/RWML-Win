using System.Windows.Controls;

namespace Rwml.Win.Installer.Pages;

public partial class ProgressPage : UserControl
{
    public ProgressPage() => InitializeComponent();

    public void Reset(string title, string subtitle)
    {
        TitleText.Text = title;
        SubText.Text = subtitle;
        Bar.Value = 0;
        TaskText.Text = "正在准备";
        PctText.Text = "0%";
        DetailText.Text = string.Empty;
    }

    public void SetState(int percent, string task)
    {
        if (percent < 0) percent = 0;
        if (percent > 100) percent = 100;
        Bar.Value = percent;
        PctText.Text = percent + "%";
        TaskText.Text = task;
    }

    public void AppendDetail(string detail)
    {
        DetailText.Text += "✓ " + detail + Environment.NewLine;
        DetailScroll.ScrollToEnd();
    }
}