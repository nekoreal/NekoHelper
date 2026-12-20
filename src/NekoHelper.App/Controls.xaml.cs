using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace NekoHelper.App;

public partial class Controls : ResourceDictionary
{
    public Controls() => InitializeComponent();

    private void StartSliderDrag(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider slider || !slider.IsEnabled)
            return;
        slider.Focus();
        slider.CaptureMouse();
        SetSliderFromPointer(slider, e);
        e.Handled = true;
    }

    private void MoveSliderDrag(object sender, MouseEventArgs e)
    {
        if (sender is Slider { IsMouseCaptured: true } slider && e.LeftButton == MouseButtonState.Pressed)
            SetSliderFromPointer(slider, e);
    }

    private void StopSliderDrag(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider { IsMouseCaptured: true } slider)
            return;
        SetSliderFromPointer(slider, e);
        slider.ReleaseMouseCapture();
        e.Handled = true;
    }

    private static void SetSliderFromPointer(Slider slider, MouseEventArgs e)
    {
        if (slider.Template.FindName("PART_Track", slider) is not Track { Thumb: { } thumb } track)
            return;
        double travel = track.ActualWidth - thumb.ActualWidth;
        if (travel <= 0)
            return;
        double fraction = Math.Clamp((e.GetPosition(track).X - thumb.ActualWidth / 2) / travel, 0, 1);
        if (slider.IsDirectionReversed)
            fraction = 1 - fraction;
        slider.SetCurrentValue(RangeBase.ValueProperty, slider.Minimum + fraction * (slider.Maximum - slider.Minimum));
    }
}
