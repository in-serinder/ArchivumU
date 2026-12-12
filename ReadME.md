<div align="center">

<img src="doc-img/session-chan-alpha.png" width="260" alt="session-chan"/>

# ArchivumU v2

**Offline key vault built on the STC8G1K17A**

[中文](ReadME_CN.md) / [English](ReadME.md) · License: [GPL-3.0](LICENSE)

</div>

---

## Overview

- **MCU**: STC8G1K17A (17KB flash / 1280B XRAM)
- **Storage**: Two 24Cxx EEPROMs on I²C. The 0x50 chip holds index blocks, the 0x51 chip holds the data key-value pairs; capacity depends on the EEPROM pair (up to 24C512 + 24C1024 = 128KB data area)
- **Protocol**: Custom binary protocol P2.2 — not a standard USB mass-storage device; the OS file manager cannot access it directly
- **Crypto architecture**: All encryption/decryption runs on the desktop app (AES-256-GCM / RC4 / XOR / Caesar). **The device stores ciphertext and metadata only** — no keys ever touch the firmware
- **Access control**: Device password + local app passcode, credentials persisted as ciphertext

## Use Cases

- **Lightweight credentials**: passwords, authorization keys, private passcodes
- **Dense material**: encrypted notes and longer private text (up to ~210 bytes per record)

> [!WARNING]
> **Security notice**: this design targets unconventional offline storage and has no tamper or physical-attack protection. An attacker with the ability to reflash the MCU or read the EEPROM directly may bypass the access key. Store the device in a physically controlled environment and add external encryption where appropriate.

## Screenshots

| Main window | Settings |
| --- | --- |
| ![main window](doc-img/main-window.png) | ![settings](doc-img/settings.png) |

| Quick paste (global hotkey) | Tray resident |
| --- | --- |
| ![quick paste](doc-img/quick-paste.png) | ![tray](doc-img/tray.png) |

## Features

### Firmware (V2.2.0 · protocol P2.2 · storage S3.0)

- **Space reclamation**: deletes shrink usage immediately; sequential scan + padding records reuse holes with zero fragmentation
- **AES-256-GCM**: ciphertext is the value, nonce/tag live in the record header; the desktop app does all crypto
- **DEFRAG inspection command**: reclaimable-fragment stats for one-click cleanup
- **Per-chip capacities**: 0x50 config chip / 0x51 data chip selectable (24C64 ~ 24C1024)

### Desktop app (ArchivumU v2)

- **Backup / restore (.archups)**: full block+credential export, optional AES-256-GCM file encryption; restore re-encrypts with the target device's algorithm — cross-device and cross-algorithm
- **Six UI languages**: 简体中文 / 繁體中文 / English / Deutsch / 日本語 / Русский, applied instantly
- **Global hotkey + quick paste**: summon from anywhere, paste credentials straight into input fields
- **Auto-start / tray resident**: devices detected and connected on plug-in, tray menu jumps straight to a device
- **CH340 driver guidance**: detects missing driver and ships the official installer

## Building

| Part | Toolchain | Notes |
| --- | --- | --- |
| Firmware | Keil C51 (`UV4 -r` CLI) | sources in `firmware_keil_v2/`, must build 0 errors 0 warnings |
| Desktop | .NET 8 + Avalonia 11 | `upper_computer_software/ArchivumU_v2/`, `dotnet build` |
| Protocol self-test | console tool `pt` | `upper_computer_software/ArchivumU_v2.ProtocolTest/`, end-to-end on real hardware |
| Installer | WiX 7 | `upper_computer_software/installer/build_installer.cmd` builds the MSI in one step |

The release is a **self-contained single file** (~38MB) — no .NET runtime needed on target machines; the MSI installs per-user without admin rights.

## Layout

```
ArchivumU/
├─ doc-img/                        # README screenshots & mascots
├─ eda/                            # hardware project
├─ firmware_keil/                  # V1 firmware (text protocol, archive)
├─ firmware_keil_v2/               # V2 firmware (current)
├─ lower-level_simulation/         # lower-level simulation
├─ tools/                          # on-device test / diag scripts / i18n generator
└─ upper_computer_software/
   ├─ ArchivumU/                   # V1 desktop app (archive)
   ├─ ArchivumU_v2/                # V2 desktop app (current)
   ├─ ArchivumU_v2.ProtocolTest/   # protocol self-test tool
   └─ installer/                   # WiX installer script & one-shot build
```

## License & Disclaimer

Released under the **GNU General Public License v3.0** — see [LICENSE](LICENSE).

For learning and personal use. Read the security notice above before storing sensitive data and evaluate suitability yourself.
