[🇷🇺 Русская версия](README.md)
# MEDVED — Software for Dark Project KD87A, HS5 v2, Logitech G502, and Thermalright Trofeo Vision

**MEDVED (MEDVED Control Center, MCC)** is a Windows app for configuring the Dark Project KD87A keyboard with NumPad, the Logitech G502 mouse, the Dark Project HS5 v2 headset, and the standalone Thermalright Trofeo Vision USB display.

**[Download MCC.exe for Windows](https://github.com/19medved91-web/Dark-Project-KD87A-NumPad/releases/download/MCC/MCC.exe)** · [Release page](https://github.com/19medved91-web/Dark-Project-KD87A-NumPad/releases/tag/MCC) · [Project website](https://mdd-soft.ru/) · [4PDA forum thread](https://4pda.to/forum/index.php?showtopic=1127427)

https://github.com/user-attachments/assets/06f7aef7-cd88-446b-8afc-055c54835629

![MEDVED Control Center interface on Windows](https://github.com/user-attachments/assets/06f7aef7-cd88-446b-8afc-055c54835629)

## Supported devices

### Dark Project KD87A + NumPad keyboard

Configure lighting, profiles, Fn key assignments, and macros. The keyboard display supports clocks, animations, and additional themes. Lighting can span the keyboard and detachable NumPad. For example, the “Droplet” effect flows across the seam whether the NumPad is attached on the left or the right.

The alternative firmware is intended for the **KD87A with a display and detachable NumPad**. The **GAM** and **GMS** hardware revisions use different firmware images. The KD87A name on the box isn't enough: check the full model number and hardware revision before flashing.

### Logitech G502 mouse

Customize the Logitech G502's buttons and use G-Shift for a second layer of commands. Available features depend on the G502 variant and how it is connected. Support for one G502 variant does not imply support for the entire lineup.

### Dark Project HS5 v2 headset

Adjust headphone and microphone settings in MEDVED Control Center. The HS5 v2 is a separate device and does not use KD87A firmware.

### Thermalright Trofeo Vision LCD 6.86-inch USB display

Configure the standalone **Trofeo Vision LCD 6.86-inch (1280 × 480)** display to show clocks, system metrics, and music visualizations. Close TRCC before enabling the display in MCC. This section applies only to the standalone USB display, not to the entire Trofeo Vision lineup.

## Installation

1. Download and run the [MCC.exe web installer](https://github.com/19medved91-web/Dark-Project-KD87A-NumPad/releases/download/MCC/MCC.exe). Installation requires an internet connection.
2. Connect your device and open its section in MEDVED Control Center.
3. If you're switching from the stock KD87A firmware to MEDVED, read the [illustrated installation guide](INSTALL.md) first. **Do not run a full erase until you've checked the model and hardware revision.** Routine MEDVED updates do not require a full erase.

## How it works

MEDVED Control Center is a Windows app built with C# and WinForms. The interface uses HTML, CSS, and JavaScript and runs inside WebView2. The app communicates with the keyboard over USB HID. I wrote about how the project started and how it works with the KD87A and NumPad in [this Habr article](https://habr.com/ru/articles/1118594/).

## Questions and support

Ask questions or join the discussion in the [4PDA project thread](https://4pda.to/forum/index.php?showtopic=1127427). You can also report bugs in [GitHub Issues](https://github.com/19medved91-web/Dark-Project-KD87A-NumPad/issues).

To help troubleshoot, include the exact device model, your MCC and Windows versions, and the steps that reproduce the problem. For the KD87A and NumPad, also include the hardware revision and firmware version.

## License

[MEDVED Public License](LICENSE)

For commercial licensing inquiries, contact [uroltar@ya.ru](mailto:uroltar@ya.ru).

<details>
<summary>All screenshots from version 1.6.x</summary>
<img width="1568" height="973" alt="Screenshot 2026-12-14 003152" src="https://github.com/user-attachments/assets/06f7aef7-cd88-446b-8afc-055c54835629" />
<img width="1566" height="974" alt="Screenshot 2026-12-14 003152" src="https://github.com/user-attachments/assets/e9b9c24f-fde1-48c4-98d2-05b5de973979" />
<img width="1579" height="973" alt="Screenshot 2026-12-14 003209" src="https://github.com/user-attachments/assets/271f2b05-ecff-4e48-892a-edeeaa30a536" />
<img width="1580" height="981" alt="Screenshot 2026-12-14 000921" src="https://github.com/user-attachments/assets/69817e4e-d511-4d8e-aeae-255c01754058" />
<img width="1576" height="978" alt="Screenshot 2026-12-14 003223" src="https://github.com/user-attachments/assets/fedb4dcf-7e60-41a4-a06a-d5ee2de66073" />
<img width="1582" height="980" alt="Screenshot 2026-12-14 000926" src="https://github.com/user-attachments/assets/22f399c8-e9da-49b3-9582-dd3d5f755cbe" />
<img width="1568" height="976" alt="Screenshot 2026-12-14 003234" src="https://github.com/user-attachments/assets/5f8ddbbc-109a-4e24-ba32-ba2c954dbab1" />


</details>


<details>
<summary>📜 Screenshots from an older MCC release (version 0.3.201)</summary>

<p><em>These screenshots show an older release.</em></p>

<img width="1200" alt="Main screen, version 0.3.201" src="https://github.com/user-attachments/assets/045e95c3-6357-4d1f-8301-9b77ebbb9144" />

<img width="1200" alt="Lighting settings, version 0.3.201" src="https://github.com/user-attachments/assets/90992f04-728b-46ba-86f5-510cbef2b99a" />

<img width="2559" height="1385" alt="image" src="https://github.com/user-attachments/assets/8cb2e0bf-8f39-47af-b5e2-4d4f411f7148" />

<img width="2559" height="1389" alt="image" src="https://github.com/user-attachments/assets/2957c0ca-43fc-4775-a9d0-05c21c46b622" />

<img width="2559" height="1389" alt="image" src="https://github.com/user-attachments/assets/0d4eea2c-c7f1-42a0-8bda-69d328134d13" />

<img width="2559" height="1388" alt="image" src="https://github.com/user-attachments/assets/4459a419-b94b-4e2b-8187-9cfa98326090" />

<img width="2555" height="1386" alt="image" src="https://github.com/user-attachments/assets/9a7b3afb-9e75-4489-8be8-78f3aa3f4ab8" />

<img width="2559" height="1392" alt="image" src="https://github.com/user-attachments/assets/dd3b8f10-33e2-4499-9c68-c33085089ac2" />

<img width="2559" height="1385" alt="image" src="https://github.com/user-attachments/assets/b1545f85-357a-48c3-8658-74b70820f73d" />

</details>

<details>
<summary>📜 Screenshots from an older MCC release (version 1.3.10)</summary>
<p><em>These screenshots show the older 1.3.10 release.</em></p>

<img width="1200" alt="Main screen, version 1.3.10" src="https://github.com/user-attachments/assets/47e40368-a092-4b7d-ab10-afadac5cb7e4" />
<img width="2556" height="1385" alt="Screenshot 2026-12-07 142215" src="https://github.com/user-attachments/assets/1d4a0117-5c78-4f2c-adb8-4bab21a27bc9" />
<img width="2559" height="1386" alt="Screenshot 2026-12-07 142154" src="https://github.com/user-attachments/assets/5deb9af7-8a33-4ad1-a2fd-623ce42da58e" />
<img width="2559" height="1384" alt="Screenshot 2026-12-07 142145" src="https://github.com/user-attachments/assets/880779a9-2ce0-4e1e-8232-7817ca7c48e0" />
<img width="2559" height="1385" alt="Screenshot 2026-12-07 142114" src="https://github.com/user-attachments/assets/bbf1ee92-c3ff-4fa4-a107-3a111763223b" />
<img width="2557" height="1387" alt="Screenshot 2026-12-07 142102" src="https://github.com/user-attachments/assets/ad38224b-dab0-4b2f-aebe-f0eb84d4401a" />
<img width="2559" height="1389" alt="Screenshot 2026-12-07 142055" src="https://github.com/user-attachments/assets/ec194908-e41f-4902-b700-2d3f38a0c339" />
<img width="2554" height="1387" alt="Screenshot 2026-12-07 142049" src="https://github.com/user-attachments/assets/2b03bfb0-fe01-48a5-8189-ecf64f0df989" />
</details>
