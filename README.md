# Mipmap Manager

Sharper textures without VRAM overflow stutter for **SPT 4.1** (Single Player Tarkov), plus a live performance overlay styled like Tarkov's own notifications.

By **Merkaba Nine**.

> **Built with AI.** This mod was designed and tested by Merkaba Nine and written largely with the help of Claude, an AI coding assistant. The full source is here so anyone can read, check and build it.

## What it does

Escape from Tarkov streams textures in and out of VRAM against a fixed memory budget. Set it too low and textures go blurry. Set it too high and an 8 GB card overflows into system memory and stutters, especially on heavy maps like Streets. Mipmap Manager takes control of that budget, keeps it where you want it, and shows you exactly what your GPU is doing while you play.

### Smart texture budget

- **Auto budget (on by default).** Raises or lowers the streaming budget live to keep total GPU memory (every app, the same number as Task Manager's "Dedicated GPU memory") just under your card's size. You get the sharpest textures your card can hold without spilling over. It adjusts in small steps every few seconds, so there's no see-sawing.
- **Works on any card.** Detects your gaming GPU (NVIDIA, AMD or Intel) and its real VRAM size, so it adapts to 4, 6, 8, 12, 16 GB and up. The headroom it keeps free is adjustable.
- **Budget lock.** Tarkov quietly resets the streaming budget a few minutes into a raid. Mipmap Manager notices within a second and puts yours back.
- **Per-map budgets (optional).** Prefer fixed values? Turn this on and set a budget for every map with its own slider, from Factory to Streets.
- **Streaming health.** A live readout in the F12 menu shows how much texture memory the game wants versus what it has, pending loads, VRAM for Tarkov and for the whole system, and how many budget resets were caught. It tells you plainly whether your budget is healthy or dropping texture detail.

<img width="854" height="579" alt="Smart texture budget settings" src="https://github.com/user-attachments/assets/8cd1ad21-0e31-4a97-a0d7-bb31cd6b63a5" />
<img width="849" height="664" alt="Custom map budget settings" src="https://github.com/user-attachments/assets/0054d7b7-988d-4859-b1c0-44b17bce6c9a" />

### Performance overlay

The overlay is built to look like it belongs in the game. It copies Tarkov's own notification toast at runtime (same background, font, text colour and icon), so it matches the UI exactly and keeps matching after game updates.

- **Top line:** FPS, 1% low and frame time in milliseconds.
- **Frame graph:** a Steam-overlay style graph of the last 30 seconds (adjustable up to 2 minutes). The green line with soft fill is your FPS, and the red line shows the worst frame in each moment, so dips and hitches stand out at a glance.
- **VRAM line:** total GPU memory in use against your card's size, plus how much of it is Tarkov's.
- **Mip budget line:** texture memory loaded against the current budget, marked "(auto)" when auto budget is driving it.
- **Alert icon:** the green triangle turns into Tarkov's red alert triangle when VRAM is nearly full, the budget is cutting a lot of texture detail, or a big stutter just happened. It stays red for a few seconds so you actually see it.
- **Slide animation and sounds:** press F9 and it drops down from the top of the screen with Tarkov's inspector window sound, then slides back up when you hide it. Both sounds can be changed or turned off.
- **Compact strip:** press Ctrl+F9 and the graph and VRAM lines fold away smoothly, leaving a slim FPS strip for normal play. The alert icon still works in strip mode.
- **Adjustable:** position, scale, icon and graph length are all in the F12 menu.
- **Light on performance:** it updates twice a second, reads VRAM on a background thread, allocates nothing per frame, and switches itself off completely when hidden.

<img width="329" height="162" alt="Full performance overlay" src="https://github.com/user-attachments/assets/864166f3-582b-46a7-bbcf-fd8b208dae65" />
<img width="285" height="46" alt="Strip performance overlay" src="https://github.com/user-attachments/assets/36fc98b6-64a9-4398-8411-9c7ed158ad09" />

### Extras

- **Raid summary (on by default):** after each raid, a real Tarkov notification with average FPS, 1% low, peak VRAM and the number of stutters.
- **Stutter logger (off by default):** a debug tool that writes every big frame spike to `BepInEx/MipmapManager_stutters.csv` with the map, VRAM, texture budget and whether garbage collection ran in that frame.
- **Server status check (optional):** a small server mod that confirms Mipmap Manager is installed every time the SPT server starts, and reports your detected GPU, its VRAM and the active budget mode. If the game plugin is missing, it warns you before you launch.

<img width="334" height="69" alt="Post-raid summary" src="https://github.com/user-attachments/assets/1212a6c5-c3c4-496e-a078-82ff90004471" />

## Install

1. Close the game and the SPT server.
2. Download the zip from [Releases](../../releases).
3. Extract it into your SPT folder (the one with `BepInEx` in it). It contains:
   - `BepInEx/plugins/MipmapManager.dll` (game plugin, required)
   - `SPT_Runtime/user/mods/MipmapManager/MipmapManager.Server.dll` (server status check, optional)

## Controls

| Key | Action |
| --- | --- |
| F9 | Slide the overlay in or out |
| Ctrl+F9 | Switch between the full overlay and the compact strip |
| F12 | All settings, under "Mipmap Manager" |

## Uninstall

Delete `BepInEx/plugins/MipmapManager.dll`, the `SPT_Runtime/user/mods/MipmapManager` folder, and optionally `BepInEx/config/com.merkabanine.mipmapmanager.cfg`.

## Building from source

The game plugin targets .NET Framework 4.7.2 and the server mod targets .NET 10.

1. Copy these into `client/refs/`: `BepInEx.dll` from `BepInEx/core`, and `UnityEngine.dll`, `UnityEngine.CoreModule.dll`, `UnityEngine.IMGUIModule.dll`, `UnityEngine.TextRenderingModule.dll`, `UnityEngine.UIModule.dll`, `UnityEngine.UI.dll` and `Unity.TextMeshPro.dll` from `EscapeFromTarkov_Data/Managed`.
2. Copy `SPTarkov.Server.Core.dll`, `SPTarkov.DI.dll` and `SPTarkov.Common.dll` from your `SPT_Runtime` folder into `server/srvrefs/`.
3. Build:
   ```
   dotnet build client/MipmapManager.csproj -c Release
   dotnet build server/MipmapManager.Server.csproj -c Release
   ```

## License

MIT, see [LICENSE](LICENSE).
