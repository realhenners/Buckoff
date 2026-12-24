using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Buckoff;

/// Movement that XAML triggers can't express. Does nothing when Windows' animations are switched off.
static class Motion
{
    public static bool On => SystemParameters.ClientAreaAnimation;

    static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };
    static readonly IEasingFunction WindUp = new BackEase { EasingMode = EasingMode.EaseIn, Amplitude = 0.2 };
    static readonly IEasingFunction Spring = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 2, Springiness = 4 };

    static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    static DoubleAnimation To(double? from, double to, double ms, IEasingFunction ease) =>
        new() { From = from, To = to, Duration = Ms(ms), EasingFunction = ease };

    /// Slides and fades a view in; positive `from` comes from the right.
    public static void Enter(FrameworkElement view, double from)
    {
        if (!On) return;
        var shift = new TranslateTransform();
        view.RenderTransform = shift;
        shift.BeginAnimation(TranslateTransform.XProperty, To(from, 0, 320, Out));
        view.BeginAnimation(UIElement.OpacityProperty, To(0, 1, 220, Out));
    }

    /// The horse climbs out of the bar.
    public static void Rise(FrameworkElement horse)
    {
        if (!On) return;
        var shift = new TranslateTransform();
        horse.RenderTransform = shift;
        shift.BeginAnimation(TranslateTransform.YProperty, To(horse.ActualHeight, 0, 650, Out));
    }

    /// The horse kicks up and settles; with `keepGoing`, again every couple of seconds.
    public static void Buck(FrameworkElement horse, bool keepGoing = false)
    {
        if (!On) return;
        var turn = new RotateTransform();
        horse.RenderTransformOrigin = new(0.45, 0.8); // where the logo meets the bar
        horse.RenderTransform = turn;
        turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimationUsingKeyFrames
        {
            Duration = Ms(keepGoing ? 2200 : 900),
            RepeatBehavior = keepGoing ? RepeatBehavior.Forever : new(1),
            KeyFrames =
            {
                new EasingDoubleKeyFrame(-11, Ms(110), Out),
                new EasingDoubleKeyFrame(0, Ms(900), Spring),
            },
        });
    }

    public static void Rest(FrameworkElement horse) => horse.RenderTransform = Transform.Identity;

    /// Opens or closes the bottom bar.
    public static void Slide(FrameworkElement bar, double height, bool open)
    {
        if (open == (bar.Tag is "open")) return;
        bar.Tag = open ? "open" : null;
        if (!On)
        {
            bar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        var move = To(null, open ? height : 0, open ? 300 : 170, Out);
        if (open)
        {
            if (!bar.IsVisible) move.From = 0;
            bar.Visibility = Visibility.Visible;
        }
        // Reopened while closing: the tag says so, and the bar stays.
        else move.Completed += (_, _) => { if (bar.Tag is null) bar.Visibility = Visibility.Collapsed; };
        bar.BeginAnimation(FrameworkElement.HeightProperty, move);
    }

    /// Throws rows off the list. They stay off until the returned action is called, once the items are gone.
    public static async Task<Action> ThrowOff(DataGrid list, IEnumerable<object> items)
    {
        // Rows scrolled out of view have no container and need no show.
        var rows = !On || !list.IsVisible ? [] : items.Select(i => list.ItemContainerGenerator.ContainerFromItem(i)).OfType<DataGridRow>().Take(12).ToList();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var turn = new RotateTransform();
            var shift = new TranslateTransform();
            row.RenderTransform = new TransformGroup { Children = { turn, shift } };
            Panel.SetZIndex(row, 1);
            var move = To(0, row.ActualWidth * 1.05, 480, WindUp);
            var tilt = To(0, 3, 480, WindUp);
            move.BeginTime = tilt.BeginTime = Ms(i * 45);
            shift.BeginAnimation(TranslateTransform.XProperty, move);
            turn.BeginAnimation(RotateTransform.AngleProperty, tilt);
        }
        if (rows.Count > 0) await Task.Delay(480 + rows.Count * 45);
        return () =>
        {
            // The list reuses row objects, so put them back.
            foreach (var row in rows)
            {
                row.ClearValue(UIElement.RenderTransformProperty);
                row.ClearValue(Panel.ZIndexProperty);
            }
        };
    }
}
