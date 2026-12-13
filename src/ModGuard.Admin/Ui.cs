using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using ModGuard;

namespace ModGuard.Admin
{
    // The window players get when they double-click the program: which mode protects the game, and the few things they
    // may want to do. It runs as the player; only advanced-mode buttons bring up the Windows prompt.
    static class Ui
    {
        public static int Run()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var f = new MainForm()) Application.Run(f);
            return 0;
        }
    }

    sealed class MainForm : Form
    {
        readonly Label info = new Label { Dock = DockStyle.Fill };
        readonly FlowLayoutPanel buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8),
        };
        string game;

        static string Advanced => Lang.T("进阶模式：另外锁定游戏文件夹，并在 mod 偷读浏览器密码、Steam 登录信息时立刻结束游戏。" +
                                         "开启时要点一次 Windows 确认，以后 Steam 更新游戏时也要允许一次。",
            "Advanced mode: Also locks the game folder and ends the game if a mod reads browser passwords or Steam sign-in details. " +
            "You must approve it once in Windows to turn it on, and again to update the game through Steam.",
            "Расширенный режим: блокирует папку игры и завершает игру, если мод читает пароли браузера или данные входа Steam. " +
            "Для включения нужно один раз подтвердить действие в Windows. Для обновления игры через Steam потребуется ещё одно подтверждение.",
            "進階モード：ゲームフォルダーもロックし、ModがブラウザーのパスワードやSteamのログイン情報を読み取るとゲームを終了します。 " +
            "有効にするにはWindowsで一度確認が必要です。Steamでゲームを更新するときにも確認が必要です。");

        static string AdvancedDetails => Lang.T("锁定游戏文件夹，并在 mod 偷读浏览器密码、Steam 登录信息时立刻结束游戏。" +
                                                "开启时要点一次 Windows 确认，以后 Steam 更新游戏时也要允许一次。",
            "Locks the game folder and ends the game if a mod reads browser passwords or Steam sign-in details. " +
            "You must approve it once in Windows to turn it on, and again to update the game through Steam.",
            "Блокирует папку игры и завершает игру, если мод читает пароли браузера или данные входа Steam. " +
            "Для включения нужно один раз подтвердить действие в Windows. Для обновления игры через Steam потребуется ещё одно подтверждение.",
            "ゲームフォルダーもロックし、ModがブラウザーのパスワードやSteamのログイン情報を読み取るとゲームを終了します。 " +
            "有効にするにはWindowsで一度確認が必要です。Steamでゲームを更新するときにも確認が必要です。");

        public MainForm()
        {
            Text = Program.Title;
            Font = new Font("Microsoft YaHei UI", 10f);
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(640, 380);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(20, 16, 20, 0) };
            body.Controls.Add(info);
            Controls.Add(body);
            Controls.Add(buttons);
            Reload();
        }

        void Add(string text, Func<bool> action)
        {
            var b = new Button { Text = text, AutoSize = true, Padding = new Padding(10, 3, 10, 3), Margin = new Padding(6) };
            b.Click += (s, e) =>
            {
                bool close = false;
                Enabled = false;
                UseWaitCursor = true;
                try { close = action(); }
                catch (Exception ex) { Program.Fail(ex); }
                finally { UseWaitCursor = false; Enabled = true; }
                if (close) Close(); else Reload();
            };
            buttons.Controls.Add(b);
        }

        bool Elevate(string args)
        {
            var code = Program.RunElevated(args, true);
            if (code == Program.Cancelled) NoAdmin();
            return code == 0;
        }

        void NoAdmin() => MessageBox.Show(this, Lang.T("没有得到管理员权限，什么都没有改。", "Administrator permission was not granted. Nothing was changed.",
            "Права администратора не предоставлены. Ничего не изменено.", "管理者権限が許可されなかったため、変更はありません。"), Text);

        static string Q(string s) => Program.Quote(s);

        void Reload()
        {
            buttons.Controls.Clear();
            Add(Lang.T("关闭", "Close", "Закрыть", "閉じる"), () => true);
            var s = Program.ReadState();
            var normal = s == null ? Program.ReadNormal() : null;
            var packaged = Program.PackagedGuard;
            if (s == null && normal == null)
            {
                game = game ?? Program.TryFindGame();
                if (packaged == null)
                    info.Text = Lang.T("守卫还没有装。\n\n这个文件夹里缺少守卫文件。请把下载的压缩包完整解压，再打开里面的程序。",
                        "The guard is not installed.\n\nThe guard files are missing from this folder. Extract the entire downloaded archive, then open the program inside.",
                        "Защитник не установлен.\n\nВ этой папке нет его файлов. Распакуйте весь скачанный архив и запустите программу из него.",
                        "Guardはインストールされていません。\n\nこのフォルダーにGuardのファイルがありません。ダウンロードした圧縮ファイルをすべて展開し、中のプログラムを起動してください。");
                else if (game == null)
                    info.Text = Program.Text(AdminMessage.GameNotFoundPrompt);
                else
                    info.Text = Program.Text(AdminMessage.NormalInstallPrompt, game, Advanced);
                if (packaged != null && game != null)
                {
                    Add(Lang.T("安装（普通模式）", "Install (normal mode)", "Установить (обычный режим)", "インストール（通常モード）"), () => { Program.Setup(game, packaged); return false; });
                    Add(Lang.T("安装进阶模式", "Install advanced mode", "Установить расширенный режим", "進階モードをインストール"), () => { Elevate($"install --game {Q(game)} --from {Q(packaged)}"); return false; });
                }
                Add(Lang.T("选择游戏文件夹", "Choose game folder", "Выбрать папку игры", "ゲームフォルダーを選択"), Pick);
            }
            else if (s == null)
            {
                info.Text = Program.Text(AdminMessage.NormalInstalled, normal, AdvancedDetails);
                Add(Lang.T("开启进阶保护", "Turn on advanced mode", "Включить расширенный режим", "進階モードを有効にする"), () => { Elevate($"install --game {Q(normal)} --from {Q(packaged ?? Program.LocalGuardDir)}"); return false; });
                if (packaged != null) Add(Lang.T("更新守卫", "Update guard", "Обновить защитник", "Guardを更新"), () => { Program.Setup(normal, packaged); return false; });
                Add(Lang.T("卸载", "Uninstall", "Удалить", "アンインストール"), () => Program.Remove(normal) == 0);
            }
            else
            {
                info.Text = Program.Text(AdminMessage.AdvancedInstalledStatus, s.Game, s.Locked ? "1" : "0");
                if (packaged != null) Add(Lang.T("更新守卫", "Update guard", "Обновить защитник", "Guardを更新"), () => { Elevate($"install --game {Q(s.Game)} --from {Q(packaged)}"); return false; });
                if (s.Locked) Add(Lang.T("允许 Steam 更新", "Allow Steam update", "Разрешить обновление Steam", "Steamの更新を許可"), () => { if (Program.StartUpdate() == Program.Cancelled) NoAdmin(); return false; });
                Add(Lang.T("改回普通模式", "Switch to normal mode", "Вернуться к обычному режиму", "通常モードに戻す"), () =>
                {
                    if (Program.RunElevated("downgrade", false) != Program.Cancelled) return true;
                    NoAdmin();
                    return false;
                });
                Add(Lang.T("卸载", "Uninstall", "Удалить", "アンインストール"), () => Elevate("uninstall"));
            }
        }

        bool Pick()
        {
            using (var d = new FolderBrowserDialog { Description = Program.Text(AdminMessage.ChooseGameFolder) })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return false;
                if (File.Exists(Path.Combine(d.SelectedPath, Edition.Current.GameExeName))) game = d.SelectedPath;
                else MessageBox.Show(this, Program.Text(AdminMessage.MissingGameExe), Text);
            }
            return false;
        }
    }
}
