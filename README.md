# DYDUŚ

**Definitely Yours Driver Updater Software.** Open-source driver updater for Windows 10/11. No ads, no tracking.

DYDUŚ scans your hardware, finds newer drivers from official sources (Windows Update, the Microsoft Update Catalog and the hardware vendors themselves) and installs them through the standard Windows Plug and Play mechanism. It is a free and honest alternative to commercial driver updaters.

> **Status: early development.** Nothing usable yet. Do not run it on a machine you care about.

## Principles

- **Correct matching first.** A driver is offered only if it matches the device's hardware IDs. No downgrades. OEM drivers are not replaced by generic ones by default. Boot-critical devices (storage controllers) are excluded from automatic installation by default.
- **Official sources only.** No third-party driver packs. Every download is checked: HTTPS, Authenticode signature with the expected publisher, SHA-256 where the source provides it.
- **Safety net.** A restore point and a backup of the current drivers before anything is installed.
- **Respect for the user.** No telemetry, no ads, no background services, no autostart. The scan starts only when you click.

## Building

Requirements: Windows 10/11 and the .NET 10 SDK.

```powershell
dotnet build Dydus.slnx
dotnet test --solution Dydus.slnx
dotnet run --project src/Dydus.Cli -- --version
```

## License

[GPL-3.0-or-later](LICENSE).
