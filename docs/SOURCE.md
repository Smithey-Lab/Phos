# Phos

Phos is a Windows desktop app for churches that project songs from existing PowerPoint slides. Type the song number, preview a verse, and choose when to send it to the congregation. Phos Connect lets an operator approve and preview a guest's presentation over a private local network.

[Download Phos and Presenter](https://github.com/Smithey-Lab/Phos-Releases/releases/latest) · [Installation and recovery](https://github.com/Smithey-Lab/Phos-Releases) · [Report a problem](https://github.com/Smithey-Lab/Phos-Releases/issues/new/choose)

## Build your own copy

Use Windows PowerShell 5.1 with .NET Framework 4.8. Run `./build.ps1`, then open `build/Phos.exe`. For Presenter, run `./Presenter/build.ps1 -Test` on a Windows system with capture metadata. No songs are distributed. Select your own PowerPoint folder.

The ordinary source build has no update service configured. Official downloads verify signed updates against the release public key. Forks should use their own signing identity and distribution endpoints.

## Tests

Run `./tools/test-update.ps1` with Phos closed to check recovery using disposable programs. The manual verification workflow builds development packages without any publisher secrets. The complete local regression suite uses a separate deck collection that is excluded from this repository. See [testing](docs/TESTING.md) and [releases](docs/RELEASE.md).

## License

Phos and Phos Presenter are available under the [MIT license](LICENSE.txt). This covers the software. Supply your own songs and permissions.
