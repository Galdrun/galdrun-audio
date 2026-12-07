using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;

namespace Multiroom.App.Tests;

public sealed class SliderTouchTests
{
    // A finger landing on a slider's track to scroll must not set it; its knob still drags; a seek bar jumps to a tap.
    [AvaloniaFact]
    public void A_slider_moves_only_by_its_knob_except_a_seek_bar()
    {
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 50, Width = 300 };
        var seek = new Slider { Minimum = 0, Maximum = 100, Value = 50, Width = 300, Classes = { "seek" } };
        var window = new Window { Width = 400, Height = 300, Content = new StackPanel { Spacing = 40, Margin = new Thickness(50, 50, 0, 0), Children = { slider, seek } } };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            Point On(Slider s, double fraction) => s.TranslatePoint(new Point(s.Bounds.Width * fraction, s.Bounds.Height / 2), window)!.Value;
            void Drag(Point from, Point to)
            {
                window.MouseDown(from, MouseButton.Left); window.MouseMove(to); window.MouseUp(to, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            }
            Drag(On(slider, 0.1), On(slider, 0.2));
            Assert.Equal(50, slider.Value);
            Drag(On(slider, 0.5), On(slider, 0.7));
            Assert.True(slider.Value > 55, $"knob drag left {slider.Value}");
            Drag(On(seek, 0.1), On(seek, 0.1));
            Assert.True(seek.Value < 30, $"seek tap left {seek.Value}");
        }
        finally { window.Close(); }
    }
}
