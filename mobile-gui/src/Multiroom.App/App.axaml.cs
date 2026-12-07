using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Multiroom.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);
    // The phone's volume keys (Android's activity): +1 up, -1 down; true when the app took the press. Set by the
    // shown MainView.
    public static Func<int, bool>? VolumeKey { get; set; }
    // The phone's speech (Android's activity): Listen asks its speech recognition for what is said (null: nothing or
    // cancelled); Speak reads a text aloud (empty stops). Null where the platform has none (typing only).
    public static Func<Task<string?>>? Listen { get; set; }
    public static Action<string>? Speak { get; set; }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // --phone opens it the size of a common phone screen (390 x 844), to see the mobile layout.
            var phone = desktop.Args?.Contains("--phone") == true;
            desktop.MainWindow = new Window { Title = Branding.Name, Width = phone ? 390 : 1280, Height = phone ? 844 : 850,
                MinWidth = 360, MinHeight = 600, Content = new MainView() };
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime activity)
            activity.MainViewFactory = () => new MainView();
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new MainView();
        base.OnFrameworkInitializationCompleted();
    }
}
