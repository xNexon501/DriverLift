using Dydus.Core.Hardware;
using Dydus.Windows;

namespace Dydus.Engine;

public enum DeviceFixResult
{
    /// <summary>The device works now (no problem code).</summary>
    Works,

    /// <summary>The action ran, but the device still reports a problem code.</summary>
    StillProblem,

    /// <summary>Windows has to restart to finish the action.</summary>
    RestartWindows,

    /// <summary>The device was uninstalled and did not come back.</summary>
    NotBack,

    /// <summary>The action is not offered for this device, or the device is gone. Nothing was changed.</summary>
    NotAllowed,

    /// <summary>The action failed; see the message.</summary>
    Failed,
}

/// <summary>What one fix did. <see cref="Device"/> is the device as read after the action (null when not present).</summary>
public sealed record DeviceFixOutcome(DeviceFixResult Result, Device? Device, string? Message);

/// <summary>
/// Runs one <see cref="DeviceFix"/> on a device with a problem. The caller holds the <see cref="RunLock"/>, like
/// for an update or a rollback: a device must not be uninstalled while a driver is being installed on it.
/// </summary>
public static class DeviceFixer
{
    /// <summary>
    /// Reads the device again, checks the fix is still offered for it (the list may be minutes old), runs it and
    /// reads the device once more. <see cref="DeviceFix.RestartWindows"/> is not run here: the caller restarts
    /// Windows after asking the user.
    /// </summary>
    public static DeviceFixOutcome Run(string instanceId, DeviceFix fix)
    {
        ArgumentException.ThrowIfNullOrEmpty(instanceId);
        if (DeviceScanner.Find(instanceId) is not { } before)
        {
            return new DeviceFixOutcome(DeviceFixResult.NotAllowed, null, "the device is not there any more.");
        }

        if (fix == DeviceFix.RestartWindows || !DeviceFixes.For(before).Contains(fix))
        {
            return new DeviceFixOutcome(DeviceFixResult.NotAllowed, before, $"'{fix}' is not offered for this device ({before.StatusText}).");
        }

        var action = fix switch
        {
            DeviceFix.Enable => DeviceActions.Enable(instanceId),
            DeviceFix.RestartDevice => DeviceActions.Restart(instanceId),
            _ => DeviceActions.Reinstall(instanceId),
        };
        var after = DeviceScanner.Find(instanceId);
        return Interpret(action, after, after is not null && DeviceRestart.Needed(after));
    }

    /// <summary>
    /// Turns an action's result and the device as read afterwards into an outcome. A failed action still returns
    /// the device as it is now, so the list can show its current state.
    /// </summary>
    internal static DeviceFixOutcome Interpret(DeviceActionResult action, Device? after, bool deviceNeedsRestart)
    {
        if (!action.Succeeded)
        {
            return new DeviceFixOutcome(DeviceFixResult.Failed, after, action.Error);
        }

        if (action.RebootRequired || deviceNeedsRestart)
        {
            return new DeviceFixOutcome(DeviceFixResult.RestartWindows, after, null);
        }

        return after switch
        {
            null => new DeviceFixOutcome(DeviceFixResult.NotBack, null, null),
            { ProblemCode: null } => new DeviceFixOutcome(DeviceFixResult.Works, after, null),
            _ => new DeviceFixOutcome(DeviceFixResult.StillProblem, after, after.StatusText),
        };
    }
}
