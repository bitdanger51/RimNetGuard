# RimNetGuard manual install guide (without the Workshop)

[中文](INSTALL.md) · English

> **If you can use the Steam Workshop, subscribing is easier:** open the [Workshop page](https://steamcommunity.com/sharedfiles/filedetails/?id=3854384593), click "Subscribe", then skip straight to **Step 5** below.
> This guide is for players who can't use the Workshop or prefer to download from GitHub.

**Requires:** RimWorld 1.7 on Windows. It takes about 5 minutes and doesn't need administrator rights.

The screenshots show the Chinese game interface. The English button names are given in the text.

---

## Step 1: Open the GitHub page and go to "Releases"

Open <https://github.com/bitdanger51/RimNetGuard>. On the **right side** of the page, find **Releases** and click the version marked with the green **Latest** label (① in the picture).

![Step 1: click the latest version under Releases on the right](images/step1-releases.png)

---

## Step 2: Download `RimNetGuard-Mod.zip`

Under **Assets**, click **RimNetGuard-Mod.zip** (①). Your browser saves it to your Downloads folder.

![Step 2: click RimNetGuard-Mod.zip to download](images/step2-download.png)

Notes:
- **Download only `RimNetGuard-Mod.zip`.** The `Source code` files below it are the source code and can't be used as a mod.
- `checksums.txt` is for players who want to check that the files haven't been tampered with. You can skip it. See ["Verify files" in the README](https://github.com/bitdanger51/RimNetGuard#文件校验-verify-files) for how to check.

---

## Step 3: Find the game's `Mods` folder

1. Open Steam and go to your Library.
2. Right-click **RimWorld** → **Manage** → **Browse local files**.
3. The folder that opens contains a **Mods** folder. Double-click to open it. Keep this window open for the next step.

The usual location is `C:\Program Files (x86)\Steam\steamapps\common\RimWorld\Mods`. If Steam is on another drive, look for `SteamLibrary\steamapps\common\RimWorld\Mods` on that drive.

---

## Step 4: Put the `RimNetGuard` folder into `Mods`

Open the downloaded zip with an archive tool (the picture shows Bandizip; 7-Zip, WinRAR or Windows' built-in tool all work). First check that it looks like the picture:

- ① The top level is a single folder called **RimNetGuard**;
- ② Inside it are three folders: **About**, **Assemblies** and **Installer**.

![Step 4: the RimNetGuard folder in the zip, and the Extract button](images/step3-zip.png)

Then do one of these:

- **Option A (easiest, recommended):** drag folder ① **RimNetGuard** with your mouse and drop it into the `Mods` window you opened in Step 3.
- **Option B:** click ③ **Extract** (解压) and choose the `Mods` folder from Step 3 as the destination. If the extract window has an option like "Extract to a subfolder named after the archive", **untick it**, otherwise you get an extra folder level.

### Check the result (most important)

Double-click **RimNetGuard** inside `Mods`. You should **immediately** see the `About`, `Assemblies` and `Installer` folders. In other words, this file must exist:

```
RimWorld\Mods\RimNetGuard\About\About.xml
```

| What you see | Correct? | How to fix |
|---|---|---|
| `Mods\RimNetGuard\About\...` | ✔ Correct | Nothing to do |
| `Mods\RimNetGuard-Mod\RimNetGuard\About\...` | ✘ One level too many | Drag the inner `RimNetGuard` folder into `Mods`, then delete the empty `RimNetGuard-Mod` |
| `Mods\RimNetGuard\RimNetGuard\About\...` | ✘ One level too many | Same as above: drag the inner folder out |
| `About`, `Assemblies`, `Installer` directly in `Mods` | ✘ One level missing | Create a folder `RimNetGuard` in `Mods` and drag the three folders into it |

> **If the game doesn't show the mod, the folder levels here are almost always the reason.**
> Also, **if you're already subscribed to the Workshop version, don't install a second copy by hand**: both copies use the same mod ID and the game only shows one of them.

---

## Step 5: Enable the mod in the game

1. Start RimWorld and click **Mods** in the main menu.
2. In the inactive list, find **RimNetGuard Mod Safety Check** (you can type `rimnet` in the search box) and click it to enable it. Its position in the list doesn't matter.
3. Once enabled, it appears in the **Active** list, like ① below.
4. Close the mods window. When the game asks to restart, follow the prompt.

![Step 5: RimNetGuard in the Active list](images/step5-enabled.png)

---

## Step 6: Install the guard with one click (no protection without this step)

**Just enabling the mod does nothing**: at this point it's an ordinary mod and checks nothing.

1. In the main menu, click **Options** → **Mod Settings** → **RimNetGuard Mod Safety Check**.
2. The page says ① **"The guard is not running yet"** and lists what installing will do.
3. Click ② **Install now** at the bottom right.
4. When it says "Installed. The guard will start checking mods after you restart the game. Restart the game now?", click **OK**.

![Step 6: the Install now page in Mod Settings](images/step6-install.png)

Installing doesn't need administrator rights, and no Windows confirmation appears. Afterwards, this page becomes the guard's results page.

---

## Step 7: The first check

After the restart, the guard checks everything before any mod loads. The first check takes longer than usual (a minute or two if you have many mods); after that it only adds a few seconds.

If any mods were turned off, a window like this appears when you reach the main menu:

![Step 7: the window shown after the first check](images/step7-first-check.png)

- ① **The yellow headline** ("The guard turned off N possibly dangerous mod(s), and N dependent mod(s)") says how many mods were turned off. Mods that depend on them are turned off too, otherwise the game would show errors.
- ② Each turned-off mod shows the reason (for example "connects to the network") and two buttons:
  - **Leave off**: selected by default. Keep this if you're unsure.
  - **Turn back on**: use this only if you know the mod, know why it goes online (for example an online translation or multiplayer mod), and really need it. Mods that depend on it come back too.
- The "Mods still on, but worth a look" section further down is only a notice. Those mods were not turned off, and you don't need to do anything.
- ③ When you're done, click **Close**. If you don't want to change anything, just close the window. Your choices take effect **after the next game restart**.

To review or change your mind later, go to **Options → Mod Settings → RimNetGuard Mod Safety Check**. You can also click **Trust** there. A new trust only takes effect after you click "Yes" in the confirmation window that pops up on the desktop.

Trust is remembered. After that, a window only appears again when something changes (for example, a mod was newly turned off).

That's it, you're done.

---

## Afterwards

- **Updating:** a manual install doesn't update automatically. When a new version comes out, close the game, delete `Mods\RimNetGuard`, and put the new version in following Steps 1–4.
- **Uninstalling:** first click **Uninstall guard** under **Mod Settings → RimNetGuard Mod Safety Check** (or uninstall from the Start menu or Windows "Settings > Apps"), **then** delete the `Mods\RimNetGuard` folder. See the [uninstall guide](UNINSTALL.en.md).
- **Doing it in the wrong order is fine:** if you delete the folder first, the game still starts, and the guard can still be uninstalled from the Start menu or "Settings > Apps".

## Still can't find it?

1. Check the path from Step 4 again. `About.xml` must be inside `Mods\RimNetGuard\About\`.
2. Make sure you're not also subscribed to the Workshop version, and that `Mods` has no second RimNetGuard folder.
3. Make sure the game is version 1.7 (the version number is at the bottom right of the main menu).
4. If it still doesn't work, post on [GitHub Issues](https://github.com/bitdanger51/RimNetGuard/issues) with a screenshot of the inside of your `Mods\RimNetGuard` folder.
