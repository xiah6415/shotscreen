using System.Reflection;
using SuYanShot.App;
using SuYanShot.Recording;
using SuYanShot.UI;
using Xunit;

namespace SuYanShot.Tests;

/// Exercises the real WinForms close/re-entry sequence. No screen/audio capture or global input injection.
public sealed class RecordingStartBarTests
{
    [Theory]
    [InlineData("start-click", true)]
    [InlineData("enter", true)]
    [InlineData("cancel-click", false)]
    [InlineData("escape", false)]
    [InlineData("close", false)]
    public void ClosingBarPreservesUsersDecision(string action, bool expected)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var settings = new RecordingSettings(new AppSettings());
                var task = RecordingStartBar.Ask(null, Screen.PrimaryScreen!, settings);
                using var bar = Application.OpenForms.OfType<RecordingStartBar>().Single(form => !form.InvokeRequired);
                try
                {
                    // Paint populates the production hit targets; this is not a mock of Finish.
                    using var bitmap = new Bitmap(bar.Width, bar.Height);
                    bar.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    switch (action)
                    {
                        case "start-click":
                        case "cancel-click":
                            var scale = bar.DeviceDpi / 96f;
                            var x = bar.Width - (int)((action == "start-click" ? 66 : 160) * scale);
                            typeof(RecordingBarBase).GetMethod("OnMouseUp", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .Invoke(bar, new object[] { new MouseEventArgs(MouseButtons.Left, 1, x, bar.Height / 2, 0) });
                            break;
                        case "enter":
                        case "escape":
                            var key = action == "enter" ? Keys.Enter : Keys.Escape;
                            var message = Message.Create(bar.Handle, 0x0100, (IntPtr)(int)key, IntPtr.Zero);
                            typeof(RecordingStartBar).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .Invoke(bar, new object[] { message, key });
                            break;
                        default:
                            bar.Close();
                            break;
                    }
                    Assert.True(task.IsCompleted, "Closing the bar must complete the request");
                    Assert.Equal(expected, task.GetAwaiter().GetResult());
                    Assert.True(bar.IsDisposed);
                }
                finally { if (!bar.IsDisposed) bar.Close(); }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Start bar event did not finish");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
