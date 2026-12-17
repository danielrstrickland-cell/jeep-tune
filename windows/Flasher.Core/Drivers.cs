using System.Runtime.Versioning;
using Microsoft.Win32;

namespace JeepFlasher.Core;

/// <summary>J2534 cables installed on this PC, from the standard registry list.</summary>
public sealed record Driver(string Name, string Vendor, string Dll, bool SciA, bool SciB)
{
    public bool DllExists => File.Exists(Dll);
    public override string ToString() => Name;

    [SupportedOSPlatform("windows")]
    public static List<Driver> Installed()
    {
        var list = new List<Driver>();
        // A 32-bit program is shown the 32-bit list at the plain path; the second path covers a 64-bit build.
        foreach (string root in new[] { @"SOFTWARE\PassThruSupport.04.04", @"SOFTWARE\WOW6432Node\PassThruSupport.04.04" })
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(root, false);
            if (key == null) continue;
            foreach (string sub in key.GetSubKeyNames())
            {
                using RegistryKey? d = key.OpenSubKey(sub, false);
                if (d?.GetValue("FunctionLibrary") is not string dll || dll.Length == 0) continue;
                if (list.Any(x => string.Equals(x.Dll, dll, StringComparison.OrdinalIgnoreCase))) continue;
                list.Add(new Driver(d.GetValue("Name") as string ?? sub, d.GetValue("Vendor") as string ?? "", dll,
                    Flag(d, "SCI_A_ENGINE"), Flag(d, "SCI_B_ENGINE")));
            }
        }
        return list;
    }

    [SupportedOSPlatform("windows")]
    private static bool Flag(RegistryKey k, string name) => k.GetValue(name) is int i && i != 0;
}
