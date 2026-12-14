using Android.Content;
using Android.Hardware.Usb;

namespace UsbSerial4Android;

public static class UsbManagerExtensions
{
    extension(UsbManager usbManager)
    {
        /// <summary>
        /// Asks the user for permission to open <paramref name="device"/>, returning at once if already granted.
        /// </summary>
        /// <returns>True if permission was granted.</returns>
        public async Task<bool> RequestPermissionAsync(Context context, UsbDevice device, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(device);
            if (usbManager.HasPermission(device))
                return true;

            string action = context.PackageName + ".USB_PERMISSION";
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var receiver = new PermissionReceiver(tcs, device.DeviceName);

            // Android 14 rejects mutable PendingIntents with implicit intents, so name our package.
            using Intent intent = new Intent(action).SetPackage(context.PackageName)!;
            // Mutable, so the system can add the device and EXTRA_PERMISSION_GRANTED. Mutable is the default before Android 12.
            PendingIntentFlags flags = OperatingSystem.IsAndroidVersionAtLeast(31) ? PendingIntentFlags.Mutable : 0;
            using PendingIntent? pendingIntent = PendingIntent.GetBroadcast(context, 0, intent, flags);

            using var filter = new IntentFilter(action);
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                context.RegisterReceiver(receiver, filter, ReceiverFlags.NotExported);
            else
                context.RegisterReceiver(receiver, filter);
            try
            {
                usbManager.RequestPermission(device, pendingIntent);
                using (cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken)))
                    return await tcs.Task.ConfigureAwait(false);
            }
            finally
            {
                context.UnregisterReceiver(receiver);
            }
        }
    }

    private sealed class PermissionReceiver(TaskCompletionSource<bool> tcs, string deviceName) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent is null)
                return;
            // Ignore answers for other devices if several requests are in flight.
            UsbDevice? device = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? intent.GetParcelableExtra(UsbManager.ExtraDevice, Java.Lang.Class.FromType(typeof(UsbDevice))) as UsbDevice
#pragma warning disable CA1422 // obsolete on 33+, guarded above
                : intent.GetParcelableExtra(UsbManager.ExtraDevice) as UsbDevice;
#pragma warning restore CA1422
            if (device is not null && device.DeviceName != deviceName)
                return;
            tcs.TrySetResult(intent.GetBooleanExtra(UsbManager.ExtraPermissionGranted, false));
        }
    }
}
