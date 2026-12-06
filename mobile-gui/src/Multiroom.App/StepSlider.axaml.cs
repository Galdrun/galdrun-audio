using Avalonia.Controls;
using Avalonia.Data;
namespace Multiroom.App;
public partial class StepSlider : UserControl
{
    public StepSlider()
    {
        InitializeComponent();
        // The range before the value: bound in the other order, the slider clamped the value to its default range
        // and pushed that back as if it had been moved.
        DataContextChanged += (_, _) =>
        {
            Bar.ClearValue(Slider.ValueProperty);
            if (DataContext is not StepValue value) return;
            Bar.Minimum = value.Minimum; Bar.Maximum = value.Maximum;
            Bar.TickFrequency = Bar.SmallChange = Bar.LargeChange = value.Step;
            Bar.Bind(Slider.ValueProperty, new Binding(nameof(StepValue.Value)) { Mode = BindingMode.TwoWay });
        };
    }
}
