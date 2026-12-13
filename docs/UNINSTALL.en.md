# RimNetGuard uninstall guide

[中文](UNINSTALL.md) · English

**In short: first choose "Uninstall guard" in the game, then unsubscribe (or delete the mod folder).** Doing it in the wrong order is fine too. See "[If you did things in a different order](#if-you-did-things-in-a-different-order)".

> Unsubscribing alone does not remove the guard. The guard is installed in your user folder and runs before every mod, without needing the mod folder. So first remove the guard itself with one of the methods below.

The screenshot shows the Chinese interface. The button names in the text are the ones you see in the English interface.

---

## Step 1: Uninstall the guard (pick any one method)

### Method A: In the game (recommended)

1. Open the game and go to **Options → Mod Settings → RimNetGuard Mod Safety Check**.
2. Scroll to the bottom of the page, to the **Protection mode** section.
3. Choose **Uninstall guard** (② in the picture).

![Choose "Uninstall guard" under "Protection mode"](images/uninstall-button.png)

- ① is the mode you are using now (the ticked one). **You do not need to switch back to normal mode first.** Advanced mode can be uninstalled directly.
- If you cannot see "Uninstall guard", you probably clicked the other mode without switching. Click the ticked mode again and the button comes back.

After you click it:

1. The game asks you to confirm. Choose **OK**. Unsaved progress is lost, so **save first**.
2. The game closes by itself.
3. A window on the desktop asks "Are you sure you want to uninstall?". Choose **Yes**. This second question stops a mod from pressing uninstall on your behalf.
   - In **advanced mode**, Windows also asks "Do you want to allow this app to make changes to your device?". Choose **Yes**.
4. When you see "The guard was uninstalled", you are done.

### Method B: From the Start menu

Open the Start menu, find **RimNetGuard Mod Safety Check**, and choose **Uninstall** in the window that opens.

### Method C: From Windows Settings

Open **Settings → Apps → Installed apps** ("Apps & features" on Windows 10), find **RimNetGuard Mod Safety Check**, and choose **Uninstall**.

> Methods B and C need the game to be closed. If it is open, you are asked to close it first.

---

## Step 2: Unsubscribe or delete the mod

- **From the Workshop:** choose "Unsubscribe" on the Steam Workshop page.
- **Installed by hand:** delete the `RimWorld\Mods\RimNetGuard` folder.

That's everything.

---

## What is removed and what stays

| | What |
|---|---|
| **Removed** | The guard in your user folder (`%LOCALAPPDATA%\RimNetGuard`); the startup file `RimNetGuard.Hook.dll` in the game folder; the line the guard added to the game's startup settings (`RimWorld.runtimeconfig.json`); the Start menu and "Settings > Apps" entries; the check that runs when you sign in to Windows |
| **Also removed in advanced mode** | `C:\ProgramData\RimNetGuard` (including quarantined files); the background monitor task. The game folder gets its original permissions back |
| **Kept** | The `RimNetGuard` folder in the game's Config folder: reports, trust list and mod list backups. A later reinstall reads them back. Delete it if you don't need it |
| **Not changed** | Mods the guard turned off **stay off**. They are not turned back on automatically |

The Config folder is `%USERPROFILE%\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Config`. Paste this into the File Explorer address bar and press Enter to open it.

### Turning mods back on

- Tick the mods you want again in the game's **Mods** list.
- If you don't remember which ones were turned off, open `RimNetGuard\report.txt` in the Config folder above. It lists the mods the guard turned off and why.
- To go back to your whole mod list from before the guard turned mods off: `RimNetGuard\backups` has copies of the mod list (`ModsConfig…xml`). Close the game, copy the one you want into the Config folder and rename it to `ModsConfig.xml`, replacing the existing file. Save a copy of the old `ModsConfig.xml` first.

---

## If you did things in a different order

| What you did | What happens | What to do |
|---|---|---|
| Unsubscribed or deleted the mod folder before uninstalling the guard | The guard keeps running and its page is still in the game | Uninstall with any method in step 1 |
| Deleted `%LOCALAPPDATA%\RimNetGuard` by hand | The game opens normally and says once that the guard files were not found and the startup setting was removed | Use method C. It also removes the remaining entries. If you are still subscribed, you can choose **Clean up leftovers** on the mod's page instead |
| Antivirus moved some of the guard files | The game says the guard files are incomplete. "Yes" continues without protection, "No" exits | After continuing, choose **Uninstall guard** on the mod's page, or **Install now** to repair it |
| Uninstalled or deleted the game first | The uninstaller skips the missing game folder | Uninstall as usual with method B or C |
| Moved the game to another library or drive | The guard follows the new location | Uninstall as usual |
| Started uninstalling, then chose "No" on the desktop or Windows prompt | Nothing is removed; the guard is still installed | Start the uninstall again if you want |

The only thing that can stay behind is the 10 KB file `RimNetGuard.Hook.dll` in the game folder. It stays if you deleted the guard by hand and then never uninstalled or cleaned up. It does nothing on its own and you can delete it. **Make sure the guard is uninstalled before deleting it**, otherwise the game will fail to start next time.
