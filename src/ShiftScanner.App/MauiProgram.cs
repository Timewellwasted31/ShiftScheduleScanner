using ShiftScanner.App.Pages;
using ShiftScanner.App.Services;

namespace ShiftScanner.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        return builder.Build();
    }
}

public sealed class App : Application
{
    protected override Window CreateWindow(IActivationState? activationState)
    {
        // The app draws its own light design; following the phone's dark mode left some controls unreadable.
        UserAppTheme = AppTheme.Light;
        AppState.Current.Load();
        Page start = AppState.Current.IsSetUp ? new HomePage() : new WelcomePage();
        return new Window(new NavigationPage(start) { BarBackgroundColor = Ui.Primary, BarTextColor = Colors.White });
    }
}
