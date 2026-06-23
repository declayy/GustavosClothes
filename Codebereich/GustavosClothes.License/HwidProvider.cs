using System.Management;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace GustavosClothes.License;

// HWID uses WMI, which is Windows-only. The whole product is a Windows desktop app, so this is
// intentional — the attribute documents that and silences the cross-platform analyzer warnings.
[SupportedOSPlatform("windows")]
public static class HwidProvider
{
    public static string GetHwid()
    {
        var raw = string.Concat(
            GetWmiValue("Win32_Processor", "ProcessorId"),
            GetWmiValue("Win32_BaseBoard", "SerialNumber"),
            GetWmiValue("Win32_DiskDrive", "SerialNumber")
        );

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(bytes)[..32];
    }

    private static string GetWmiValue(string wmiClass, string property)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM {wmiClass}");
            foreach (ManagementObject obj in searcher.Get())
                return obj[property]?.ToString()?.Trim() ?? string.Empty;
        }
        catch { }
        return string.Empty;
    }
}
