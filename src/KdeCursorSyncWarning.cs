using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenTabletDriver.Plugin;
using Tmds.DBus.Protocol;

namespace RelativeArtist
{
    /// <summary>
    /// KWin keeps separate pen and mouse cursors unless [Tablet] SyncWithMouse is
    /// true, which makes the mouse resume from its old position after pen use, no
    /// matter how the plugin itself syncs. Only warns; nothing is changed.
    /// </summary>
    public static class KdeCursorSyncWarning
    {
        private const string Title = "KDE's pen/mouse cursor sync is off";
        private const string Body =
            "The mouse may jump back to its old position after using the pen. " +
            "Enable it in System Settings > Drawing Tablet, then log out and back in.";

        private const string NotificationsService = "org.freedesktop.Notifications";
        private const string NotificationsPath = "/org/freedesktop/Notifications";
        private const byte UrgencyCritical = 2;

        private static int notified;

        /// <summary>
        /// Checks the setting in the background and warns if it is off. The log line is
        /// written every time, the notification only once per daemon run, since the mode
        /// is recreated whenever settings are applied.
        /// </summary>
        public static void Check() => _ = Task.Run(CheckAsync);

        private static async Task CheckAsync()
        {
            try
            {
                if (!IsUnsynced())
                    return;

                Log.Write("RelativeArtist", $"{Title} ([Tablet] SyncWithMouse in kcminputrc). {Body}", LogLevel.Warning);

                if (Interlocked.Exchange(ref notified, 1) == 0)
                    await NotifyAsync();
            }
            catch (Exception ex)
            {
                // Best-effort only.
                Log.Debug("RelativeArtist", $"KDE cursor sync warning failed: {ex.Message}");
            }
        }

        private static bool IsUnsynced()
        {
            var desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "";
            if (!desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase))
                return false;

            var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrEmpty(configHome))
                configHome = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var path = Path.Combine(configHome, "kcminputrc");
            if (!File.Exists(path))
                return true;

            var synced = false;
            var inTablet = false;
            foreach (var raw in File.ReadLines(path))
            {
                var line = raw.Trim();
                if (line.StartsWith('['))
                {
                    inTablet = line == "[Tablet]";
                    continue;
                }

                var parts = line.Split('=', 2);
                if (inTablet && parts.Length == 2 && parts[0].Trim() == "SyncWithMouse")
                    synced = parts[1].Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
            }
            return !synced;
        }

        /// <summary>
        /// Goes to the desktop directly, because OTD only shows a plugin's
        /// notifications while its GUI is open.
        /// </summary>
        private static async Task NotifyAsync()
        {
            var address = DBusAddress.Session ?? throw new InvalidOperationException("No D-Bus session bus");
            using var connection = new DBusConnection(address);
            await connection.ConnectAsync();
            await connection.CallMethodAsync(CreateNotify(connection));
        }

        // MessageWriter is a ref struct, so the message is built outside the async method.
        private static MessageBuffer CreateNotify(DBusConnection connection)
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader(NotificationsService, NotificationsPath, NotificationsService, "Notify", "susssasa{sv}i");
            writer.WriteString("OpenTabletDriver");
            writer.WriteUInt32(0);
            writer.WriteString("input-tablet");
            writer.WriteString(Title);
            // The body allows markup, so the ">" has to be escaped.
            writer.WriteString(Body.Replace(">", "&gt;"));
            writer.WriteArray(Array.Empty<string>());
            writer.WriteDictionary(new Dictionary<string, VariantValue>
            {
                ["desktop-entry"] = "opentabletdriver",
                // Plasma turns on Do Not Disturb during screen casts, which would hold
                // back anything less urgent.
                ["urgency"] = VariantValue.Byte(UrgencyCritical)
            });
            writer.WriteInt32(-1);
            return writer.CreateMessage();
        }
    }
}
