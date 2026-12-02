using System.Globalization;
using DriverLift.Core.Gpu;
using DriverLift.Engine;
using Microsoft.UI.Xaml;

namespace DriverLift.App;

/// <summary>One graphics card on the Graphics card tab: its driver, what its vendor offers, the channel choice.</summary>
public sealed class GpuRow
{
    private GpuRow(GpuCheck check, IReadOnlyList<GpuChannel> channels)
    {
        Check = check;
        Channels = channels;
        var device = check.Gpu.Device;
        Name = device.DisplayName;
        Driver = device.Driver is { } driver
            ? Strings.Format("Gpu_Driver", driver.Version ?? "?", driver.Date?.ToString("d", CultureInfo.CurrentCulture) ?? "?", driver.Provider ?? "?")
            : Strings.Get("Gpu_NoDriver");
        State = StateText(check);
        ChannelNames = [.. channels.Select(ChannelName)];
        // WHY -1 without channels (Intel): an index into an empty list is out of range for the ComboBox.
        ChannelIndex = channels.Count > 0 && check.Channel is { } channel ? Math.Max(0, channels.ToList().IndexOf(channel)) : -1;
        // WHY https only: the address comes from the vendor's answer and ends up in the user's browser.
        ReleaseNotes = check.HasUpdate && check.Offer!.ReleaseNotesUrl is { Scheme: "https" } notes ? notes : null;
        IntelPage = GpuChecker.PointsToIntel(check) ? GpuChecker.IntelDriverPage : null;
    }

    internal GpuCheck Check { get; }

    /// <summary>The channels the user can pick for this card's vendor; empty when the vendor has no source.</summary>
    internal IReadOnlyList<GpuChannel> Channels { get; }

    public string Name { get; }

    public string Driver { get; }

    public string State { get; }

    public IReadOnlyList<string> ChannelNames { get; }

    public int ChannelIndex { get; }

    public Visibility ChannelVisibility => Channels.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility InstallVisibility => Check.HasUpdate ? Visibility.Visible : Visibility.Collapsed;

    public Uri? ReleaseNotes { get; }

    public Visibility ReleaseNotesVisibility => ReleaseNotes is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Intel: the catalog has no install for the card, so the user may want Intel's own page.</summary>
    public Uri? IntelPage { get; }

    public Visibility IntelPageVisibility => IntelPage is null ? Visibility.Collapsed : Visibility.Visible;

    internal static GpuRow From(GpuCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        IReadOnlyList<GpuChannel> channels = check.Gpu.Vendor switch
        {
            GpuVendor.Nvidia => [GpuChannel.GameReady, GpuChannel.Studio],
            GpuVendor.Amd => [GpuChannel.Recommended, GpuChannel.Optional],
            _ => [],
        };
        return new GpuRow(check, channels);
    }

    internal static string ChannelName(GpuChannel channel) => Strings.Get($"Gpu_Channel{channel}");

    internal static string VendorName(GpuVendor vendor) => vendor switch
    {
        GpuVendor.Nvidia => "NVIDIA",
        GpuVendor.Amd => "AMD",
        _ => "Intel",
    };

    internal static string Size(long? bytes) =>
        bytes is { } b ? Strings.Format("Gpu_SizeMb", (b / 1048576.0).ToString("0", CultureInfo.CurrentCulture)) : Strings.Get("Gpu_SizeUnknown");

    private static string StateText(GpuCheck check)
    {
        if (check.Error is { } error)
        {
            return check.Channel is null ? Strings.Get("Gpu_NotSupported") : Strings.Format("Gpu_CheckFailed", error);
        }

        string vendor = VendorName(check.Gpu.Vendor);
        string channel = check.Channel is { } c ? ChannelName(c) : "";
        bool intel = check.Gpu.Vendor == GpuVendor.Intel;
        if (check.Offer is not { } offer)
        {
            return intel ? Strings.Get("Gpu_IntelNoOffer") : Strings.Format("Gpu_NoOffer", vendor, channel);
        }

        string release = $"{offer.Name} ({offer.Date.ToString("d", CultureInfo.CurrentCulture)})";
        return check.State switch
        {
            GpuUpdateState.UpdateAvailable => Strings.Format("Gpu_UpdateAvailable", release, Size(offer.SizeBytes)),

            // WHY its own text: the catalog is often behind Intel's site, so "up to date" would claim too much.
            GpuUpdateState.UpToDate when intel => Strings.Format("Gpu_IntelUpToDate", release),
            GpuUpdateState.UpToDate => Strings.Format("Gpu_UpToDate", channel, release),
            GpuUpdateState.NotInstalled => Strings.Format("Gpu_NotInstalled", vendor, release, Size(offer.SizeBytes)),
            GpuUpdateState.NoVendorDriver => Strings.Format("Gpu_NoVendorDriver", vendor, release, check.Gpu.Device.Driver?.Provider ?? "?"),
            GpuUpdateState.CardSpecificDriver => Strings.Format("Gpu_CardSpecific", release),
            GpuUpdateState.NotAnUpdateForThisCard => Strings.Format(
                "Gpu_NotForThisCard",
                check.EarlierAttempt!.Time.ToLocalTime().ToString("d", CultureInfo.CurrentCulture),
                offer.Name),
            _ => Strings.Format("Gpu_Unknown", release),
        };
    }
}
