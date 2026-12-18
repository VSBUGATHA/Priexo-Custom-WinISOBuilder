# Priexo Custom WinISOBuilder

A lightweight, self-contained Windows desktop utility to capture a customized Windows installation drive (OS, installed apps, drivers, and user setup), compress it using DISM's **Fast Capture -> Ultra ESD** pipeline, and package it into a **bootable BIOS + UEFI Windows Setup ISO**.

---

## Screenshots

### Main Interface
![Priexo Custom WinISOBuilder Main UI](screenshots/main-ui.png)

### Build Progress & Console Output
![Priexo Custom WinISOBuilder Build Complete](screenshots/build-complete.png)

---

## Key Features

- **One-Click Drive Capture (OS + Apps, Live or Offline):** Select any attached Windows drive — including your currently running `C:\` OS drive (automatically uses **Volume Shadow Copy / VSS** snapshots to bypass locked files and Error 32) or an offline drive like `E:\` (`Refresh` detects newly plugged USB/SATA drives).
- **Optimized Two-Stage Compression (Fast + Smallest ISO):**
  - **Fast WIM Capture (`/Compress:fast`)** quickly captures the source drive without wasting CPU cycles on double-heavy compression.
  - **Ultra ESD Export (`/Compress:recovery`)** immediately compresses the captured image into `sources\install.esd` for the smallest possible ISO size, then removes the intermediate `install.wim`.
- **Self-Contained ADK `oscdimg.exe` Support:** Detects an existing Windows ADK installation automatically, or extracts its bundled `oscdimg.exe` resource on the fly so it works even on PCs without Windows ADK installed. (Also includes a `winget` ADK installer fallback if needed.)
- **BIOS + UEFI Bootable Output:** Uses a base Windows Setup ISO's boot structure (`etfsboot.com` + `efisys.bin`) and builds a dual-boot UDF ISO via `oscdimg` (`-m -o -u2 -udfver102`).
- **Smart Safety & Detection Checks:**
  - Automatically checks for `Windows\System32\ntoskrnl.exe` and warns if `Sysprep_succeeded.tag` is missing.
  - Checks available free disk space on the target drive before starting.
  - Prevents accidental placement of the temp work folder inside the source drive.
  - Detects and lets you reuse an existing work folder (`boot\etfsboot.com` + `efi\microsoft\boot\efisys.bin`) to save time on retries.
- **Live Progress & Unattended Options:**
  - Real-time DISM percentage parsing (`ProgressBar` + live dark console log).
  - Keeps the PC awake during long builds (`SetThreadExecutionState`).
  - Optional **Auto-Cleanup** of the temporary work folder and **Auto-Shutdown (30s delay)** after ISO completion.
  - Built-in **Cancel** button to safely stop active child processes.
- **High-DPI Safe UI & Auto UAC Elevation:** Clean `TableLayoutPanel` layout scales properly across Windows DPI settings without text clipping, and embeds a `requireAdministrator` manifest.

---

## How It Works

1. **Prepare Setup Structure:** Mounts the selected Base Windows ISO via PowerShell (`Mount-DiskImage`), copies setup/boot files to the Temp Work Folder via `robocopy` (skipping the original `install.wim`/`install.esd`), dismounts the base ISO, and clears read-only attributes.
2. **Capture Source Drive:** Runs `dism /Capture-Image /Compress:fast /CheckIntegrity` on the selected source drive into `sources\install.wim`.
3. **Ultra Compress to ESD:** Runs `dism /Export-Image /Compress:recovery /CheckIntegrity` to produce `sources\install.esd`, then deletes the temporary `install.wim`.
4. **Generate Bootable ISO:** Runs `oscdimg.exe` with dual BIOS + UEFI boot data (`etfsboot.com` and `efisys.bin`) to create the final `.iso`.

---

## Requirements

- **OS:** Windows 10 or Windows 11 (64-bit)
- **Privileges:** Administrator (requested automatically on launch via UAC manifest)
- **Base Windows ISO:** An official Windows 10/11 Setup ISO (used only for the Windows Setup / WinPE boot files)
- **Disk Space:** Recommended 50–60 GB+ free on the working/output drive during build

---

## Building from Source

This project compiles with the built-in .NET Framework 4.x C# compiler (`csc.exe`) on Windows — no Visual Studio or external SDK required:

1. Place `oscdimg.exe` (from Windows ADK Deployment Tools `amd64\Oscdimg\`) into `tools\oscdimg.exe`.
2. Run:
   ```bat
   build.bat
   ```
3. This outputs `PriexoCustomWinISOBuilder.exe` with the UAC manifest and `oscdimg.exe` embedded.

---

## Project Structure

```text
Priexo-Custom-WinISOBuilder/
├── src/
│   ├── Program.cs          # WinForms UI + DISM/oscdimg build engine
│   └── app.manifest        # UAC requireAdministrator & DPI-awareness manifest
├── screenshots/
│   ├── main-ui.png         # Main application window
│   └── build-complete.png  # Completed build preview with logs
├── tools/                  # Place oscdimg.exe here when building from source
├── build.bat               # One-click x64 compiler script (csc.exe)
├── .gitignore
└── README.md
```
