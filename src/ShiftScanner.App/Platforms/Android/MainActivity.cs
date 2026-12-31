using Android.App;
using Android.Content.PM;

namespace ShiftScanner.App;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ScreenOrientation = ScreenOrientation.Portrait,
    WindowSoftInputMode = Android.Views.SoftInput.AdjustResize,   // bottom buttons stay above the keyboard
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    private float _downX, _downY;
    private long _downAt;

    /// <summary>
    /// Watches every touch for a quick, mostly sideways swipe and tells the screens about it. The touch
    /// itself is passed on untouched, so scrolling, taps and dragging keep working.
    /// </summary>
    public override bool DispatchTouchEvent(Android.Views.MotionEvent? e)
    {
        if (e is not null)
        {
            if (e.ActionMasked == Android.Views.MotionEventActions.Down) { _downX = e.GetX(); _downY = e.GetY(); _downAt = e.EventTime; }
            else if (e.ActionMasked == Android.Views.MotionEventActions.Up && e.PointerCount == 1)
            {
                float dx = e.GetX() - _downX, dy = e.GetY() - _downY;
                var far = (Resources?.DisplayMetrics?.WidthPixels ?? 1080) * 0.28f;
                if (Math.Abs(dx) >= far && Math.Abs(dx) > 2.5f * Math.Abs(dy) && e.EventTime - _downAt < 700)
                    Services.Ui.RaiseScreenSwiped(dx < 0 ? SwipeDirection.Left : SwipeDirection.Right);
            }
        }
        return base.DispatchTouchEvent(e);
    }
}
