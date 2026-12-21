# Phos for Windows

Private source and build instructions for Phos and Phos Presenter. Use Windows PowerShell 5.1 on 64-bit Windows with .NET Framework 4.8, Windows metadata, and Git. Public materials live under Distribution. Keep all church files, test corpora, credentials, publisher records and signed binaries outside Git.

## Local verification

- Run `./build.ps1` for a direct development build. It does not check for updates.
- Run `./tools/test-update.ps1` with Phos and Presenter closed. It creates disposable local signed fixtures and exercises the launcher.
- Run `./tools/release.ps1 -Channel Development` with the private test corpus in the ignored Sample Songs directory. This runs Local QA, update tests and the package build. The developer's corpus stays on that machine. Use `-SkipLocalTests` only for private compilation without the corpus. The manual Actions workflow checks recovery and builds development artifacts with read-only permission. It cannot publish.
- Extract the generated portable ZIP to a fresh writable local folder. Launch Phos.exe. The rehearsal key is temporary. A separate development build gets a different key. Never distribute QA packages or install them over a pilot.
- Use `./tools/setup-github.ps1` for a local audit of the two clean Git snapshots in build/github. Add `-Push` to create and push the repositories with GitHub CLI as Smithey-Lab. The original working tree and its previous history remain local. No force pushes. Review future remote changes before syncing.

## Private upgrade rehearsal

On an interactive Windows desktop with Phos and Presenter closed, run `./tools/build-upgrade-pair.ps1` in Windows PowerShell. The script reads the original 1.10.0 snapshot from the private Git history, rebuilds it and the candidate with one disposable in-memory RSA key, verifies both packages and prints an isolated path. Previous development installations have unrelated keys. They cannot consume these test packages.

For the 1.10.1 rehearsal run `./tools/test-upgrade.ps1 -Pair <path>` from the local checkout with the sample decks available. Test windows will appear. The test opens Settings, checks a local signed feed, confirms an update, uses in-app rollback, upgrades again, and runs standalone recovery. Each transition checks the running program and Presenter versions, settings, usage and a sample deck. It verifies the contents of all four backups. The original 1.10.0 launcher remains in place for this run and can retain an extra copy on repeat installations.

Repeat with `-CandidateLauncher` to check the new launcher and verify that reinstalling identical binaries uses the same directory. App-only updates leave the launcher in place. Fresh installations use the new launcher. Neither rehearsal publishes a release or changes GitHub feeds.

## Release authority

Use a dedicated Windows signing account. Enroll a separate non-exportable RSA signing key (at least 3072 bits) for metadata in CurrentUser/My. Protect it and arrange recovery before releasing. Keep the same public metadata key across builds. Key replacement requires a planned trust transition. Use a trusted code-signing certificate in the same user's certificate store with Windows SDK signtool and the publisher's HTTPS timestamp service. Keep the private keys out of GitHub and Phos. Confirm publisher identity, distribution rights, third-party notices and reviewed terms first.

Use `./tools/set-version.ps1 1.10.1` for the next build. Allocate each release a unique increasing three-part number, including Beta. Stable and Beta have distinct signed feeds. A Beta build needs a subsequent higher Stable version to return automatically to Stable. Development is local only. Place a signed development.xml and the matching update ZIP under Development next to the launcher for private staged checks.

From a reviewed checkout with the local corpus, run the following in Windows PowerShell with your environment variables set to the certificate thumbprints, timestamp service and reviewed local documents.

```powershell
./tools/release.ps1 -Channel Stable -MetadataThumbprint $env:PHOS_METADATA -PublisherThumbprint $env:PHOS_PUBLISHER -TimestampUrl $env:PHOS_TIMESTAMP -ApprovedTerms $env:PHOS_TERMS -Notes $env:PHOS_NOTES
```

Review the outputs in dist. Verify all Windows signatures, asset contents, manual checklist, migration, live protection, recovery, real display routing, Presenter and service rehearsal. Only after approval, repeat with `-Publish -ConfirmTag v1.10.0` for the initial stable release. This rebuilds, tests and signs before creating a draft, publishing it and advancing channels/stable.xml. For Beta use the exact tag vX.Y.Z-beta. The CLI account must have write access to Phos-Releases. No release secrets are stored in Actions. No pushes trigger releases. If promotion fails, verify the existing release and upload its signed feed separately. Never reuse a released version or edit signed metadata. Feeds currently expire after 90 days. Reissue signed metadata before expiry or release a newer build.

## Recovery and limits

Installed preferences and usage are under %LOCALAPPDATA%/Phos/Data. Portable installs use Data next to the launcher. The per-user setup creates shortcuts and never overwrites an installation. Fresh installs offer to copy legacy Phos.settings.txt or settings.txt and the accompanying usage history. Existing data is retained. External libraries, logos and exported lists are left in place. Back up the old folder separately before pilot migration.

Close all Phos and Presenter processes. Run PhosRecovery.exe to return to the previous local version. Backups holds data snapshots. A failed startup restores the prior settings and leaves the version pointer unchanged. A hung process is never killed. Close it and relaunch to recover. Do not use a shared or synced install location. The first bootstrapper does not update itself. Keep changes to the data schema backward compatible. No public release until the owner has approved a real signed rehearsal, Windows installation and a church test.
