#!/bin/bash
# Builds the player download: dist/RimNetGuard/ (program + guard/) and dist/RimNetGuard.zip
set -e
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT/src"
dotnet build ModGuard.Shared/ModGuard.Shared.csproj -c Release 2>&1 | grep -E " error |已成功|失败" | sort -u
dotnet build ModGuard.Core/ModGuard.Core.csproj -c Release 2>&1 | grep -E " error |已成功|失败" | sort -u
dotnet build ModGuard.Admin/ModGuard.Admin.csproj -c Release 2>&1 | grep -E " error |已成功|失败" | sort -u
dotnet build Games/RimWorld/RimNetGuard.Guard/RimNetGuard.Guard.csproj -c Release 2>&1 | grep -E " error |已成功|失败" | sort -u
dotnet build Games/RimWorld/RimNetGuard.Hook/RimNetGuard.Hook.csproj -c Release 2>&1 | grep -E " error |已成功|失败" | sort -u
dotnet build Games/RimWorld/RimNetGuard.Ui/RimNetGuard.Ui.csproj -c Release 2>&1 | grep -E " error |已成功|失败" | sort -u
dotnet build Games/RimWorld/RimNetGuard.Mod/RimNetGuard.Mod.csproj -c Release 2>&1 | grep -E " error |已成功|失败" | sort -u
dotnet build Games/RimWorld/RimNetGuard.Admin/RimNetGuard.Admin.csproj -c Release 2>&1 | grep -E " error |已成功|失败" | sort -u
D=$ROOT/dist
rm -rf $D/RimNetGuard $D/RimNetGuard.zip && mkdir -p $D/RimNetGuard/guard
cp -r Games/RimWorld/RimNetGuard.Admin/bin/Release/net48/. $D/RimNetGuard/
cp -r Games/RimWorld/RimNetGuard.Guard/bin/Release/net10.0/. $D/RimNetGuard/guard/
find $D/RimNetGuard -name "*.pdb" -delete
printf '%s\r\n' "RimNetGuard 模组安全检查" "" \
  "安装：双击 RimNetGuard.Admin.exe，点“安装（普通模式）”。不用管理员权限。" \
  "想要更强的保护，点“安装进阶模式”，在弹出的 Windows 确认窗口点“是”。" \
  "以后想查看、切换模式或卸载，在开始菜单里找“RimNetGuard 模组安全检查”。" \
  "也可以在 Windows 的“设置 > 应用”里卸载。" > $D/RimNetGuard/使用说明.txt
cd $D && powershell -NoProfile -Command "Compress-Archive -Path RimNetGuard -DestinationPath RimNetGuard.zip -Force"
ls -la $D; du -sh $D/RimNetGuard
# Workshop mod: dist/RimNetGuard-Mod/RimNetGuard (About, the install page, and the same program + guard under Installer/)
M=$D/RimNetGuard-Mod/RimNetGuard
rm -rf $D/RimNetGuard-Mod && mkdir -p $M/Assemblies $M/Installer
cp -r $ROOT/src/Games/RimWorld/RimNetGuard.Mod/About $M/
cp $ROOT/src/Games/RimWorld/RimNetGuard.Mod/bin/Release/net10.0/RimNetGuard.Mod.dll $M/Assemblies/
cp -r $D/RimNetGuard/. $M/Installer/
rm -f $M/Installer/使用说明.txt
du -sh $M
bash "$ROOT/admintest/checksums.sh" "$M" "$D/checksums.txt"
cd $D/RimNetGuard-Mod && powershell -NoProfile -Command "Compress-Archive -Path RimNetGuard -DestinationPath ../RimNetGuard-Mod.zip -Force"
