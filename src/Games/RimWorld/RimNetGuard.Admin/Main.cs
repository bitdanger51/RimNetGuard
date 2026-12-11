using ModGuard;
using ModGuard.Admin;
using RimNetGuard;

namespace RimNetGuard.Admin;

internal static class EntryPoint
{
    public static int Main(string[] args)
    {
        Edition.Current = RimWorldEdition.Create();
        AdminProfile.Current = RimWorldAdminProfile.Create();
        AdminProfile.Current.ManagerAssembly = typeof(EntryPoint).Assembly;
        return ModGuard.Admin.Program.Main(args);
    }
}
