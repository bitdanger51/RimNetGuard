using System;
using System.Reflection;

namespace ModGuard.Admin
{
    public enum AdminMessage
    {
        GameRunning,
        GameNotFound,
        AdvancedInstalled,
        UpdateCompleted,
        NormalInstalled,
        AdvancedInstalledStatus,
        UpdateQuestion,
        UpdateShortcutName,
        UpdateShortcutDescription,
        GameNotFoundPrompt,
        NormalInstallPrompt,
        ChooseGameFolder,
        MissingGameExe,
        TrustMigration,
        DebuggerAdded,
        SteamLaunchOptions,
    }

    public sealed class AdminProfile
    {
        public static AdminProfile Current { get; set; }

        public Func<string> FindGame { get; set; }
        public Func<AdminMessage, string[], string> Text { get; set; }
        public Func<string, string> ConfigDirFor { get; set; }
        public Func<string, string> ActiveListPath { get; set; }
        public Func<string, int> LanguageFromConfig { get; set; }
        public Action<string, string> SetHook { get; set; }
        public Assembly ManagerAssembly { get; set; }
    }
}
