using Rwml.Win.Launcher.Services;

namespace Rwml.Win.Launcher.Pages;

public sealed class ExtensionCatalogPage(LauncherSession session, MainWindow window)
    : ExtensionsPage(session, window, catalogPage: true)
{
}
