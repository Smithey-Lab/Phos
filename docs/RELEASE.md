# Phos for Windows

Build and release instructions for Phos and Phos Presenter. Use Windows PowerShell 5.1 on 64-bit Windows with .NET Framework 4.8, Windows metadata, and Git. Public materials live under Distribution. Keep all church files, test corpora, credentials, publisher records and signed binaries outside Git.

## Local verification

- Run `./build.ps1` for a direct development build. It does not check for updates.
- Run `./tools/test-update.ps1` with Phos and Presenter closed. It creates disposable local signed fixtures and exercises the launcher.
- Run `./tools/release.ps1 -Channel Development` with the private test corpus in the ignored Sample Songs directory. This runs Local QA, update tests and the package build. The developer's corpus stays on that machine. Use `-SkipLocalTests` only for private compilation without the corpus. The manual Actions workflow checks recovery and builds development artifacts with read-only permission. It cannot publish.
- Extract the generated portable ZIP to a fresh writable local folder. Launch Phos.exe. The rehearsal key is temporary. A separate development build gets a different key. Never distribute QA packages or install them over a pilot.
- Use `./tools/setup-github.ps1` for a local audit of the two clean Git snapshots in build/github. Add `-Push` to create and push the repositories with GitHub CLI as Smithey-Lab. The original working tree and its previous history remain local. No force pushes. Review future remote changes before syncing.

## Private upgrade rehearsal

On an interactive Windows desktop with Phos and Presenter closed, run `./tools/build-upgrade-pair.ps1` in Windows PowerShell. The script reads the original 1.10.0 snapshot from Git history, rebuilds it and the candidate with one disposable in-memory RSA key, verifies both packages and prints an isolated path. Previous development installations have unrelated keys. They cannot consume these test packages.

For the 1.10.1 rehearsal run `./tools/test-upgrade.ps1 -Pair <path>` from the local checkout with the sample decks available. Test windows will appear. The test opens Settings, checks a local signed feed, confirms an update, uses in-app rollback, upgrades again, and runs standalone recovery. Each transition checks the running program and Presenter versions, settings, usage and a sample deck. It verifies the contents of all four backups. The original 1.10.0 launcher remains in place for this run and can retain an extra copy on repeat installations.

Repeat with `-CandidateLauncher` to check the new launcher and verify that reinstalling identical binaries uses the same directory. App-only updates leave the launcher in place. Fresh installations use the new launcher. Neither rehearsal publishes a release or changes GitHub feeds.

## Release authority

Use the maintained Windows account on the signing workstation. The public key in Update/metadata.pub.xml is pinned in each official installation. The matching RSA key is in the publisher's Windows certificate store. Never send the private key to GitHub. Back it up with a strong password to a separate secure offline device before retiring the workstation. Replacing this key without a planned trust transition will strand older installations. To create an encrypted archive, use ./tools/backup-update-key.ps1 -Destination E:\ with a secure offline drive and store the password separately. Never include the archive in a repository or installation.

Publishing uses a separate explicit command. Ordinary pushes and the verification workflow never deliver updates. Use a unique, increasing three-part version number across Stable and Beta. Review changes, test on Windows, and write a short release note in UTF-8. Close Phos and Presenter. The signing workstation must have the separate local regression corpus.

```powershell
# Example for a future version. Omit -Publish and -ConfirmTag to build and verify only.
./tools/ship.ps1 -Version 1.10.3 -Notes ./docs/1.10.3.md -Publish -ConfirmTag v1.10.3
```

Use -Channel Beta and a tag ending in -beta for volunteer testers. The script updates version files, snapshots the source and local test corpus, runs local tests, builds packages, signs the feed and checksums, verifies a draft's asset list and hashes, publishes and advances the channel. First releases use signed metadata only. To add Windows Authenticode later, use release.ps1 with separate publisher and metadata thumbprints and an HTTPS timestamp URL instead of -MetadataOnly.

Keep the contents of each original dist release folder unchanged. After an interrupted upload, review the draft and use the following command with the original folder. No asset overwrites are allowed. Without -Publish the command only verifies the package.

```powershell
./tools/promote.ps1 -Folder $folder -ConfirmTag v1.10.2 -Publish
```

Signed channels expire after 90 days. For quiet periods, refresh the current channel within 75 days using the original folder. This updates the signature and issue time while retaining the same version and package. Expiration only affects checks. Installed copies still run, and checks resume when a valid channel is available.

```powershell
./tools/promote.ps1 -Folder $folder -ConfirmTag v1.10.2 -Refresh -Publish
```

## Recovery and limits

Installed preferences and usage are under %LOCALAPPDATA%/Phos/Data. Portable installs use Data next to the launcher. The per-user setup creates shortcuts and never overwrites an installation. Fresh installs offer to copy legacy Phos.settings.txt or settings.txt and the accompanying usage history. Existing data is retained. External libraries, logos and exported lists are left in place. Back up the old folder separately before pilot migration.

Close all Phos and Presenter processes. Run PhosRecovery.exe to return to the previous local version. Backups holds data snapshots. A failed startup restores the prior settings and leaves the version pointer unchanged. A hung process is never killed. Close it and relaunch to recover. Do not use a shared or synced install location. The first bootstrapper does not update itself. Keep changes to the data schema backward compatible. No public release until the owner has approved a real signed rehearsal, Windows installation and a church test.
