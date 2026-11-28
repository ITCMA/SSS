# Versioning and compatibility

[Deutsch](COMPATIBILITY.de.md)

SSS uses [Semantic Versioning](https://semver.org): `MAJOR.MINOR.PATCH`. This page says what is stable since 1.0.0 and what may still change.

## What is part of the stable surface

| Surface | Promise |
|---|---|
| Keys, defaults and meaning in `sss.config.json` ([configuration reference](CONFIGURATION.md)) | A key is not renamed, removed or given a different meaning in a minor or patch release. Removal happens only in a major release, after a deprecation notice in the changelog and a warning in the Status tab. |
| Switches of `install.ps1`, `Install-SssJea.ps1`, `Register-SssShadow.ps1`, `Test-SssSetup.ps1`, `Test-SssCitrix.ps1` | Same rule as configuration keys. |
| The audit trail (`audit-*.jsonl`): field names and the meaning of `action` and `result` | Existing fields stay. New fields and new `action` values may be added in minor releases; consumers must ignore fields they do not know. |
| `GET /healthz` (status values `ok`, `degraded`, `unavailable`, HTTP 200 or 503) | Stable. |
| Upgrading with `install.ps1 -Update` from any 1.x release to a later 1.x release, with rollback | Supported and tested. |

## What is not stable

- The web interface API under `/api/...`. It belongs to the bundled interface and may change in any release. If you need to integrate, open an issue so a supported endpoint can be added.
- Translations, wording and layout of the interface.
- The structure of the expert view (groups, series, tables), because it follows what Citrix delivers.
- The JEA endpoint's command names and parameters. After an SSS update that changes them the release notes say so, and `Install-SssJea.ps1` has to be run again on the VDAs. Older endpoints keep working for the features they support.
- Internal file names, log texts and the PowerShell worker protocol.

## Preview and internal

These are outside the promise above.

| Part | Status |
|---|---|
| [Citrix Cloud](CLOUD.md), keys `Sss:Citrix:Cloud:*` | **Preview**: not yet tested against a real tenant; keys and behaviour may change in a minor release |
| [Several Delivery Controllers](CONTROLLERS.md) and [several web servers](MULTI-SERVER.md) | **Preview**: implemented and unit-tested, not yet verified on a real site; the configuration keys stay, behaviour may change |
| Detection and findings for Citrix Profile Management | **Preview** |
| Drives shown in the [HDX tab](HDX.md) | experimental: what the VDA reveals differs between versions |
| `Sss:Auth:Dev*`, `Sss:Citrix:SnapinOverride`, `Sss:Citrix:WorkerScript` | internal (development and tests); no promise |

`Sss:Helpdesk:Group` stays for existing installations and means helpdesk level 3. `Sss:Citrix:Monitor:BaseUrl` and `BaseUrls` both stay.

Languages: English and German are maintained; French, Spanish and Chinese are machine-translated.

## Coming from 0.4.x

No configuration key was renamed or removed. Run `install.ps1 -Update` on the SSS server, **`Install-SssJea.ps1` again on every VDA** (security and HDX changes) and `Register-SssShadow.ps1` again on helpdesk PCs. If you set `Streams` on an audit destination to one stream, it now receives only that one.

## Supported environments

| Component | Supported |
|---|---|
| Citrix Virtual Apps and Desktops | 2203, 2402, 2507, 2607 (LTSR) and later current releases; field names are checked with `Test-SssCitrix.ps1` |
| SSS server | Windows Server 2016 or later with IIS, ASP.NET Core Module V2 |
| VDAs (process control only) | Windows Server 2016 or later, Windows PowerShell 5.1, WinRM |
| Browsers | current Chrome, Edge, Firefox, Safari |

A release is supported until the next minor release is out; security fixes go to the latest release. See [SECURITY.md](../SECURITY.md).

## How to update

1. Read the changelog entry of the new release.
2. Download the zip and check the `.sha256` file.
3. `.\install.ps1 -Update` on every SSS server, one after the other. The previous version stays in `<install folder>.previous` and is restored by itself if the new one does not answer.
4. `.\Test-SssSetup.ps1`. If the release notes say the VDA endpoint changed, run `Install-SssJea.ps1` again on the VDAs.
