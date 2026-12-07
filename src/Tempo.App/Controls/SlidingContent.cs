using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Tempo.App.Controls;

/// <summary>
/// Shows one item at a time and scrolls vertically to the next: a greater item (by <see cref="IComparable"/>) comes in
/// from below, a lesser one from above. Going to or from null swaps without animation.
/// </summary>
internal sealed class SlidingContent : Grid
{
    public static readonly DependencyProperty ContentProperty = DependencyProperty.Register(nameof(Content), typeof(object),
        typeof(SlidingContent), new PropertyMetadata(null, (d, e) => ((SlidingContent)d).Show(e.OldValue, e.NewValue)));

    public static readonly DependencyProperty ContentTemplateProperty = DependencyProperty.Register(nameof(ContentTemplate), typeof(DataTemplate),
        typeof(SlidingContent));

    private static readonly Duration SlideDuration = TimeSpan.FromMilliseconds(280);

    private ContentPresenter? _current;

    public SlidingContent() => ClipToBounds = true;

    public object? Content
    {
        get => GetValue(ContentProperty);
        set => SetValue(ContentProperty, value);
    }

    public DataTemplate? ContentTemplate
    {
        get => (DataTemplate?)GetValue(ContentTemplateProperty);
        set => SetValue(ContentTemplateProperty, value);
    }

    private static TranslateTransform Offset(UIElement page) => (TranslateTransform)page.RenderTransform;

    private void Show(object? oldItem, object? newItem)
    {
        var previous = _current;
        _current = null;
        if (newItem is null)
        {
            Children.Clear();
            return;
        }

        var page = new ContentPresenter { Content = newItem, RenderTransform = new TranslateTransform() };
        page.SetBinding(ContentPresenter.ContentTemplateProperty, new System.Windows.Data.Binding(nameof(ContentTemplate)) { Source = this });
        _current = page;

        var direction = oldItem is null ? 0 : Math.Sign(Comparer<object>.Default.Compare(newItem, oldItem));
        var height = ActualHeight;
        if (previous is null || direction == 0 || height <= 0 || !IsVisible || !SystemParameters.ClientAreaAnimation)
        {
            Children.Clear();
            Children.Add(page);
            return;
        }

        // Pages form a strip one page height apart. Switching again mid-slide carries on from wherever the strip is, so
        // pages still in view stay, except any lying where the new one goes.
        var origin = Offset(previous).Y;
        foreach (var other in Children.Cast<UIElement>().Where(c => c != previous).ToList())
        {
            var y = Offset(other).Y;
            if (Math.Abs(y) >= height || Math.Sign(y - origin) == direction)
                Children.Remove(other);
        }

        var travel = origin + direction * height;
        Offset(page).Y = travel;
        Children.Add(page);
        foreach (UIElement child in Children)
            HoldStill(child);

        // Laying out a new page can take several frames. Started now, the slide would spend them and visibly jump.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_current == page)
                SlideBy(-travel, page);
        });
    }

    private void SlideBy(double distance, UIElement page)
    {
        foreach (UIElement child in Children)
        {
            var animation = new DoubleAnimation(Offset(child).Y + distance, SlideDuration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            if (child == page)
            {
                animation.Completed += (_, _) =>
                {
                    if (_current != page) return;
                    Children.Clear();
                    Children.Add(page);
                };
            }
            Offset(child).BeginAnimation(TranslateTransform.YProperty, animation);
        }
    }

    private static void HoldStill(UIElement child)
    {
        var offset = Offset(child);
        var y = offset.Y;
        offset.BeginAnimation(TranslateTransform.YProperty, null);
        offset.Y = y;
    }
}
