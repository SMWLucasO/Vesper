# Vesper for Windows

## Install or update

Download the **Windows x64 setup executable** from [Releases](https://github.com/SMWLucasO/Vesper/releases/latest). Setup installs Vesper in `%LOCALAPPDATA%\Programs\Vesper` and creates a Start menu shortcut. The desktop shortcut is optional. No administrator access, SDK, Python installation or separate media downloads are needed.

For an update, stop any active stream, close Vesper and run the newer installer. Keep using the same installation folder. To uninstall, use **Settings → Apps → Installed apps → Vesper**. The saved receiver preference in `%LOCALAPPDATA%\Vesper` is separate from the app files. Vesper does not change firewall rules.

## Verify a download

The v1 installer is unsigned. For releases marked as signed, open the installer's **Properties → Digital Signatures**, select **SignPath Foundation** and choose **Details**. Windows must confirm the signature is valid. See the [Code signing policy](Code-signing.md).

Download the matching `.sha256` file from the same release. In PowerShell, from the download directory, substitute the name of the version you downloaded.

```powershell
$file = 'Vesper-v1-windows-x64-setup.exe'
$expected = (Get-Content -Raw -LiteralPath "$file.sha256").Split(' ')[0]
if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $expected) {
    throw 'The downloaded file does not match the release checksum.'
}
```

A checksum detects a corrupted or mismatched download. It does not authenticate the publisher.

## Publish a version

The [release workflow](../.github/workflows/release.yml) starts when a version tag is pushed. Tag the commit you want to ship. For example, to publish version 1.1.0 from the current commit, run the following.

```powershell
git tag -a v1.1.0 -m "Vesper 1.1.0"
git push origin refs/tags/v1.1.0
```

| Example tag | Windows file version | GitHub release |
| --- | --- | --- |
| `v1` | `1.0.0.0` | Stable |
| `v1.1.0` | `1.1.0.0` | Stable |
| `v1.2.0-rc.1` | `1.2.0.0` | Prerelease |

Use a new tag for each build. Numeric components must be between 0 and 65534. Full three-part tags also work without the leading `v`. The [version parser](../eng/release/Get-ReleaseVersion.ps1) validates the tag before creating any filenames.

To rehearse without publishing, choose **Actions → Windows release → Run workflow** and enter a test version. Download the `windows-installer` artifact for inspection. Manual runs never publish, even when run against a tag.

The workflow runs [CI](../.github/workflows/ci.yml) and the installer build in parallel. On a fresh Windows runner, it installs Vesper, checks installed file hashes, tests repair, starts the app with development tools removed from PATH and uninstalls it. Only the tag publishing job gets write access. It checks the checksum and tag commit before creating the release. A failed build leaves the tag in place for investigation.

## Build the installer locally

Use Windows x64, PowerShell 7.2 or newer, the .NET 10 SDK and [Inno Setup 6.7](https://jrsoftware.org/isinfo.php). Choose a fresh output directory for each build.

```powershell
./eng/release/Build-Installer.ps1 -Tag v1.1.0 -Directory artifacts/release-1.1.0
./eng/release/Test-Payload.ps1 -Tag v1.1.0 -Directory artifacts/release-1.1.0/payload
```

The `output` folder contains the installer, its checksum and the release notes. Pass `-PayloadOnly` to build the unpacked app without the installer compiler.

## Bundled software

The [download script](../eng/Install-MediaTools.ps1) checks SHA-256 digests before using the tools. Notices and licenses ship in the installation's `Licenses` directory. The media programs run as separate processes.

| Component | Purpose | Upstream source |
| --- | --- | --- |
| .NET 10, Windows Desktop and ASP.NET Core | Desktop application and local HTTP server | [Runtime](https://github.com/dotnet/runtime), [WPF](https://github.com/dotnet/wpf), [ASP.NET Core](https://github.com/dotnet/aspnetcore) |
| FFmpeg and FFprobe, Gyan essentials, 2026-12-17 | Metadata, thumbnails, conversion, screen and audio encoding | [FFmpeg source archive](https://github.com/FFmpeg/FFmpeg/archive/56e11dfd4ee14ee9984f8bce58006dc173835445.tar.gz), [Windows build](https://github.com/GyanD/codexffmpeg/releases/tag/2026-12-17-git-56e11dfd4e), [included libraries](https://www.gyan.dev/ffmpeg/builds/#libraries) |
| yt-dlp 2026.12.12 | Public video pages and video/audio selection | [Source archive](https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.tar.gz), [dependency licenses](https://github.com/yt-dlp/yt-dlp/blob/2026.12.12/THIRD_PARTY_LICENSES.txt) |
| Node.js 24.24.0 | JavaScript runtime used by yt-dlp | [Source archive](https://nodejs.org/dist/v24.24.0/node-v24.24.0.tar.gz) |

When changing a version, update the download URL, digest, license files and these source links together. Rehearse the full installer before tagging. The installer includes software dependencies. GPU drivers, Windows capture capabilities, TV codecs and service availability still determine which features a particular PC and TV can use.
