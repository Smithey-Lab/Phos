# Phos

Windows presentation software for churches that already keep songs in PowerPoint. Find a hymn by number, choose the verses, and preview each slide before starting audience output. A guest can share a presentation over a private network with Phos Presenter.

## Downloads

[Stable releases](https://github.com/Smithey-Lab/Phos-Releases/releases/latest) · [All releases and test builds](https://github.com/Smithey-Lab/Phos-Releases/releases)

Choose a release asset below. GitHub's automatic source archives do not install Phos. The [application source](https://github.com/Smithey-Lab/Phos) is available under the [MIT license](LICENSE.txt). No songs are included.

| Choose | For |
| --- | --- |
| Phos-Setup | A church computer running Windows with .NET Framework 4.8 |
| Phos-Portable | A writable local folder. Extract the whole archive before opening Phos.exe |
| PhosPresenter.exe | A guest presenting from a supported Windows computer |
| Phos-Update | Managed by Phos. Leave this file to Software Updates |

The first release uses signed update metadata and SHA-256 checksums. Windows may report an unknown publisher because the executables have no Authenticode signature. Only download from this repository. Compare the file's SHA-256 hash with SHA256SUMS.txt before installing. Respect your computer's security policy. Stop if a hash differs.

## Before the first service

1. Keep your song folder and backups. Choose the existing folder in Phos. You supply your own slides and permissions.
2. Set Windows to Extend, choose the audience screen and test it before people arrive.
3. Search by song number. Review the preview and start output when ready.
4. For a guest, use Connect on a trusted private network. Approve the guest and check the preview before going live.

## Maintenance

Use **Settings → Software Updates** outside worship. Keep church computers on Stable. Beta is for volunteers. Phos can present local songs offline. Automatic checks contact GitHub for release information. No song files or settings are uploaded by the updater.

Use **Restore Previous Version** if needed. If the app cannot open, close Phos and Presenter, then open **Phos Recovery** from Start or run **PhosRecovery.exe** in the portable folder. Keep the entire folder together.

[Report a problem](https://github.com/Smithey-Lab/Phos-Releases/issues/new/choose) · [Security reports](SECURITY.md) · [Change history](CHANGELOG.md)
