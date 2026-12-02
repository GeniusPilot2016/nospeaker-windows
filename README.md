```text
     _   __ ____      _____  ____   ______ ___     __ __  ______ ____  
    / | / // __ \    / ___/ / __ \ / ____//   |   / //_/ / ____// __ \ 
   /  |/ // / / /    \__ \ / /_/ // __/  / /| |  / ,<   / __/  / /_/ /
  / /|  // /_/ /    ___/ // ____// /___ / ___ | / /| | / /___ / _, _/  
 /_/ |_/ \____/    /____//_/    /_____//_/  |_|/_/ |_|/_____//_/ |_|     
     ____              _       ___           __                      
    / __/___  _____   | |     / (_)___  ____/ /___ _      _______     
   / /_/ _  \/ ___/   | | /| / / / __ \/ __  / __ \ | /| / / ___/  
  / __/ /_/ / /       | |/ |/ / / / / / /_/ / /_/ / |/ |/ (__  )  
 /_/  \____/_/        |__/|__/_/_/ /_/\__,_/\____/|__/|__/____/  
                                                                  
    voice synthesis => PC speaker PWM (Windows port, experimental)
```

# NO SPEAKER for Windows

**Experimental Windows port of NO SPEAKER: voice synthesis through a compatible PC system speaker using PWM.** Unlike the original device workflow, this port targets a computer's built-in motherboard speaker. It is a hardware-dependent project, not a replacement for ordinary desktop audio output.

<img width="1920" height="1080" alt="image" src="https://github.com/user-attachments/assets/6b02d207-f594-47a8-a430-873ddf913c92" />

[![GitHub stars](https://img.shields.io/github/stars/GeniusPilot2016/nospeaker-windows?style=social)](https://github.com/GeniusPilot2016/nospeaker-windows/stargazers)
[![Downloads](https://img.shields.io/github/downloads/GeniusPilot2016/nospeaker-windows/total?style=flat-square)](https://github.com/GeniusPilot2016/nospeaker-windows/releases)
[![License](https://img.shields.io/github/license/GeniusPilot2016/nospeaker-windows?style=flat-square)](https://github.com/GeniusPilot2016/nospeaker-windows/blob/main/LICENSE)
[![Top language](https://img.shields.io/github/languages/top/GeniusPilot2016/nospeaker-windows?style=flat-square)](https://github.com/GeniusPilot2016/nospeaker-windows)
[![Last commit](https://img.shields.io/github/last-commit/GeniusPilot2016/nospeaker-windows?style=flat-square)](https://github.com/GeniusPilot2016/nospeaker-windows/commits/master)
[![Issues](https://img.shields.io/github/issues-raw/GeniusPilot2016/nospeaker-windows?style=flat-square)](https://github.com/GeniusPilot2016/nospeaker-windows/issues)
[![PRs](https://img.shields.io/github/issues-pr/GeniusPilot2016/nospeaker-windows?style=flat-square)](https://github.com/GeniusPilot2016/nospeaker-windows/pulls)
[![GitHub forks](https://img.shields.io/github/forks/GeniusPilot2016/nospeaker-windows?style=social)](https://github.com/GeniusPilot2016/nospeaker-windows/network/members)

## Download

The latest release is **[NO SPEAKER for Windows 1.1.0](https://github.com/GeniusPilot2016/nospeaker-windows/releases/tag/1.1.0)**. Download the [Windows x64 ZIP](https://github.com/GeniusPilot2016/nospeaker-windows/releases/download/1.1.0/nospeaker-windows-1.1.0-x64.zip), or browse [all releases](https://github.com/GeniusPilot2016/nospeaker-windows/releases).

### Before you run it

- This app requires compatible PC-speaker hardware and the [PawnIO](https://github.com/namazso/PawnIO) dependency. Hardware compatibility can vary; not every Windows PC has a usable system speaker.
- Install PawnIO separately, following its official installation instructions. The application expects `PawnIOLib.dll` at `C:\Program Files\PawnIO\PawnIOLib.dll`.
- The application uses low-level hardware access. Only install PawnIO and run the app if you understand and trust the software and its permissions. Follow any privilege requirements documented by PawnIO.

### Run the release

1. Download and extract the ZIP.
2. Install PawnIO separately if it is not already installed.
3. Run the application from the extracted folder.

This project is experimental. It may not work with your hardware or configuration, and it may contain bugs. Review the [release notes](https://github.com/GeniusPilot2016/nospeaker-windows/releases) before updating.

## What it does

NO SPEAKER for Windows is a C# implementation that combines speech synthesis through .NET's `System.Speech` with PWM output to a compatible system speaker. PawnIO provides the low-level hardware communication. It is intended for experimentation with PC-speaker audio, not general-purpose speakers or headphones.

## Build from source

### Requirements

- Windows
- .NET 10 SDK
- PawnIO and compatible hardware to run the application

### Command line

```bash
git clone https://github.com/GeniusPilot2016/nospeaker-windows.git
cd nospeaker-windows
dotnet restore
dotnet build -c Release
dotnet run -c Release
```

To publish a self-contained x64 build:

```bash
dotnet publish -c Release -r win-x64 --self-contained true
```

The published files are written to `bin/Release/net10.0/win-x64/publish/`. A self-contained publish includes the .NET runtime, but it does not include PawnIO; install that dependency separately.

### Visual Studio

Install Visual Studio with .NET 10 development support, open `nospeaker-windows.slnx`, select the Release configuration, and build the solution. PawnIO is still required to run the application on compatible hardware.

## Troubleshooting

### PawnIO library not found

- Confirm that PawnIO is installed using its official instructions.
- Check that `C:\Program Files\PawnIO\PawnIOLib.dll` exists.
- Check PawnIO's documentation for compatibility and permissions requirements.

### No sound or hardware access fails

- Confirm that your PC has a compatible system speaker and that it is enabled and connected.
- Check the PawnIO installation and any required driver or service status.
- Review the error message and open an [issue](https://github.com/GeniusPilot2016/nospeaker-windows/issues) with your Windows version, hardware model, reproduction steps, and relevant logs. Do not include sensitive information.

### Build errors

- Verify that the .NET 10 SDK is installed.
- Run `dotnet restore`, then `dotnet build -c Release`.

## Contributing and support

Bug reports, testing feedback, and contributions are welcome. Before opening an issue, check for an existing report. Include your Windows version, PC or motherboard model, steps to reproduce, expected and actual behavior, and relevant error messages. Please do not claim hardware compatibility without testing it.

- [Report a bug or request a feature](https://github.com/GeniusPilot2016/nospeaker-windows/issues)
- [Browse releases](https://github.com/GeniusPilot2016/nospeaker-windows/releases)

## Project details

- **Language:** C#
- **Framework:** .NET 10
- **Speech synthesis:** `System.Speech`
- **Hardware interface:** PawnIO
- **License:** [GNU General Public License v3.0](LICENSE.txt)
