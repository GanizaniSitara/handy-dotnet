using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Handy;
using Forms = System.Windows.Forms;

internal static class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out WindowRect rect);

    [STAThread]
    private static void Main(string[] args)
    {
        foreach (bool prepare in new[] { false, true })
        {
            var overlay = new RecordingOverlay { ShowActivated = false };
            try
            {
                if (prepare)
                    typeof(RecordingOverlay).GetMethod("PrepareForFirstShow",
                        BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(overlay, null);

                void Check(string state)
                {
                    overlay.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    var shell = (Border)overlay.Content;
                    var desired = shell.Child.DesiredSize;
                    var dpi = VisualTreeHelper.GetDpi(overlay);
                    var width = (desired.Width + shell.Padding.Left + shell.Padding.Right) * dpi.DpiScaleX;
                    var height = (desired.Height + shell.Padding.Top + shell.Padding.Bottom) * dpi.DpiScaleY;
                    if (!GetWindowRect(new WindowInteropHelper(overlay).Handle, out var rect))
                        throw new InvalidOperationException("Cannot measure the overlay window.");
                    Console.WriteLine($"{state} prepared={prepare}: window {rect.Right-rect.Left}x{rect.Bottom-rect.Top}, content {width:F1}x{height:F1}");
                    if (Math.Abs(rect.Right - rect.Left - width) > 1 || Math.Abs(rect.Bottom - rect.Top - height) > 1 ||
                        Math.Abs(shell.ActualWidth * dpi.DpiScaleX - width) > 1 || Math.Abs(shell.ActualHeight * dpi.DpiScaleY - height) > 1)
                        throw new InvalidOperationException("Overlay must fit its content.");
                    var screen = Forms.Screen.FromPoint(Forms.Cursor.Position).Bounds;
                    if (Math.Abs((rect.Left + rect.Right - screen.Left - screen.Right) / 2.0) > 1)
                        throw new InvalidOperationException("Overlay must be centred on screen.");

                    if (args.Length == 1 && !prepare && state != "flash")
                    {
                        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(shell.ActualWidth * 4),
                            (int)Math.Ceiling(shell.ActualHeight * 4), 384, 384, PixelFormats.Pbgra32);
                        bitmap.Render(shell);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var file = File.Create(Path.Combine(args[0], state + ".png"));
                        encoder.Save(file);
                    }
                }

                overlay.SetState(RecordingOverlay.State.Recording);
                overlay.Show();
                overlay.ApplyPosition("Bottom");
                Check("first-listening");
                overlay.SetState(RecordingOverlay.State.Transcribing);
                Check("transcribing");
                overlay.Hide();
                overlay.SetState(RecordingOverlay.State.Recording);
                overlay.Show();
                overlay.ApplyPosition("Bottom");
                Check("later-listening");
                overlay.Flash("Saved", true, TimeSpan.FromSeconds(2));
                Check("flash");
            }
            finally { overlay.Close(); }
        }
    }
}
