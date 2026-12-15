[🇷🇺 Русская версия](README.md)
# [Software](https://github.com/19medved91-web/Dark-Project-KD87A-NumPad/releases/download/MCC/MCC.exe) for the Dark Project KD87A, NumPad, and HS5 v2, and the Logitech G502 mouse

[MEDVED Control Center](https://github.com/19medved91-web/Dark-Project-KD87A-NumPad/releases/download/MCC/MCC.exe) is an all-in-one Windows utility and an alternative firmware package for the Dark Project KD87A keyboard and its detachable NumPad. The Control Center lets you configure the keyboard’s lighting, profiles, macros, and display.

I answer promptly in the [4PDA forum thread](https://4pda.to/forum/index.php?showtopic=1127427)

## MCC Screenshots

![Main screen](https://github.com/user-attachments/assets/045e95c3-6357-4d1f-8301-9b77ebbb9144)

<details>
<summary>All MCC screenshots (click to expand)</summary>

<img width="2559" height="1387" alt="image" src="https://github.com/user-attachments/assets/90992f04-728b-46ba-86f5-510cbef2b99a" />

<img width="2559" height="1385" alt="image" src="https://github.com/user-attachments/assets/8cb2e0bf-8f39-47af-b5e2-4d4f411f7148" />

<img width="2559" height="1389" alt="image" src="https://github.com/user-attachments/assets/2957c0ca-43fc-4775-a9d0-05c21c46b622" />

<img width="2559" height="1389" alt="image" src="https://github.com/user-attachments/assets/0d4eea2c-c7f1-42a0-8bda-69d328134d13" />

<img width="2559" height="1388" alt="image" src="https://github.com/user-attachments/assets/4459a419-b94b-4e2b-8187-9cfa98326090" />

<img width="2555" height="1386" alt="image" src="https://github.com/user-attachments/assets/9a7b3afb-9e75-4489-8be8-78f3aa3f4ab8" />

<img width="2559" height="1392" alt="image" src="https://github.com/user-attachments/assets/dd3b8f10-33e2-4499-9c68-c33085089ac2" />

<img width="2559" height="1385" alt="image" src="https://github.com/user-attachments/assets/b1545f85-357a-48c3-8658-74b70820f73d" />
</details>

## File Formats

Firmware comes in two formats, the type is determined by the file extension:

- KD87A keyboard — `.md`
- NumPad — `.nmd`

Game banks are stored in `.gmd` files.

These are MCC's proprietary formats — do not rename or change the extensions, the program distinguishes file types by them.

## Replacing the Stock Firmware and DPOne

Faster response time, a smart mini-screen with a bear, games, live indication, and full NumPad support.

![**Live mini-screen: bear**](https://github.com/user-attachments/assets/45323bb4-0ee1-4cfb-bdf6-adf0cc8d9b12)

<details>
<summary>Other mini-screen themes</summary>

<img width="608" height="346" alt="Экранчик: ромашка" src="https://github.com/user-attachments/assets/c66b1dc9-f50e-4dc1-9e6a-337b5ee0cb7d" />

<img width="612" height="350" alt="Экранчик: ещё одна тема" src="https://github.com/user-attachments/assets/00ad4ac0-abe8-4210-97e3-495a2beb4dbc" />

</details>

## Why Not Stock

The stock firmware and DPOne have a number of drawbacks: laggy animations, flickering backlight in static mode, broken volume control. MEDVED rewrites all of this from scratch and adds things the stock firmware never had:

- **Increased polling rate** — the keyboard responds noticeably faster;
- **MEDVED Control Center (MCC)** — modern software instead of DPOne;
- **Live mini-screen**: the bear reacts to keypresses, clock, NumPad status;
- **Games and a calculator** right on the display;
- **High-contrast Caps Lock / Num Lock / Scroll Lock / Win Lock indication** — the active mode is highlighted in color on top of the current effect;
- **Dynamic Lighting support in Windows**;
- **Full NumPad support** — its own key matrix, media keys, RGB effects, and profile saving without running software;
- **Auto-updates**: MCC itself notifies you about a new version and installs the firmware itself.

## Installation

1. Download the [MCC](https://github.com/19medved91-web/Dark-Project-KD87A-NumPad/releases/download/MCC/MCC.exe) web installer and install it.
2. Connect the keyboard, open MCC.
3. If the program did not offer to download the firmware on its own, switch to the Firmware tab and download the firmware for your keyboard revision, GAM or GMS.
4. Press "Flash" — the program will download and install the latest firmware on its own.
5. After flashing, select a backlight effect and press "Apply" — after a full erase, the backlight does not turn on by itself.

## MEDVED — First Flash: Switching from Stock Firmware

[Instructions for Dark Project KD87A owners who still have the stock firmware and DPOne. A full erase is only needed here — for subsequent MEDVED updates, nothing needs to be erased.](https://github.com/19medved91-web/Dark-Project-KD87A-NumPad/blob/main/INSTALL.md)

### Before You Start

- Install the latest version of MEDVED Control Center (MCC) — the link is in the first post of the 4PDA thread.
- Nothing else needs to be downloaded: MCC will offer to download and install the latest firmware itself.
- Connect the keyboard to USB and open the "Settings" tab.
- Do not reconnect the keyboard between steps — this is a common cause of errors.

### Step by Step

1. **Erase.** Press "Fully erase" and wait for the success message.

2. **Ready.** Wait for the next message — the keyboard is ready for flashing.

3. **First flash.** Press "Flash". After the first attempt a message will appear — this is normal, it is supposed to happen.

4. **Second flash.** Press "Flash" again. A window will appear:

   Do not reconnect the keyboard — reconnecting causes an error.

5. **KD recovery.** After an interrupted operation, fully unplug the keyboard's USB cable, then plug it back in. Has this been done?

   Press "Yes".

6. **Done.** After a successful flash, the final message will appear.

7. **Backlight.** Select an effect in MCC and press "Apply". After a full erase, the backlight does not turn on by itself — this step is mandatory.

## Important to Know

- **The firmware may fail on the first attempt.** This is how the MCU's write protection works. Simply retry the flash — or reconnect the keyboard and start over.
- **The screen stayed black.** This is not a malfunction — retry the flash: the keyboard's MCU is limited, and loading themes, games and other resources takes time. Wait or reflash. A successful installation is confirmed by the "Use software" message on the display.

### If You Get Errors

| Error | Solution |
|---|---|
| "KD did not confirm the external memory type" | Update MCC to the latest version and retry the erase |
| "KD is busy" during erase | Reconnect the keyboard and run the erase again |
| "Operation not confirmed: KD is busy" | Wait for the current operation to finish — writing to the keyboard's memory takes a few seconds |

### Post-Flash Checklist

- The display shows the "Use software" message.
- The backlight is on (you selected an effect and pressed "Apply").
- The current firmware version is visible on the display via Fn + F1.

## NumPad

The NumPad is flashed with a separate firmware through the same MCC — it will detect the version (GAM/GMS) itself and offer the right one. The old standalone flashers have been removed: updates now go through MCC only.

If you have questions or an error not listed in the table — post in the 4PDA thread, we will help and extend the guide.

A detailed illustrated guide is available on [4pda](https://4pda.to/forum/index.php?showtopic=1127427&view=findpost&p=146012156) .

The current firmware version is shown on the keyboard display: press Fn + F1.

## FAQ

**The screen went blank after flashing — is it broken?**
No. The keyboard's MCU is limited, and loading themes and games takes time. Wait or reflash.

**Error "KD is busy" / "KD did not confirm the external memory type"**
Update MCC to the latest version and retry. Do not reconnect the keyboard between the erase and the flash.

**I want to return to the stock state**
The stock firmware file is available in the 4PDA thread — install it via MCC.

**I have a NumPad — which firmware do I need?**
MCC will detect the version (GAM/GMS) and offer the right one automatically.

## What Is Kept from Stock

Only the key matrix.

## Feedback and Support

Discussion, bug reports and the latest versions — in the [4PDA forum thread](https://4pda.to/forum/index.php?showtopic=1127427#entry145411912)
## License


Licensed under the MEDVED Public License (free personal use and distribution of unmodified builds with attribution; commercial use by separate agreement).
## About the Installer

- MCC does not collect or send any data from your PC;
- it uses the network only to download firmware and updates from Yandex Disk;
- all file links in the program are public — the same ones as in the 4PDA thread and this README.

Ready for commercial enhancements and integrations. Please contact me at uroltar@ya.ru.
Questions and suggestions — on the [4PDA forum](https://4pda.to/forum/index.php?showtopic=1127427#entry145411912).
