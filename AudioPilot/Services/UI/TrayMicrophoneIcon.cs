using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using AudioPilot.Localization;

namespace AudioPilot.Services.UI;

internal static partial class TrayMicrophoneIcon
{
    internal static string Describe(LocalizationService language, TrayMicrophoneState state, bool? pushToTalkRegistered, bool speech)
    {
        string description = Constants.AppConstants.Identity.DisplayName;
        if (state != TrayMicrophoneState.Off)
        {
            description += " · " + language[state switch
            {
                TrayMicrophoneState.Muted => "Tray_DefaultMicMuted",
                TrayMicrophoneState.Unmuted => "Tray_DefaultMicUnmuted",
                TrayMicrophoneState.Split => "Tray_DefaultMicSplit",
                TrayMicrophoneState.Unavailable => "Tray_DefaultMicUnavailable",
                _ => "Tray_DefaultMicUnverified",
            }];
        }
        if (speech) description += " · " + language["Routine_SpeechActive"];
        if (pushToTalkRegistered is bool registered)
        {
            string status = language[registered ? "Tray_PushToTalkRegistered" : "Tray_PushToTalkUnavailable"];
            // Leave space for the terminating NUL in NOTIFYICONDATA.szTip.
            if (description.Length + 3 + status.Length > 127)
                status = language[registered ? "Tray_PttRegisteredShort" : "Tray_PttUnavailableShort"];
            description += " · " + status;
        }
        return description;
    }

    // Keep AudioPilot's rounded plate so contrast is independent of the taskbar color.
    // Each state also has a distinct silhouette at 16 pixels.
    internal static Icon Create(TrayMicrophoneState state, int pixels)
    {
        using var bitmap = new Bitmap(pixels, pixels);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.ScaleTransform(pixels / 32f, pixels / 32f);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            bool muted = state == TrayMicrophoneState.Muted;
            bool neutral = state != TrayMicrophoneState.Unmuted && !muted;
            Color background = muted ? Color.FromArgb(184, 35, 61) : neutral ? Color.FromArgb(70, 82, 99) : Color.FromArgb(11, 36, 66);
            using var plate = new SolidBrush(background);
            graphics.FillRoundedRectangle(plate, new RectangleF(1, 1, 30, 30), new SizeF(13, 13));
            using var white = new Pen(Color.White, 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var capsule = new SolidBrush(neutral || muted ? Color.White : Color.FromArgb(48, 204, 227));
            float x = neutral ? 11 : 16;
            graphics.FillRoundedRectangle(capsule, new RectangleF(x - 4, 5, 8, 14), new SizeF(8, 8));
            graphics.DrawArc(white, x - 7.5f, 7.5f, 15, 15, 0, 180);
            graphics.DrawLine(white, x, 23, x, 27);
            if (muted)
            {
                using var gap = new Pen(background, 6.5f);
                graphics.DrawLine(gap, 5, 5, 27, 27);
                graphics.DrawLine(white, 6, 6, 26, 26);
            }
            else if (neutral)
            {
                graphics.DrawArc(white, 20, 7, 7, 7, 194, 241);
                graphics.DrawLine(white, 24.4f, 13.9f, 23, 17);
                graphics.FillEllipse(Brushes.White, 21.3f, 20, 3.4f, 3.4f);
            }
        }

        nint handle = bitmap.GetHicon();
        try
        {
            using Icon borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally { _ = DestroyIcon(handle); }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);
}
