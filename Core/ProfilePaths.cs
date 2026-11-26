using System.IO;

namespace DiskHashWatch
{
    // The desktop app and the PowerShell updater must select the same profile and lock.
    // Keep this file compatible with Add-Type in Windows PowerShell 5.1.
    public static class ProfilePaths
    {
        public const string Product = "DiskHashWatch";
        public const string InstancePrefix = @"Local\" + Product + "-";
        public const string ActivatePrefix = @"Local\" + Product + "-Activate-";

        public static string StateHome(string localAppData)
        {
            return Path.Combine(localAppData, Product);
        }
    }
}
