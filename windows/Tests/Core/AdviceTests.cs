namespace SimpleVideoEditor.Tests;

public class AdviceTests
{
    [Theory]
    [InlineData(PowerSource.Mains, true, "You can minimize the app, but don't close it", "The export goes on at full speed, and your PC stays awake until it's done.")]
    [InlineData(PowerSource.Plugged, true, "You can minimize the app, but don't close it", "The export goes on at full speed, and your PC stays awake until it's done. Keep the lid open.")]
    [InlineData(PowerSource.Battery, false, "You can minimize the app, but plug in your PC", "On battery, Windows may put the PC to sleep after a while. The export then waits, and goes on when you wake it.")]
    public void SaysWhatPeopleMayDo(PowerSource power, bool fine, string title, string text) => Assert.Equal(new Advice(fine, title, text), Advice.For(power));
}
