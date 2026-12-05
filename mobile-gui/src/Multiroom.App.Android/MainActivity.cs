using Android.App;
using Android.Content.PM;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Avalonia.Threading;

namespace Multiroom.App.Android;

[Activity(Label = Branding.Name, MainLauncher = true, Theme = "@style/Theme.AppCompat.DayNight.NoActionBar",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
    // The view and its EGL surface exist now, its render target only once Android's surface does.
    protected override void OnCreate(global::Android.OS.Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        PartialPresentation.Enable(this);
    }

    // The volume keys set the selected zone's volume while the app is in front; with no zone, the phone's own.
    public override bool DispatchKeyEvent(global::Android.Views.KeyEvent? e)
    {
        if (e?.KeyCode is global::Android.Views.Keycode.VolumeUp or global::Android.Views.Keycode.VolumeDown && App.VolumeKey is { } step)
        {
            // The release too, where the press was taken (0 asks without changing anything).
            var direction = e.Action != global::Android.Views.KeyEventActions.Down ? 0 : e.KeyCode == global::Android.Views.Keycode.VolumeUp ? 1 : -1;
            if (step(direction)) return true;
        }
        return base.DispatchKeyEvent(e);
    }
}

[Application]
public class AndroidApp(nint reference, JniHandleOwnership transfer) : AvaloniaAndroidApplication<App>(reference, transfer)
{
    // A list's glide after a fling runs at Input priority and starved behind rendering until Avalonia's
    // default 1 s starvation timeout let it through: the list stopped for a second, then moved on (measured).
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) =>
        base.CustomizeAppBuilder(builder).With(new DispatcherOptions { InputStarvationTimeout = TimeSpan.FromMilliseconds(50) });
}
