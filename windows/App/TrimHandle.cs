using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Windows.System;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

namespace SimpleVideoEditor.Views;

/// <summary>One yellow end of the chosen range. The pointer is handled by the rail; this adds the keyboard and Narrator.</summary>
public sealed partial class TrimHandle : Grid
{
    private readonly Editor editor = App.Editor;
    private readonly Rail rail;
    private readonly bool first;
    private readonly TranslateTransform place = new();

    public TrimHandle(Rail rail, bool first)
    {
        (this.rail, this.first) = (rail, first);
        Width = Rail.Grip;
        HorizontalAlignment = HorizontalAlignment.Left;
        RenderTransform = place;
        CornerRadius = first ? new(6, 0, 0, 6) : new(0, 6, 6, 0);
        Style = (Style)Application.Current.Resources["TrimHandleStyle"];
        Children.Add(new Rectangle { Width = 3, Height = 20, RadiusX = 1.5, RadiusY = 1.5, Style = (Style)Application.Current.Resources["TrimMarkStyle"] });
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        AutomationProperties.SetName(this, first ? "Start of the clip" : "End of the clip");
        AutomationProperties.SetAutomationId(this, first ? "TrimStart" : "TrimEnd");
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Left or VirtualKey.Right)) return;
            e.Handled = true;
            var frames = Native.Down(VirtualKey.Shift) ? 10 : 1;
            rail.Nudge(this, (e.Key == VirtualKey.Left ? -frames : frames) * rail.Frame);
        };
    }

    public double X { get => place.X; set => place.X = value; }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed partial class Peer(TrimHandle owner) : FrameworkElementAutomationPeer(owner), IRangeValueProvider, IValueProvider
    {
        private readonly Editor editor = App.Editor;
        private double At => editor.Draft is { } s ? owner.first ? s.Start : s.End : 0;
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        protected override string GetClassNameCore() => nameof(TrimHandle);
        protected override object GetPatternCore(PatternInterface pattern) =>
            pattern is PatternInterface.RangeValue or PatternInterface.Value ? this : base.GetPatternCore(pattern);

        public bool IsReadOnly => false;
        public double Minimum => 0;
        public double Maximum => editor.Duration;
        public double SmallChange => owner.rail.Frame;
        public double LargeChange => editor.Jump;
        double IRangeValueProvider.Value => At;
        string IValueProvider.Value => Clock.Exact(At);
        public void SetValue(double value) => owner.rail.Nudge(owner, value, exact: true);
        public void SetValue(string value) { if (double.TryParse(value, out var seconds)) SetValue(seconds); }
    }
}
