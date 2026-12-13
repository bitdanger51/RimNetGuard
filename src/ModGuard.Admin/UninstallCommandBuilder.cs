namespace ModGuard.Admin
{
    internal static class UninstallCommandBuilder
    {
        internal static string Build(string localAppPath, string runKey, string productName, string shortcutPath, string appsKey) =>
            "cmd.exe /d /s /c \"if exist \"" + localAppPath + "\" (\"" + localAppPath +
            "\" remove) else (reg delete \"HKCU\\" + runKey + "\" /v \"" + productName +
            "\" /f >nul 2>&1 & del /f /q \"" + shortcutPath +
            "\" >nul 2>&1 & reg delete \"HKCU\\" + appsKey + "\" /f >nul 2>&1)\"";
    }
}
