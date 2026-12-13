# RimNetGuard

RimWorld 1.7（Windows）模组安全检查 · Mod safety check for RimWorld 1.7 (Windows) · Проверка безопасности модов · Mod安全チェック

[中文](#中文) · [English](#english) · [Русский](#русский) · [日本語](#日本語)

**安装说明 Install guide:** [中文](docs/INSTALL.md) · [English](docs/INSTALL.en.md)  
**卸载说明 Uninstall guide:** [中文](docs/UNINSTALL.md) · [English](docs/UNINSTALL.en.md)

## 中文

### 背景

从 1.7 开始，RimWorld 运行在 .NET 上。mod 带的程序文件（DLL）和游戏本身权限完全一样：能联网、能运行别的程序、能读写你电脑上的文件。创意工坊不会审查 mod 的代码，一个做坏事的 mod 从外表上和正常 mod 看不出区别。

RimNetGuard 的思路很简单：游戏 mod 只需要改游戏，不需要做游戏以外的事。守卫在所有 mod 加载之前先运行，检查每个 mod 的程序文件，把会做游戏以外危险事情的 mod 关掉。

### 会关掉哪些 mod（普通模式）

- 会连接网络
- 会在游戏外运行别的程序，或往别的程序里注入代码
- 会加载藏起来的程序，或藏着别的程序
- 会联网并在运行时生成新代码
- 会让程序开机自动运行，或往系统文件夹里写东西
- 会改动你的创意工坊订阅
- 会调用 COM、WMI、PowerShell 这类系统接口
- 冒充官方内容，或和别的 mod 用了一样的身份

其他可疑但不明显危险的行为只列在页面上，不会关掉 mod。

### 怎么检查

- 只读取文件内容，被检查的程序不会被加载或运行。
- 只检查你启用的 mod，以及这一版游戏实际会加载的文件夹。
- 结果会缓存，平时只多几秒，第一次会久一点。
- 关掉 mod 之前会备份模组列表（保留最近 20 份）。
- 游戏运行时不能再启动别的程序。你信任的 mod 要打开网页、文件夹或文档时，由守卫在游戏外代为打开。

### 使用方法

1. 订阅并启用这个 mod。只启用的话，它只是个普通 mod，什么都不检查。
2. 在“选项 > 模组设置 > RimNetGuard 模组安全检查”里点“一键安装”，然后重启游戏。不需要管理员权限。
3. 之后每次打开游戏，守卫都会先检查。只有出现变化时才弹一次窗口，比如这次新关掉了 mod，或者你刚信任了某个 mod。
4. 被关掉的 mod 都列在这个页面里，写明原因。确定没问题的，可以点“重新打开”或“信任它”。

### 信任

信任按“mod ID + 全部程序文件的指纹”记录。mod 更新或程序文件有任何变化，之前的信任就失效，守卫会重新检查。新的信任要在桌面弹出的确认窗口里点“是”才生效，防止 mod 偷偷给自己加信任。

### 两种模式

- 普通模式（推荐）：只关明显危险的 mod，不需要管理员权限，基本不打扰你。
- 进阶模式（需要点一次 Windows 的确认）：所有可疑的 mod 都先关掉，由你决定；很多 mod 依赖的库会单独问你信不信任。游戏文件夹会被锁定，mod 和其他程序都改不了游戏文件和守卫的启动设置。系统后台监视会在游戏运行时盯着：如果有 mod 读取浏览器密码、Steam/Discord/Telegram 登录信息、加密货币钱包、Windows 保存的密码或服务器登录信息，立刻结束游戏。Steam 更新 RimWorld 之前，要先在页面上点“允许 Steam 更新”。

### 更新和卸载

- 这个 mod 在创意工坊更新后，关掉游戏时守卫会自动更新自己。Steam 更新游戏把启动设置改回去时，下次登录 Windows 会自动补上，游戏里也会提示修复。
- 不想用了：在同一页点“卸载守卫”，或在开始菜单、Windows“设置 > 应用”里卸载，然后再取消订阅。守卫的文件、启动设置和系统入口都会删干净。
- 会保留的：存档 Config 文件夹里的 RimNetGuard 文件夹（报告、信任列表、模组列表备份），重新安装时会读回；被关掉的 mod 保持关闭。
- 顺序弄反也没关系：先取消订阅、手动删了守卫文件夹、先卸载或移动了游戏，游戏照样能打开，守卫照样能卸载干净。

### 隐私

守卫不联网，不上传任何东西，所有检查和记录都留在你自己的电脑上。

### 局限

- 静态检查不能保证发现所有恶意代码。它是额外的一层保护，不能代替杀毒软件。
- 普通模式会关掉所有联网的 mod，包括正常的在线翻译、联机类 mod，需要的话自己重新打开。
- 只支持 RimWorld 1.7 的 Windows 版。

## English

### Background

Since 1.7, RimWorld runs on .NET, and the program files (DLLs) that mods ship run with exactly the same rights as the game: they can connect to the internet, start other programs, and read or change files on your computer. The Steam Workshop does not review mod code, so a harmful mod looks just like any other.

RimNetGuard starts from a simple idea: a game mod only needs to change the game, not do things outside it. The guard runs before any mod loads, checks every mod's program files, and turns off mods that would do dangerous things outside the game.

### What it turns off (Normal mode)

- Connecting to the internet
- Starting other programs, or injecting code into them
- Loading hidden programs, or carrying hidden programs
- Connecting to the internet and generating new code while running
- Making programs start with Windows, or writing into system folders
- Changing your Workshop subscriptions
- Using system interfaces such as COM, WMI or PowerShell
- Impersonating official content, or using the same ID as another mod

Other suspicious but not clearly dangerous behaviour is only listed on the page.

### How it checks

- It only reads the files. Checked programs are never loaded or run.
- It checks only enabled mods, and only the folders this game version actually loads.
- Results are cached: a normal launch takes a few seconds longer; the first one takes longer.
- Your mod list is backed up before anything is turned off (the last 20 backups are kept).
- While the game runs, it can't start other programs. When a mod you trust wants to open a web page, folder or document, the guard opens it from outside the game.

### How to use

1. Subscribe to and enable this mod. On its own it is an ordinary mod and checks nothing.
2. Go to Options > Mod Settings > RimNetGuard Mod Safety Check, click "Install now" and restart the game. No administrator rights needed.
3. From then on the guard checks every launch. It only pops up when something changed, for example it turned off a new mod or you just trusted one.
4. Every mod it turned off is listed on that page with the reason. If you are sure a mod is fine, click "Turn back on" or "Trust".

### Trust

Trust is recorded as the mod's ID plus fingerprints of all its program files. If the mod updates or any program file changes, the trust expires and the guard checks it again. New trust only takes effect after you click "Yes" in a confirmation window on the desktop, so a mod can't quietly trust itself.

### Two modes

- Normal mode (recommended): turns off only clearly dangerous mods. No administrator rights; it rarely interrupts you.
- Advanced mode (one Windows confirmation): every suspicious mod is turned off until you decide, and libraries that many mods depend on ask for your trust separately. The game folder is locked, so neither mods nor other programs can change game files or the guard's startup setting. A system background monitor ends the game immediately if a mod reads browser passwords, Steam/Discord/Telegram sign-in data, crypto wallets, passwords saved by Windows, or server logins. Before Steam updates RimWorld, click "Allow Steam update" on the page.

### Updates and uninstalling

- When this mod updates on the Workshop, the guard updates itself after you close the game. If a Steam game update resets the startup setting, it is restored at the next Windows sign-in, and the game also offers to repair it.
- To stop using it, click "Uninstall guard" on the same page, or uninstall it from the Start menu or Windows Settings > Apps, then unsubscribe. The guard's files, startup setting and system entries are all removed.
- Kept: the RimNetGuard folder in your save Config folder (reports, trust list, mod list backups), which is read back if you reinstall. Mods it turned off stay off.
- Wrong order is fine too: if you unsubscribe first, delete the guard folder by hand, or uninstall or move the game, the game still starts and the guard still uninstalls cleanly.

### Privacy

The guard never connects to the internet and uploads nothing. All checks and records stay on your computer.

### Limits

- Static checks can't promise to catch every piece of malicious code. This is an extra layer of protection, not a replacement for antivirus software.
- Normal mode turns off every mod that connects to the internet, including legitimate online translation or multiplayer mods. Turn them back on yourself if you need them.
- Windows version of RimWorld 1.7 only.

## Русский

С версии 1.7 RimWorld работает на .NET, и DLL модов имеют те же права, что и сама игра: могут выходить в интернет, запускать программы и читать ваши файлы. Мастерская Steam не проверяет код модов. RimNetGuard запускается раньше всех модов, читает их программные файлы (не запуская их) и отключает моды, которые делают опасные вещи вне игры: выход в интернет, запуск других программ или внедрение в них, скрытые программы, автозапуск, запись в системные папки, изменение подписок Мастерской, COM/WMI/PowerShell, подделку официального контента.

Одной подписки и включения мода недостаточно, чтобы запустить защиту. Нажмите «Установить» в разделе «Настройки > Настройки модов > RimNetGuard — проверка безопасности модов» и перезапустите игру. Права администратора не нужны. Окно появляется только при изменениях. Отключённые моды перечислены на этой странице с причиной; их можно «Включить снова» или «Доверять». Доверие привязано к отпечаткам всех программных файлов мода и сбрасывается при его обновлении.

Расширенный режим (одно подтверждение Windows) отключает все подозрительные моды до вашего решения, блокирует папку игры и сразу завершает игру, если мод читает пароли браузера, данные входа Steam/Discord/Telegram или криптокошельки.

Удаление: «Удалить защитник» на той же странице, затем отписка. Отчёты и список доверия остаются в папке Config. Защитник не выходит в интернет и ничего не отправляет. Это дополнительная защита, а не замена антивирусу. Поддерживается только версия RimWorld 1.7 для Windows.

## 日本語

RimWorld 1.7から、ゲームは.NET上で動き、ModのDLLはゲーム本体と同じ権限を持ちます。インターネット接続、別のプログラムの実行、PC上のファイルの読み書きができます。Steamワークショップはコードを審査しません。RimNetGuardはすべてのModより先に起動し、各Modのプログラムファイルを実行せずに読み取り、ゲーム外で危険なことをするModを無効にします：インターネット接続、別のプログラムの実行や注入、隠しプログラム、自動起動、システムフォルダーへの書き込み、ワークショップ登録の変更、COM/WMI/PowerShell、公式コンテンツのなりすまし。

このModを登録して有効にするだけではGuardは動作しません。「オプション > Mod設定 > RimNetGuard Mod安全チェック」で「今すぐインストール」をクリックし、ゲームを再起動してください。管理者権限は不要です。ウィンドウは変化があったときだけ表示されます。無効にされたModは理由とともにページに表示され、「再び有効にする」または「信頼する」を選べます。信頼はModの全プログラムファイルの指紋に結び付き、Modが更新されると解除されます。

拡張モード（Windowsの確認が1回必要）では、疑わしいModをすべて無効にし、ゲームフォルダーをロックし、Modがブラウザーのパスワード、Steam/Discord/Telegramのログイン情報、暗号資産ウォレットを読み取るとすぐにゲームを終了します。

アンインストール：同じページの「Guardをアンインストール」をクリックしてから登録を解除します。レポートと信頼リストはConfigフォルダーに残ります。Guardはインターネットに接続せず、何も送信しません。ウイルス対策ソフトの代わりではなく、追加の保護です。Windows版RimWorld 1.7のみ対応しています。

## 文件校验 Verify files

每个 [Release](https://github.com/bitdanger51/RimNetGuard/releases) 都附有 `checksums.txt`，列出创意工坊 mod 里每个程序文件的 SHA-256 和 MD5（以 SHA-256 为准，MD5 只作方便对照）。About 文件夹里只有文字和图片，不在清单里。

Every [release](https://github.com/bitdanger51/RimNetGuard/releases) has a `checksums.txt` with the SHA-256 and MD5 of every program file in the Workshop mod (rely on SHA-256; MD5 is only for convenience). The About folder only holds text and images and is not listed.

**一键核对 / One-step check**：在 PowerShell 里进入 mod 文件夹（创意工坊版在 `steamapps\workshop\content\294100\3854384593`），运行下面这行。输出 `ALL OK` 表示和最新版完全一致；`MISMATCH` 后面是对不上的文件。
Open PowerShell in the mod folder (Workshop copy: `steamapps\workshop\content\294100\3854384593`) and run the line below. `ALL OK` means every file matches the latest release; `MISMATCH` lists the files that differ.

```powershell
$c=(New-Object Net.WebClient).DownloadString('https://github.com/bitdanger51/RimNetGuard/releases/latest/download/checksums.txt'); $bad=@($c -split "`n" | ?{$_ -match '^[0-9a-f]{64}'} | ?{ $h,$m,$f=$_.Trim() -split '\s+',3; (Get-FileHash -LiteralPath $f).Hash -ne $h }); if($bad.Count){'MISMATCH: '+($bad -join '; ')}else{'ALL OK'}
```

**手动核对单个文件 / Check one file by hand**：

```powershell
Get-FileHash Installer\guard\RimNetGuard.dll              # SHA-256
certutil -hashfile Installer\guard\RimNetGuard.dll MD5    # MD5
```

如果 Steam 刚更新了这个 mod 而 Release 还没跟上（或反过来），会对不上；请对照同一版本的 Release。
A mismatch can also mean the Workshop item and the latest release are different versions; compare with the release of the same version.

## 结构

| 目录 | 内容 |
|---|---|
| `src/ModGuard.Shared` | 通用：产品设置、语言、信任请求格式（netstandard2.0） |
| `src/ModGuard.Core` | 通用：扫描规则、判定、游戏内保护、内存检查（.NET 10，运行在游戏进程里） |
| `src/ModGuard.Admin` | 通用：安装、卸载、模式切换、文件夹锁定、系统后台监视（.NET Framework 4.8） |
| `src/Games/RimWorld/` | RimWorld 适配：路径、mod 列表、启动入口、游戏内页面、创意工坊 mod、离线检查工具 |

支持新游戏时，在 `src/Games/` 下新写一份适配，实现 `ModGuard.Core/IGame.cs` 里的接口。

## 编译

需要 .NET 10 SDK 和已安装的 RimWorld 1.7（游戏内页面要引用游戏的程序集）。游戏不在默认位置时，用 `-p:GameDir=<游戏文件夹>` 指定。

```bash
bash admintest/package.sh   # 编译全部项目，输出到 dist/
```

## 协议 License

MIT，见 [LICENSE](LICENSE)。
