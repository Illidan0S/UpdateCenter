using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

internal static class SetupRestartProbe
{
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int informationClass, out int value, int size, out int returned);

    private static int Main(string[] args)
    {
        if (args.Length != 1 || args[0] != "--after-setup") return 2;
        using (var identity = WindowsIdentity.GetCurrent())
        using (var process = Process.GetCurrentProcess())
        {
            int elevation;
            int returned;
            if (!GetTokenInformation(identity.Token, 20, out elevation, sizeof(int), out returned) ||
                returned != sizeof(int) || elevation != 0 || process.SessionId == 0) return 3;
            string[] result = { identity.User.Value, process.SessionId.ToString(), "not elevated" };
            File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "child-result.txt"), result);
            return 0;
        }
    }
}
