# GTA V Enhanced mount for s&box

Use the map and assets from your local copy of GTA V Enhanced in Steam s&box on Windows.

## Install

1. Close s&box and its editor. Download **[gtav-mount.zip](https://github.com/TheDimin/Sandbox_gtaV_Mount/releases/latest/download/gtav-mount.zip)** from [Releases](https://github.com/TheDimin/Sandbox_gtaV_Mount/releases).
2. In Steam, open the local files for s&box. Open the `mounts` folder beside `sbox.exe`. Create the folder if necessary.
3. Extract both folders from the ZIP into `mounts`. Merge the folders and replace the previous mount files when you update.
4. Check the paths below. Keep the shaders and the NLayer dependency with the installation.

```text
sbox/
  sbox.exe
  mounts/
    gtav/
      Sandbox.Mounting.GtaV.dll
      Assets/shaders/
      licenses/
    _libraries/
      NLayer/NLayer.dll
```

### Connect your GTA V installation

The mount checks Steam and Rockstar install locations. If detection fails, set the user environment variable `GTA_V_ENHANCED_DIR` to the folder that contains `GTA5_Enhanced.exe` and `common.rpf`.

Supply your own local archive keys. The release contains no GTA V game files, keys or audio cache. Keep these files outside the repository.

| Setting | Purpose | Default under `%LOCALAPPDATA%\sbox\gtav` |
| --- | --- | --- |
| `GTA_V_KEYS_DIR` | Local archive keys | `keys` |
| `GTA_V_AUDIO_DECODER` | Optional external audio decoder | `decoder.exe` |
| `GTA_V_AUDIO_CACHE` | Enhanced audio cache for external decoding | `gta5_enhanced_keys.bin` |

For each setting in the table, use an absolute path. You can also put that path on one line in a file named after the setting, such as `%LOCALAPPDATA%\sbox\gtav\GTA_V_KEYS_DIR.path`. Environment variables take priority.

Start the editor. Enable **Grand Theft Auto V Enhanced** in the project’s **Mounts** settings. Open `mount://gtav/gtav.scene` in the Asset Browser. In the Sandbox gamemode, look for the GTA V section under **Entities**. Use a front door to enter a supported four-wheel car. Other vehicle types can appear as props.

## Build from source

Install the .NET 11 SDK. Open PowerShell in this repository. Set the path to your s&box installation.

```powershell
$env:FACEPUNCH_ENGINE = 'C:\Program Files (x86)\Steam\steamapps\common\sbox'
dotnet build -c Release
```

Release is the default configuration. To create the same ZIP as a release, run this command in PowerShell 7.

```powershell
./build/Package.ps1 -SboxEngineDir $env:FACEPUNCH_ENGINE
```

The script builds the stock mount in Release mode and checks each file in `artifacts/gtav-mount.zip`. It also writes `gtav-mount.zip.sha256`. Extract the ZIP as described above.

## Troubleshooting

The Release build excludes the stationary streaming report. Both diagnostic switches default to off in Debug. To investigate streaming or asset fallbacks, build explicitly with `dotnet build -c Debug`. Copy the contents of `bin/Debug` into `mounts/gtav` and `bin/_libraries/NLayer` into `mounts/_libraries/NLayer`. Restart s&box and use the console.

| Command | Result |
| --- | --- |
| `gtav_streaming_stall_errors 1` | Report unmet streaming demand after four seconds within 10 metres. |
| `gtav_debug_fallbacks 1` | Report skipped dictionaries, unsupported horns and vehicle setup fallbacks. |

Use `0` to disable either report. Actual loading and activation failures still appear in the log.

## Publish a release

Run **Package GTA V mount** manually on a branch to check the package in GitHub Actions. Push a version tag such as `v0.2.0` to publish a GitHub Release with the ZIP and its SHA-256 checksum. The workflow builds the stock engine revision specified in `.github/workflows/release.yml`. Update that revision when the required engine API changes.

See the [licence](LICENSE.md) and [third-party notices](ManagedReader/ThirdPartyNotices.txt).
