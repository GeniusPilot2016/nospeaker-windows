```text
     _   __ ____      _____  ____   ______ ___     __ __  ______ ____                                                                                       
    / | / // __ \    / ___/ / __ \ / ____//   |   / //_/ / ____// __ \                                                                                       
   /  |/ // / / /    \__ \ / /_/ // __/  / /| |  / ,<   / __/  / /_/ /                                                                                     
  / /|  // /_/ /    ___/ // ____// /___ / ___ | / /| | / /___ / _, _/                                                                                            
 /_/ |_| \____/    /____//_/    /_____//_/  |_|/_/ |_|/_____//_/ |_|                                                                                              
     ____              _       ___           __                                                                                                                   
    / __/__  _____    | |     / (_)___  ____/ /___ _      _______                                                                                                 
   / /_/ _ \/ ___/    | | /| / / / __ \/ __  / __ \ | /| / / ___/                                                                                                 
  / __/ /_/ / /       | |/ |/ / / / / / /_/ / /_/ / |/ |/ (__  )                                                                                                  
 /_/  \____/_/        |__/|__/_/_/ /_/\__,_/\____/|__/|__/____/    
                                                                  
    voice synthesis => PC speaker PWM (Windows port, experimental)
```
# NO SPEAKER for Windows

<img width="1920" height="1080" alt="image" src="https://github.com/user-attachments/assets/6b02d207-f594-47a8-a430-873ddf913c92" />

[![GitHub stars](https://img.shields.io/github/stars/GeniusPilot2016/nospeaker-windows?style=social)](https://github.com/GeniusPilot2016/nospeaker-windows/stargazers)
[![Downloads](https://img.shields.io/github/downloads/GeniusPilot2016/nospeaker-windows/total?style=flat-square)](https://github.com/GeniusPilot2016/nospeaker-windows/releases)
[![License](https://img.shields.io/github/license/GeniusPilot2016/nospeaker-windows?style=flat-square)](https://github.com/GeniusPilot2016/nospeaker-windows/blob/main/LICENSE)
[![Top language](https://img.shields.io/github/languages/top/GeniusPilot2016/nospeaker-windows?style=flat-square)](https://github.com/GeniusPilot2016/nospeaker-windows)
[![Last commit](https://img.shields.io/github/last-commit/GeniusPilot2016/nospeaker-windows?style=flat-square)](https://github.com/GeniusPilot2016/nospeaker-windows/commits/master)
[![Issues](https://img.shields.io/github/issues-raw/GeniusPilot2016/nospeaker-windows?style=flat-square)](https://github.com/GeniusPilot2016/nospeaker-windows/issues)
[![PRs](https://img.shields.io/github/issues-pr/GeniusPilot2016/nospeaker-windows?style=flat-square)](https://github.com/GeniusPilot2016/nospeaker-windows/pulls)
[![GitHub forks](https://img.shields.io/github/forks/GeniusPilot2016/nospeaker-windows?style=social)](https://github.com/GeniusPilot2016/nospeaker-windows/network/members)

**A Windows port of NO SPEAKER that uses your PC's built-in system speaker instead of a device's haptic motor.**

## Downloads


Download **NO SPEAKER for Windows** from the [GitHub Releases](https://github.com/GeniusPilot2016/nospeaker-windows/releases) page.

1. Open the [Releases page](https://github.com/GeniusPilot2016/nospeaker-windows/releases).
2. Download the release asset.
3. Extract the downloaded archive, if applicable.
4. Follow the installation instructions below.

> **Note:** PawnIO must be installed separately. It is not bundled with the application.

## Features

- **Windows support:** A Windows-native implementation of NO SPEAKER.
- **System speaker output:** Uses the PC's system speaker instead of a haptic motor.
- **Hardware-level access:** Uses PawnIO for low-level hardware communication.
- **Speech support:** Includes the .NET `System.Speech` library.
- **Lightweight implementation:** Written in C# using modern .NET.

## Requirements

Before running the application, make sure you have:

- Windows.
- [PawnIO](https://github.com/namazso/PawnIO) installed.
- Administrator privileges if required by your PawnIO installation or hardware access configuration.

### PawnIO dependency

This project uses `PawnIOLib.dll` to communicate with PawnIO.

The application checks the following location for the native library:

```text
C:\Program Files\PawnIO\PawnIOLib.dll
```

Make sure PawnIO is properly installed before launching the application.

## Installation

### Option 1: Download a release

1. Visit the [GitHub Releases](https://github.com/GeniusPilot2016/nospeaker-windows/releases) page.
2. Download the latest release.
3. Extract the archive if necessary.
4. Install PawnIO separately.
5. Run the application.

### Option 2: Build from source

1. Clone the repository:

   ```bash
   git clone https://github.com/GeniusPilot2016/nospeaker-windows.git
   ```

2. Navigate to the project directory:

   ```bash
   cd nospeaker-windows
   ```

3. Restore dependencies:

   ```bash
   dotnet restore
   ```

4. Build the project:

   ```bash
   dotnet build -c Release
   ```

5. Run the application:

   ```bash
   dotnet run -c Release
   ```

### Option 3: Publish a standalone build

To publish the application for 64-bit Windows:

```bash
dotnet publish -c Release -r win-x64 --self-contained true
```

The published application will be available under:

```text
bin/Release/net10.0/win-x64/publish/
```

> Publishing as self-contained includes the .NET runtime but does not bundle the external PawnIO installation.

## Building with Visual Studio

You can also build the project using Visual Studio:

1. Install Visual Studio with .NET 10 development support.
2. Clone or download this repository.
3. Open `nospeaker-windows.slnx`.
4. Select the Release configuration.
5. Build and run the project.

## Project Structure

```text
nospeaker-windows/
├── Resources/
├── PawnIOWrapper.cs
├── Program.cs
├── SystemSpeakerUtility.cs
├── Resources.Designer.cs
├── Resources.resx
├── app.manifest
├── nospeaker-windows.csproj
├── nospeaker-windows.slnx
├── LICENSE.txt
└── README.md
```

### Main components

| File | Description |
|---|---|
| `Program.cs` | Main application logic |
| `SystemSpeakerUtility.cs` | System speaker functionality |
| `PawnIOWrapper.cs` | Native PawnIO library integration |
| `app.manifest` | Windows application manifest |
| `Resources.resx` | Application resources |

## Technologies

- C#
- .NET 10
- System.Speech
- PawnIO

## Troubleshooting

### PawnIO library not found

- Verify that PawnIO is installed.
- Check that `PawnIOLib.dll` exists in `C:\Program Files\PawnIO`.
- Ensure that the installed PawnIO version is compatible with your system.

### Application fails to access hardware

- Check your PawnIO installation.
- Verify that the required driver and services are functioning.
- Try running the application with the necessary permissions.

### Build errors

- Verify that the .NET 10 SDK is installed.
- Restore NuGet dependencies:

  ```bash
  dotnet restore
  ```

- Rebuild the project:

  ```bash
  dotnet build -c Release
  ```

## License

This project is licensed under the **GNU General Public License v3.0 (GPL-3.0)**.

See [LICENSE.txt](LICENSE.txt) for the full license text.

## Contributing

Contributions, bug reports, and suggestions are welcome!

1. Fork this repository.
2. Create a feature branch.
3. Make your changes.
4. Submit a pull request.

Please include a clear description of any changes and testing performed.

---

Made with ❤️ for Windows.
