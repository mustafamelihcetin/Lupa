using System.Management;

namespace Lupa;

/// <summary>Disk number → model ("Samsung SSD 980 1TB"), so a disk error names a drive a person recognizes.</summary>
public static class DiskModels
{
    /// <summary>Reads the attached disks once per refresh (WMI, so off the UI thread). Never throws.</summary>
    public static Dictionary<int, string> Read()
    {
        var found = new Dictionary<int, string>();
        try
        {
            using var q = new ManagementObjectSearcher("SELECT Index, Model FROM Win32_DiskDrive");
            foreach (ManagementObject o in q.Get())
                using (o)
                    if (o["Index"] is uint i && o["Model"] is string m && Clean(m) is { Length: > 0 } name) found[(int)i] = name;
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Log.Write("Disk lookup failed: " + e.Message);
        }
        return found;
    }

    /// <summary>"USB  SanDisk 3.2Gen1 USB Device" → "SanDisk 3.2Gen1 (USB)"; "KINGSTON SNV2S1000G" stays.</summary>
    public static string Clean(string model)
    {
        string m = System.Text.RegularExpressions.Regex.Replace(model, @"\s+", " ").Trim();
        bool usb = m.Contains("USB", StringComparison.OrdinalIgnoreCase);
        foreach (var noise in new[] { " USB Device", " SCSI Disk Device", " ATA Device" })
            if (m.EndsWith(noise, StringComparison.OrdinalIgnoreCase)) m = m[..^noise.Length];
        if (m.StartsWith("USB ", StringComparison.OrdinalIgnoreCase)) m = m[4..];
        m = m.Replace("EXTERNAL_USB", "External", StringComparison.OrdinalIgnoreCase).Trim();
        return usb ? $"{m} (USB)" : m;
    }
}
