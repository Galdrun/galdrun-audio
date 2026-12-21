using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Speech;
using Android.Speech.Tts;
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
        // Before the view is made: its microphone shows only where the platform can listen.
        App.Listen = ListenAsync;
        App.Speak = Speak;
        base.OnCreate(savedInstanceState);
        PartialPresentation.Enable(this);
    }

    // Talking to Galdrun: the phone's speech recognition (its own dialog, which asks for the microphone itself) gives
    // what was said; null when cancelled or there is none.
    private const int ListenRequest = 4721;
    private TaskCompletionSource<string?>? _listening;
    private Task<string?> ListenAsync()
    {
        _listening?.TrySetResult(null);
        var listening = _listening = new TaskCompletionSource<string?>();
        var intent = new Intent(RecognizerIntent.ActionRecognizeSpeech);
        intent.PutExtra(RecognizerIntent.ExtraLanguageModel, RecognizerIntent.LanguageModelFreeForm);
        intent.PutExtra(RecognizerIntent.ExtraPrompt, Loc.T("Common.TalkToGaldrun"));
        try { StartActivityForResult(intent, ListenRequest); }
        catch (ActivityNotFoundException) { listening.TrySetResult(null); }
        return listening.Task;
    }
    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != ListenRequest) return;
        var said = resultCode == Result.Ok ? data?.GetStringArrayListExtra(RecognizerIntent.ExtraResults)?.FirstOrDefault() : null;
        _listening?.TrySetResult(said);
    }

    // Galdrun's answer read aloud by the phone's text to speech, started on first use; empty stops it.
    private TextToSpeech? _speech;
    private string? _waiting;
    private void Speak(string text)
    {
        if (_speech is null)
        {
            if (text.Length == 0) return;
            _waiting = text;
            _speech = new TextToSpeech(this, new SpeechReady(status =>
            {
                if (status == OperationResult.Success && _waiting is { } first) _speech?.Speak(first, QueueMode.Flush, null, "galdrun");
                _waiting = null;
            }));
            return;
        }
        if (text.Length == 0) _speech.Stop();
        else _speech.Speak(text, QueueMode.Flush, null, "galdrun");
    }
    protected override void OnDestroy()
    {
        _speech?.Shutdown(); _speech = null;
        base.OnDestroy();
    }
    private sealed class SpeechReady(Action<OperationResult> ready) : Java.Lang.Object, TextToSpeech.IOnInitListener
    {
        public void OnInit(OperationResult status) => ready(status);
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
