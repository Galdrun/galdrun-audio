using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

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

    // The knob is grabbed across a finger's 44 px (22 above and below its centre), not only on its 20 px: a margin
    // past the thumb's bounds was never hit. The slider keeps its height; its knob still drags the value.
    [AvaloniaFact]
    public void A_knob_is_grabbed_a_finger_wide_and_the_slider_keeps_its_height()
    {
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 50, Width = 300 };
        var window = new Window { Width = 400, Height = 300, Content = new StackPanel { Margin = new Thickness(50), Children = { slider } } };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            Assert.True(slider.Bounds.Height <= 50, $"slider {slider.Bounds.Height} high");
            var thumb = slider.GetVisualDescendants().OfType<Thumb>().Single();
            bool Grabbed(double dy)
            {
                slider.Value = 50; Dispatcher.UIThread.RunJobs();
                var from = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2 + dy), window)!.Value;
                window.MouseDown(from, MouseButton.Left); window.MouseMove(from + new Point(60, 0)); window.MouseUp(from + new Point(60, 0), MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                return slider.Value > 55;
            }
            Assert.True(Grabbed(0)); Assert.True(Grabbed(20)); Assert.True(Grabbed(-20));
            Assert.False(Grabbed(30)); // The track beside it still scrolls the page.
        }
        finally { window.Close(); }
    }
}
