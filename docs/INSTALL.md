# RimNetGuard 手动安装说明（不走创意工坊）

中文 · [English](INSTALL.en.md)

> **能用创意工坊的话，直接订阅更省事：** 打开 [创意工坊页面](https://steamcommunity.com/sharedfiles/filedetails/?id=3854384593)，点"订阅"，然后直接跳到下面的 **第 5 步**。
> 这份说明是给没法用创意工坊、或者想从 GitHub 下载的玩家看的。

**适用：** Windows 版 RimWorld 1.7。整个过程大约 5 分钟，不需要管理员权限。

---

## 第 1 步：打开 GitHub 页面，进入"Releases"

打开 <https://github.com/bitdanger51/RimNetGuard>，在页面**右侧**找到 **Releases**，点下面带绿色 **Latest** 标记的版本（图中 ①）。

![第 1 步：点右侧 Releases 下的最新版本](images/step1-releases.png)

---

## 第 2 步：下载 `RimNetGuard-Mod.zip`

在 **Assets** 下面点 **RimNetGuard-Mod.zip**（图中 ①），浏览器会把它下载到"下载"文件夹。

![第 2 步：点 RimNetGuard-Mod.zip 下载](images/step2-download.png)

注意：
- **只下载 `RimNetGuard-Mod.zip`。** 下面的 `Source code` 是源代码，不能直接当 mod 用。
- `checksums.txt` 是给想核对文件有没有被篡改的玩家用的，不核对也可以不下。核对方法见 [README 的"文件校验"](https://github.com/bitdanger51/RimNetGuard#文件校验-verify-files)。

---

## 第 3 步：找到游戏的 `Mods` 文件夹

1. 打开 Steam，进入"库"。
2. 右键 **RimWorld** → **管理** → **浏览本地文件**。
3. 弹出的文件夹里有一个 **Mods** 文件夹，双击打开它。窗口先别关，下一步要用。

常见的位置是 `C:\Program Files (x86)\Steam\steamapps\common\RimWorld\Mods`，如果 Steam 装在别的盘，就在那个盘的 `SteamLibrary\steamapps\common\RimWorld\Mods`。

---

## 第 4 步：把 `RimNetGuard` 文件夹放进 `Mods`

用解压软件（图里是 Bandizip，7-Zip、WinRAR、Windows 自带的都可以）打开刚下载的压缩包。先确认里面的样子和图里一样：

- ① 最外层是一个叫 **RimNetGuard** 的文件夹；
- ② 点开它，里面是 **About**、**Assemblies**、**Installer** 三个文件夹。

![第 4 步：压缩包里的 RimNetGuard 文件夹，以及解压按钮](images/step3-zip.png)

然后二选一：

- **方法 A（最简单，推荐）：** 用鼠标按住 ① 这个 **RimNetGuard** 文件夹，直接**拖进**第 3 步打开的 `Mods` 窗口里，松手。
- **方法 B：** 点 ③ **解压**，目标文件夹选第 3 步的 `Mods` 文件夹。如果解压窗口里有"解压到以压缩包命名的子文件夹"之类的选项，**取消勾选**，否则会多套一层文件夹。

### 放完后检查一下（最重要）

在 `Mods` 里双击 **RimNetGuard**，应该**直接**看到 `About`、`Assemblies`、`Installer` 三个文件夹。也就是说，下面这个文件必须存在：

```
RimWorld\Mods\RimNetGuard\About\About.xml
```

| 你看到的 | 对不对 | 怎么改 |
|---|---|---|
| `Mods\RimNetGuard\About\...` | ✔ 正确 | 不用改 |
| `Mods\RimNetGuard-Mod\RimNetGuard\About\...` | ✘ 多了一层 | 把里面的 `RimNetGuard` 文件夹拖到 `Mods` 里，再删掉空的 `RimNetGuard-Mod` |
| `Mods\RimNetGuard\RimNetGuard\About\...` | ✘ 多了一层 | 同上，把里面那层拖出来 |
| `Mods` 里直接出现 `About`、`Assemblies`、`Installer` | ✘ 少了一层 | 在 `Mods` 里新建文件夹 `RimNetGuard`，把这三个文件夹拖进去 |

> **游戏里找不到这个 mod，99% 是这里层数不对。**
> 另外，**已经订阅了创意工坊版本的，不要再手动装一份**：两份的 mod ID 一样，游戏只会显示其中一份。

---

## 第 5 步：在游戏里启用 mod

1. 打开 RimWorld，在主菜单点 **模组**。
2. 在左边"未启用"的列表里找到 **RimNetGuard Mod Safety Check**（可以在搜索框里输入 `rimnet`），点一下把它启用。放在列表的什么位置都可以。
3. 启用以后，它会出现在 **已启用（Active）** 列表里，像下图 ① 这样。
4. 关闭模组窗口。游戏提示需要重启时，按提示重启。

![第 5 步：RimNetGuard 出现在已启用列表里](images/step5-enabled.png)

---

## 第 6 步：一键安装守卫（不做这一步就没有保护）

**只启用 mod 是没有用的**，它这时只是个普通 mod，什么都不检查。

1. 在主菜单点 **选项** → **模组设置** → **RimNetGuard 模组安全检查**。
2. 页面上写着 ① **"守卫还没有开始工作"**，下面列出了安装会做哪些事。
3. 点右下角的 ② **一键安装**。
4. 弹出"装好了。重启游戏以后，守卫就会开始检查 mod。现在重启游戏吗？"时，点 **确定**。

![第 6 步：模组设置里的一键安装页面](images/step6-install.png)

安装不需要管理员权限，不会弹 Windows 的确认窗口。装好以后，这一页会变成守卫的检查结果页面。

---

## 第 7 步：第一次检查

重启后，守卫会在所有 mod 之前先检查一遍。第一次会比平时久一点（mod 多的话可能要一两分钟），以后只多几秒。

如果有 mod 被关掉，进入主菜单时会弹出下面这样的窗口：

![第 7 步：第一次检查后弹出的窗口](images/step7-first-check.png)

- ① **顶部的黄字**告诉你这次关掉了几个 mod。依赖它们的 mod 也会一起关掉，否则游戏会报错。
- ② 每个被关掉的 mod 下面都写了原因（比如"会连接网络"），有两个按钮：
  - **保持关闭**：默认选中，拿不准就保持这个。
  - **重新打开**：你认识这个 mod、知道它为什么要联网（比如在线翻译、联机 mod），确实需要它时再点。依赖它的 mod 也会一起回来。
- 窗口下面的"照常加载、可以留意一下的 mod"只是提醒，这些 mod 没有被关掉，不用管。
- ③ 选完点 **关闭**。不想改的话，直接点关闭就行。你的选择在**下次重启游戏后**生效。

以后想再看或改主意，都在 **选项 → 模组设置 → RimNetGuard 模组安全检查** 里，那里还可以点"信任它"。新的信任需要在桌面弹出的确认窗口里点"是"才生效。

信任会被记住，之后只有出现变化时（比如新关掉了 mod）才会再弹窗。

到这里就装好了。

---

## 以后怎么办

- **更新：** 手动安装不会自动更新。出新版本时，关掉游戏，删掉 `Mods\RimNetGuard`，再按第 1～4 步放入新版。
- **卸载：** 先在 **模组设置 → RimNetGuard 模组安全检查** 里点"卸载守卫"（或在开始菜单、Windows"设置 > 应用"里卸载），**然后**再删掉 `Mods\RimNetGuard` 文件夹。详见 [卸载说明](UNINSTALL.md)。
- **顺序弄反了也没关系：** 先删了文件夹，游戏照样能打开，守卫照样可以在开始菜单或"设置 > 应用"里卸载。

## 还是找不到？

1. 再检查一遍第 4 步的路径，`About.xml` 必须在 `Mods\RimNetGuard\About\` 里。
2. 确认没有同时订阅创意工坊版本，`Mods` 里也没有第二份 RimNetGuard。
3. 确认游戏是 1.7 版（主菜单右下角有版本号）。
4. 还不行，到 [GitHub Issues](https://github.com/bitdanger51/RimNetGuard/issues) 发帖，附上 `Mods\RimNetGuard` 文件夹里面的截图。
