# RimNetGuard

RimWorld 1.7（Windows）模组安全检查。在所有 mod 加载之前，只读不执行地扫描 mod 的程序文件，自动关掉会做游戏外危险行为的 mod：联网、启动别的程序、注入、开机自启、COM/WMI/PowerShell、内存加载隐藏代码等。

A mod safety guard for RimWorld 1.7 (Windows). Before any mod loads, it statically scans mod assemblies (without loading or running them) and turns off mods that do clearly dangerous things outside the game: networking, launching programs, injection, persistence, COM/WMI/PowerShell, in-memory payloads, and so on.

## 使用

1. 在创意工坊订阅并启用 RimNetGuard。
2. 在“选项 > 模组设置 > RimNetGuard 模组安全检查”里点“一键安装”。普通模式不需要管理员权限。
3. 想要更强的保护，可以在同一页切到进阶模式（需要一次 UAC）：锁定游戏文件夹，并由系统后台监视在 mod 读取密码文件时结束游戏。
4. 不想用了，在同一页点“卸载守卫”，或从开始菜单 / Windows“设置 > 应用”卸载，然后再取消订阅。顺序弄反也能卸载干净。

- 只在有变化时弹一次窗口；信任按 mod ID 加全部程序文件指纹记录，文件一变就要重新确认。
- 卸载后报告、信任列表和 mod 列表备份保留在游戏存档的 `Config\RimNetGuard` 文件夹里，重装时读回。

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
