namespace MoveIt;

// Shared contracts for the unified discovery and sharing work. Used by the Explorer, Send and Receive screens; the existing network protocols are unchanged.
//
// Existing parts that later code must reuse, not copy:
//   share intake      ShellShare.cs (paths from Explorer + pipe to the running window), MainWindow.QueueShared, MainWindow.phoneAdd
//   browser sharing   LinkShare.cs (the one HTTP server), LanRelay.cs (LAN door), QuickTunnel.cs (global), ShareLinkUi.cs (screens), HttpRange.cs
//   discovery         Transfer.cs "MOVEIT?" UDP 50506, PhoneSend.cs "MOVEIT-P2P?" UDP 50510, PhoneFindUi.cs "MOVEIT-FIND?" UDP 50511
//   being discovered  NearbyBeacon.cs UDP 50509 (this laptop answering phones; it is not a scan)
//   pairing / trust   PairPrompt.cs, PairGuard.cs, TrustedSenders.cs, Secure.cs

public enum DevicePlatform { Unknown, Windows, Android }

// One value per existing discovery question. The three protocols are not interchangeable: the channel decides how to connect.
public enum DiscoveryChannel
{
    LaptopReceiver,   // a laptop on its receive page (TCP 50505)
    PhoneReceiver,    // a phone waiting to receive (TCP 50508 unless its answer names another port)
    PhoneApp,         // the phone app is open: it can be called, then it starts pairing itself
    LaptopSender,     // a laptop on its device-search page announces itself (Network/SenderBeacon.cs, UDP 50512). Only its name; it cannot be connected to from here
}

// Port is 0 when there is nothing to connect to directly (PhoneApp). Seeing a device never gives it access to any file.
public sealed record DiscoveredDevice(DiscoveryChannel Channel, string Address, string Name, int Port)
{
    public DevicePlatform Platform => Channel is DiscoveryChannel.LaptopReceiver or DiscoveryChannel.LaptopSender ? DevicePlatform.Windows : DevicePlatform.Android;
}

// A wrapper around one existing scanner. "found" may be called from a worker thread and more than once for the same device.
public interface IDiscoverySource
{
    DiscoveryChannel Channel { get; }
    Task ScanAsync(Action<DiscoveredDevice> found, CancellationToken stop);
}

public enum ShareRoute { NearbyDevice, LocalLink, GlobalLink }
