using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.System.UpdateAgent;

namespace DriverLift.Sources.WindowsUpdate;

/// <summary>
/// Thin COM glue over the Windows Update Agent API: one read-only search for driver updates that
/// Windows Update offers this PC. Nothing is downloaded or installed here.
/// </summary>
internal static class WuaSearcher
{
    /// <summary>WHY no device filter: WUA has no hardware ID criterion, it matches the PC's devices itself.</summary>
    private const string Criteria = "IsInstalled=0 and Type='Driver'";

    /// <summary>A search took 14 s on the dev PC; a stalled Windows Update service must not hang the check.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    public static async Task<IReadOnlyList<WuaDriverUpdate>> SearchAsync(CancellationToken cancellationToken)
    {
        // WHY a dedicated task: IUpdateSearcher.Search is synchronous and can't be cancelled. On cancel or
        // timeout the search is abandoned and its result dropped.
        var search = Task.Run(Search, CancellationToken.None);
        try
        {
            return await search.WaitAsync(Timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new SourceException($"Windows Update did not answer within {Timeout.TotalMinutes:0} minutes.", ex);
        }
    }

    private static List<WuaDriverUpdate> Search()
    {
        try
        {
            var session = (IUpdateSession)new UpdateSession();
            var searcher = session.CreateUpdateSearcher();

            // WHY Windows Update explicitly: the default follows group policy, which on managed PCs points
            // at a WSUS server that usually carries no drivers.
            searcher.ServerSelection = ServerSelection.ssWindowsUpdate;
            searcher.Online = true;

            ISearchResult result;
            var criteria = new BSTR(Marshal.StringToBSTR(Criteria));
            try
            {
                result = searcher.Search(criteria);
            }
            finally
            {
                Marshal.FreeBSTR(criteria);
            }

            if (result.ResultCode is not (OperationResultCode.orcSucceeded or OperationResultCode.orcSucceededWithErrors))
            {
                throw new SourceException($"Windows Update search ended with {result.ResultCode}.");
            }

            var updates = result.Updates;
            var list = new List<WuaDriverUpdate>(updates.Count);
            for (int i = 0; i < updates.Count; i++)
            {
                if (updates.get_Item(i) is IWindowsDriverUpdate4 driver)
                {
                    list.Add(Read(driver));
                }
            }

            return list;
        }
        catch (COMException ex)
        {
            // Typical: 0x8024402C (no connection), 0x80070422 (Windows Update service disabled).
            throw new SourceException($"Windows Update search failed (0x{ex.HResult:X8}): {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is InvalidCastException or UnauthorizedAccessException)
        {
            // InvalidCastException: the Windows Update Agent on this system lacks an interface DriverLift uses.
            throw new SourceException($"Windows Update search failed: {ex.Message}", ex);
        }
    }

    private static WuaDriverUpdate Read(IWindowsDriverUpdate4 driver)
    {
        var ids = new List<string>();
        var entries = driver.WindowsDriverUpdateEntries;
        for (int i = 0; i < entries.Count; i++)
        {
            AddId(ids, Take(entries.get_Item(i).DriverHardwareID));
        }

        AddId(ids, Take(driver.DriverHardwareID));

        double verDate = driver.DriverVerDate;
        return new WuaDriverUpdate
        {
            UpdateId = Take(driver.Identity.UpdateID) ?? "",
            Title = Take(driver.Title) ?? "",
            HardwareIds = ids,
            // DriverVerDate is an OLE automation date (days since 1899-12-30); 0 means not set.
            Date = verDate > 0 ? DateOnly.FromDateTime(DateTime.FromOADate(verDate)) : null,
            Provider = Take(driver.DriverProvider),
            Manufacturer = Take(driver.DriverManufacturer),
            Class = Take(driver.DriverClass),
        };
    }

    private static void AddId(List<string> ids, string? id)
    {
        if (!string.IsNullOrWhiteSpace(id) && !ids.Contains(id, StringComparer.OrdinalIgnoreCase))
        {
            ids.Add(id);
        }
    }

    /// <summary>Copies a BSTR the API handed over and frees it (the caller owns returned BSTRs).</summary>
    private static unsafe string? Take(BSTR value)
    {
        if (value.Value is null)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringBSTR((IntPtr)value.Value);
        }
        finally
        {
            Marshal.FreeBSTR((IntPtr)value.Value);
        }
    }
}
