# Phos Update | 1.10.0 architecture and release review

**For owner review.** Baseline is the local 1.9.0 Windows pilot at commit `f04b78b`. This document describes proposed work only. No repository, workflow, updater, credential, release or public endpoint has been created.

**Recommendation.** Keep source private. Publish reviewed Windows binaries and signed release instructions to a separate public GitHub distribution repository. Use one per-user installer, a portable ZIP, and a standalone Presenter executable. Both Phos editions should use the same small signed launcher and recovery utility. Stage a complete replacement beside the running version. Only switch versions after an operator chooses Update Now, Phos confirms the room is idle, and every participating process exits normally.

**First release boundary.** Existing 1.9.0 copies cannot fetch their own upgrade. Offer one manual install or one portable extraction with guided import. Prove the next update and its rollback using private candidates before making 1.10.0 the first public update-capable version. Keep the current pilot usable throughout.

## 1. Findings from the existing project

| Evidence | Consequence for 1.10 |
|---|---|
| `build.ps1` and `Presenter/build.ps1` use Windows .NET Framework 4.8, WPF, the in-box C# compiler and Windows metadata. | Keep the runtime for this release. Pin and record every build tool, including the installer compiler. Avoid a simultaneous runtime rewrite. |
| `src/App.cs` reports 1.9.0.0. Presenter’s actual Windows file version is 0.0.0.0, and `Presenter/app.manifest` says 0.1.0.0. Both executables are unsigned. `src/Help.cs` shows three numeric components only. | Use one release identity for both builds, a separate Connect protocol range and proper prerelease display. Sign both final binaries. |
| `tools/make-release.ps1` already allowlists release contents and writes SHA-256 sums. It extracts the version by regex, uses prefix matching, can reuse an existing Presenter without exact version validation, and does not sign the feed. | Reuse the allowlist principle. Require exact versions, matching build provenance, full package hashes and signatures. Prefix matching could accept 1.10.10 when 1.10.1 was requested. |
| `src/App.cs` uses a single-instance mutex with exceptions for command-line modes. The normal close handler tears down Connect, closes output, clears recovery and flushes usage for up to 1.5 seconds. | The updater cannot infer permission from the absence of the mutex. Add a dedicated maintenance gate and an acknowledged, lossless save and shutdown path. |
| `src/Connect.cs`, `ConnectRoom.cs` and `DisplaySafety.cs` distinguish output, local window, a protected black layer, guests and Windows mirroring. | Gate the update using these real states. A black audience window or pending guest is still active. |
| `docs/TESTING.md` and `tools/run-qa.ps1` were untracked at review time. They describe Core, Connect, Capture, Office and other QA groups. | Review and version them before relying on them in CI. The existing test runner rebuilds components, so add a final test pass over the exact signed deliverables. |

### Distribution audit

The local checkout has no configured Git remote or tracked GitHub workflow. I checked the current tree and the existing `dist/Phos-1.9.0-Connect.zip`. This is a preliminary review, not a clearance for publication.

- The ZIP has 18 entries, including two applications and ten sample decks. The checkout tracks 153 decks. The ten packaged decks contain 68 notes XML parts and three embedded PNG files. A limited scan found no matching external relationships, macro projects, creator fields or tested local path and email patterns in those decks. That does not establish redistribution rights. Exclude the entire sample library by default until each included item, notes and image is cleared. Review `docs/SAMPLE-SONGS.md` against the actual files.
- Five tracked development notes matched personal path or name patterns. A limited filename and common credential-pattern scan found no matching tracked key files, usage logs, personal settings or common tokens. Review all history, screenshots, document properties, binary strings, dependencies, private notes, CI output and generated archives before any public source decision. Never upload a working directory, Git history, local backup, raw crash dump or build log as a public asset.
- `LICENSE.txt` still ships an unapproved MIT template with owner and year placeholders. `SECURITY.md` says Phos does not use the network. Several guides suggest bypassing a Windows warning. Replace these statements before shipping. Review all public links, screenshots and credits. Give operators a publisher-verification and support procedure.
- Keep private builds and local QA records out of the public repository. Use synthetic screenshots, generated test content and an explicit allowlist. Inspect the exact ZIP, installer extraction and standalone executable after signing. Unexpected files, unreviewed licenses, embedded credentials, missing provenance or unexpected domains should fail release preparation.

## 2. Technology decision

| Option | Fit | Decision |
|---|---|---|
| Velopack | Strong .NET Framework support, installer, GitHub sources and custom feeds. Its [startup auto-apply is on by default](https://docs.velopack.io/reference/cs/Velopack/VelopackApp). Its [Windows update behavior](https://docs.velopack.io/packaging/operating-systems/windows) replaces the current directory and can terminate processes when blocked. Its [wait-and-apply path](https://docs.velopack.io/integrating/overview) also has a forced exit timeout. | Closest alternative. Benchmark in a disposable proof of concept. Only adopt if pending updates, process termination, live-session races, offline recovery and data isolation can all be controlled and tested. |
| [ClickOnce](https://learn.microsoft.com/en-us/visualstudio/deployment/choosing-a-clickonce-update-strategy?view=vs-2022) | Built-in .NET Framework deployment with startup, background and programmatic checks. | Poor match for one installed and portable recovery design, paired applications and the requested operator-controlled rollback. |
| [MSIX with App Installer](https://learn.microsoft.com/en-us/windows/msix/app-installer/auto-update-and-repair--overview) | Windows-managed installation, repair and updates. | Worth reconsidering for centrally managed churches. OS-managed servicing complicates the live gate and portable edition. |
| Dedicated Phos launcher and updater | More code to maintain. Allows side-by-side versions, no force-close, a shared service gate and offline rollback without the main WPF application. | Preferred for this specific safety requirement. Keep it narrowly scoped, reuse platform verification and installer tools, and require an independent security review before general distribution. |

Use [Inno Setup in non-administrative mode](https://jrsoftware.org/ishelp/topic_setup_privilegesrequired.htm) for initial installation, shortcuts, repair and uninstall. Explicitly disable automatic closing of applications in [installer settings](https://jrsoftware.org/ishelp/topic_setup_closeapplications.htm). Apply the same maintenance lock to repair, uninstall and manual upgrades. Keep user data on uninstall by default. No background Windows service, scheduled install, open inbound update port or system-wide administrator rights.

## 3. Installed and portable layouts

- **Installed** — use `%LOCALAPPDATA%\Programs\Phos\` for the stable entry point, recovery tool and unique build folders. Keep church data under `%LOCALAPPDATA%\Phos\Data\` and transaction state under a separate installation-specific directory. The default scope is one Windows account. Phos profiles remain independent within it.
- **Portable** — use the same launcher, recovery tool and version folders in the extracted Phos folder. Use an explicit portable marker and sibling `Data\` directory. Support in-place updates on tested writable local volumes. On a read-only, unsuitable removable, network or cloud-synced location, offer a verified replacement in a new local directory. Never silently change the data root or claim power-loss safety on an untested filesystem.
- **Managed files** — keep the public entry point `Phos.exe` stable. Inside each version folder put the WPF program, matching `Presenter\PhosPresenter.exe`, required resources and a verified file inventory. Stable shortcuts launch through the bootstrapper. Retain a separately launchable, signed **Phos Recovery** shortcut outside the version folder.
- **Safe initial import** — never install by replacing the legacy folder. Detect known paths and let the operator select the existing Phos folder when necessary. Display the source, destination, profile count and song path before copying. If both old and new data exist, offer a choice and backup. Do not merge by timestamp or delete the originals. A legacy folder containing songs remains a user folder indefinitely.
- **Bootstrap maintenance** — keep the stable shim minimal. Version the updater engine beside the app and give it a compatible protocol. Authenticate any engine upgrade with the existing trust root. An unsupported bootstrap version must stop safely and present a signed repair option. Prove an upgrade of the updater itself before declaring the design complete.

## 4. Data ownership and migration

| Current data | Migration and rollback policy |
|---|---|
| `Phos.settings.txt` beside the executable when writable, otherwise `%LOCALAPPDATA%\Phos\settings.txt` with a legacy local read fallback | Mirror the actual 1.9 read precedence in `src/App.cs`. Preserve original bytes and unknown fields. Validate all profiles, theme, clicker bindings, song folder, Today, named outputs, monitor tokens, aspect, maps and corrections. Keep the existing XML backup formats readable. |
| `Phos.song-use.txt` and `Phos.recovery.xml` follow the effective settings write directory through `NextToSettings`. | Check both possible roots. Preserve append-only usage records without resetting or duplicating them. Validate recovery without activating any output. A normal clean update must not create a false crash-recovery prompt. |
| `Phos.lyrics-cache.txt` can exist locally or in AppData. Logs use AppData. | Retain compatible caches or rebuild them lazily. Keep local logs separate and bounded. Never upload them automatically. |
| Song library, `logo.png`, `logo.jpg`, `logo.jpeg` and manually saved service lists | Leave in place. Preserve links and relative song-map keys. Missing drives and temporarily unavailable network folders must not erase settings. Never include user songs, logos or service lists in a program replacement or cleanup operation. |
| Connect preferences and update preferences | Store durable preferences only. Keep update channel and automatic checking per installation so changing operators cannot silently put a church on Beta. Never persist guest invitations, live grants, verification codes, frames, audio or session keys. |

The existing **Export backup** is a transfer tool. It deliberately excludes machine assignments and other local information. An update needs a separate full state snapshot. Add strict read and write results for maintenance because the existing settings path can tolerate failed writes during normal operation. Copy and validate migrations against a new data generation before swapping. Keep usage history and later service edits independent of a binary rollback. Prefer additive schema changes. If reverse migration could lose data, retain both generations and require an explicit recovery choice.

## 5. Operator experience and live protection

Add **F4 → Software Updates** and a link from About. Use the existing WPF panels, rectangular controls and shared light/dark palette. Keep every control on the operator side. The audience window must have no update UI, web content, dialogs or update-owned overlays.

| Preference | Default | Behavior |
|---|---|---|
| Channel | Stable | Explain Beta and Development before enabling. Keep the selection across operator profile changes. |
| Automatic checks | On in normal installed mode | Schedule after first usable render, on a worker, at most daily with jitter and cached responses. Manual checks work on demand. Document outbound traffic and allow complete opt-out. |
| Background download | Off | Opt-in verified staging only. Pause during service activity and on metered networks. Never arm a restart by downloading. |
| Remind Me Later | 7 days for this version | Hide the notice immediately. Manual check remains available. A newer announcement can supersede the reminder. |

**Example operator notice, illustrative only**

> **Phos 1.10.1 available** · Stable · Release date from verified notes  
> Installed 1.10.0 · Includes a fix for display reconnection.  
> **Update Now**　 **Remind Me Later**　 **What's New**

Put the notice inline on the idle home screen. Show installed and latest verified versions, date of last successful check, last failure separately, channel, progress, previous known-good build, **Check for Updates**, **View Release Notes** and **Restore Previous Version** in settings. Render signed notes as plain text. Show “Unable to check” separately from “Up to date.” After successful restart, confirm the running version privately when safe.

**A single safety decision must serve all entry points.** Integrate it with `App.cs`, `Connect.cs`, `DisplaySafety.cs`, `Readiness.cs`, `Profiles.cs`, `Help.cs` and the launcher. Enforce it inside update, restore, setup and repair logic as well as the UI.

- Hide notices and disable maintenance while a song is in presentation mode, output is enabled or its window exists, a cover, Hold, test pattern or protected fallback is active, a Connect invitation, request or session exists, or a bundled Presenter is running. Include local preview, disconnection fallback and staged service operation. Offer an explicit **Service mode** to suppress interruptions during gaps. Rehearsal, safe mode and test launches must not perform automatic updates.
- If Windows reports duplicated displays or cannot verify isolation, suppress automatic notices. Windows mirroring can expose the whole desktop even with output off. No system toast or modal retry. The updater cannot make an OS-mirrored desktop private.
- **Update Now** starts a verified download. If any protected state begins before installation, defer it and require another click. Never install on exit or next launch merely because a download finished. Require an explicit restart confirmation stating that Phos will close and reopen.
- Immediately before shutdown, atomically reserve maintenance against output activation, new pairing and other processes. Recheck after each asynchronous boundary. Use a per-installation cross-process lock and operation ID. Include separately launched practice and Presenter instances. An independent visitor's copy is outside update control. Never kill a process or call disconnect, Stop output or Black to make an update eligible.
- Save and validate settings, flush queued usage and release application locks gracefully. Failure, cancellation or a timeout cancels maintenance and leaves the running version usable. Never wait for DNS, authentication, certificates or a download on the WPF startup path.

## 6. GitHub distribution and channels

**Private source repository** — retain source, tests, reviewed build scripts, lock files and release workflows. Preserve the local history privately. No church data, secrets or test outputs. Use protected release branches, reviewed workflow changes and restricted Actions permissions.

**Public distribution repository** — start with a fresh, clean history. Include a professional README, signed release artifacts under Releases, small signed channel descriptors, installation and recovery guides, release notes, terms, third-party notices, security policy and bug and feature issue forms. GitHub's automatic source archives will contain the public repository contents. Never push the development tree or fork its private history into this repository.

**Proposed assets** — `Phos-1.10.0-Setup.exe`, `Phos-1.10.0-Portable.zip`, `PhosPresenter-1.10.0.exe`, `Phos-1.10.0-Full.zip` for managed update only, signed release manifest, its detached signature, `SHA256SUMS.txt` and reviewed release notes. Installer, portable and update packages contain the same compatible Presenter. The guest download works alone. Publish no separate test executable.

| Channel | Example | Distribution rule |
|---|---|---|
| Stable | 1.10.0 | Final, explicitly approved release only. Reject prerelease identifiers and every other channel even if GitHub marks them latest. |
| Beta | 1.10.1-beta.2 | Explicit volunteer enrollment. Use a prerelease and signed Beta index. Recommend moving to the corresponding final through explicit Stable selection. |
| Development | 1.10.1-dev.42 | Internal by default. Use private prereleases and an authenticated developer-side download to a local signed staging folder. Development checks that folder. No account token ships in Phos. A public opt-in development feed requires a separate decision. |

Use a single version source and strict SemVer comparison. Generate four numeric Windows version fields, full informational versions, manifests, About labels, package names, feed entries and compatibility ranges. Assign an independent monotonically increasing release sequence. Never reuse a published version or rebuild an existing signed tag. Switching channels cancels incompatible cached downloads. Returning from a higher prerelease to a lower final waits for a qualifying final or requires an explicit recovery operation.

**Feed design.** Use one small signed envelope per public channel at a fixed HTTPS path in the distribution repo. Its signed contents select an immutable release tag and the exact manifest hash. Publish a new pointer only after downloading and validating the public assets. Support conditional reads, strict timeouts and backoff. This avoids repeated unauthenticated release enumeration from shared church IPs, subject to [GitHub's API limits](https://docs.github.com/en/rest/using-the-rest-api/rate-limits-for-the-rest-api). Ignore mutable “latest” and prerelease labels as security signals. [Immutable releases](https://docs.github.com/en/code-security/concepts/supply-chain-security/immutable-releases) protect published assets and tags, while some labels and release text can still change. If a bad release is withdrawn, pause the signed channel with a higher sequence and publish a corrected higher version.

**Presenter.** Add a compatibility handshake before media, independent of shared version strings. Account explicitly for the existing v1 discovery and pairing format. Never assume the 1.9 guest understands new messages. Test old and new combinations, preserve compatible connections and present any mismatch privately before the guest streams. The church can always use the bundled compatible copy. Add Save to USB and verify the copy first. Later add standalone download, copy link and QR for the exact public version only when an approved public address exists. Never include pairing details in a download link. Keep the private LAN workflow available without internet.

## 7. Release command, signing and promotion

One explicitly initiated [manual workflow](https://docs.github.com/en/actions/how-tos/manage-workflow-runs/manually-run-a-workflow) accepts the reviewed source commit, version bump or exact version, channel and release notes. Ordinary commits and pull requests build and test only. A dry run is the default. Publication requires a separate explicit confirmation inside the release process.

1. **Validate.** Require the workflow on a trusted branch, a reviewed commit, a legal next version, channel and clean build inputs. Reserve the version, prevent concurrent publishers and record the source and tool revisions privately.
2. **Build.** Generate version metadata once. Build both applications, launcher and recovery engine on a clean Windows runner. Pin tools and [Actions to full commit hashes](https://docs.github.com/en/actions/reference/security/secure-use). Start with read-only repository permissions. Keep untrusted contributions away from signing credentials.
3. **Test.** Run parser, update policy, migration and packaging tests. Run supported Phos and Presenter suites. Require evidence from an isolated interactive Windows machine for Office, graphics capture and real monitors. Hosted CI passing alone is insufficient. Never use a live church machine as a release runner.
4. **Prepare.** Generate church-facing notes from reviewed changelog entries, with installation requirements, compatibility, fixes, known limitations and recovery instructions. Strip internal links, contributor identifiers and private commit text. Require owner review. Include an artifact inventory and dependency notices.
5. **Sign and seal.** Sign and timestamp executable files first. Build the installer and archives from those exact binaries, then sign the final installer. Compute sizes and SHA-256 over final bytes. Sign the release manifest and channel envelope separately. Test the exact sealed deliverables, including tampering and rollback. Never rebuild after approval.
6. **Approve.** Show the approver the exact version, channel, source revision, asset hashes, notes and test record. Use protected environments with required reviewers where the plan supports them. [GitHub limits required environment reviewers](https://docs.github.com/en/actions/reference/workflows-and-actions/deployments-and-environments) on private Free, Pro and Team repositories. For a solo owner without that feature, have a separate restricted promotion action verify an owner-signed approval for those exact hashes. Keep the signing approval outside ordinary CI. A second click with no permission boundary is insufficient.
7. **Publish.** Use a short-lived [GitHub App installation token](https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-an-installation-access-token-for-a-github-app) scoped to the distribution repository and minimal contents-write access. Create a draft against a clean public-repository commit, upload only approved assets and verify them. Publish with release immutability enabled. Verify the delivered assets as an anonymous client, then advance the signed channel pointer last. A failure before that last step must leave the previous update offer intact.
8. **Record.** Archive checksums, signing identities, notes, test evidence and the rollback procedure privately. Retries resume the same approved artifact set. If an immutable artifact is wrong, issue a new release.

### Trust model

- HTTPS throughout, constrained redirect destinations for GitHub release assets, bounded downloads and strict package names. No embedded tokens, private credentials or secrets in logs. Update checks send no song list, filenames, profiles, device ID or guest information. Document that GitHub sees ordinary web request metadata.
- Use established signing libraries, separately managed release-metadata and Windows publisher identities, and a pinned metadata trust root in the installer and updater. Keep the root offline and release keys in managed or hardware-backed storage. Prefer short-lived workload identity where available. Public verification keys are expected in the client.
- Verify the signed envelope before trusting any field. Bind product, channel, platform, version, release sequence, expiry, launcher requirement, data schema, protocol compatibility, filenames, byte counts, SHA-256 digests, signed notes and approved asset locations. Reject unknown keys, stale or inconsistent releases, modified payloads and unintended downgrades. Verify again immediately before activation. Protect high-water state across rollback. Use dual-trust transitions and rehearse key loss and signer rotation.
- Use [The Update Framework](https://theupdateframework.github.io/specification/latest/) as the reference for trust rotation, expiry, replay and freeze defenses. Evaluate maintained client compatibility before committing to a metadata library. Do not claim TUF compliance without conformance tests. Expired metadata, clock errors and revocation uncertainty block new installs, never ordinary offline startup. Schedule metadata renewal even when no application release is planned.
- Stage only in an access-controlled folder. Reject traversal, reparse points, duplicate or ambiguous paths, unexpected executable content and oversized expansion. Validate signed inventories and Windows signatures before running anything. Do not allow feed-provided commands or arbitrary executable paths.
- Use public-trust Authenticode and trusted timestamps for the setup program, launcher, recovery helper, Phos and Presenter. [SmartScreen can still warn on a newly signed file](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation). Never tell operators to bypass protections.

## 8. Installation, interruption and rollback

**Normal path** — Check → offer → download to a partial file → verify → extract beside the running version → operator confirms restart → reserve maintenance → save and close normally → snapshot final data → activate candidate → launch privately → await health confirmation → commit or recover.

1. Check space for the package, expanded files, data snapshot, previous installation and a safety margin. Use a unique staging folder on the destination volume. Preflight the previous known-good package and inventory, keep it intact and verify the new files before closing Phos.
2. Record each transition in a flushed transaction journal outside application folders. Keep the old program and data generations available until the new version is verified. Switch a single small active-generation record using a same-volume replacement with a backup copy. Do not assume a sequence of directory renames is one atomic operation.
3. Launch with output off and no Connect session. Confirm the expected build, a responsive WPF dispatcher, readable settings, valid schema migration, critical resources and compatible bundled Presenter. A missing songs drive, a slow library scan or unavailable internet is not an installation failure. A process existing is not adequate confirmation.
4. If the candidate crashes or never becomes healthy, stop promotion. If it exited, restore the verified previous generation once and mark the failed build as blocked. Never force-close a running or hung instance. Require operator recovery when ownership or state is ambiguous. Do not allow output or Connect to become active during the short provisional health check. Never automatically activate an unconfirmed update after a power loss.
5. **Phos Recovery** must run directly even if the normal executable or its settings are damaged. It verifies the local known-good copy without internet, explains the available versions, retains a copy of current data, restores the compatible generation and starts privately. If neither copy verifies, offer offline repair from a trusted signed package. Never reset the existing library or use an arbitrary old package as recovery.
6. **Restore Previous Version** invokes the same guarded path. Preserve subsequent service lists, song-use history and new edits. Show a before-and-after summary if any fields require an older snapshot. An explicit local rollback is the only normal exception to downgrade prevention. Suppress re-offering the failed version. Retain the last good build until its successor proves healthy.

| Failure | Required behavior |
|---|---|
| Timeout, HTTP failure, proxy, partial file or offline start | Continue worship. Keep the last successful check time. Discard or safely restart the partial transfer later. |
| Invalid metadata, wrong channel, bad archive, hash or signer mismatch | Reject before installation, keep current version and record a sanitized reason. |
| Full disk, locked file, running Presenter, unavailable backup location or antivirus interference | Defer. Recheck safety and available space. Never kill another application. |
| Service starts during a check or download | Withdraw notices, pause transfers, invalidate restart consent and preserve the session. |
| Power loss or USB removal | On next launch validate journal and both generations. Prefer last confirmed good. Do not rely on a half-written pointer. |
| Failed settings migration, startup or first-frame validation | Restore via the independent recovery path. Retain both datasets and prevent restart loops. |

## 9. Required validation

- **Existing functions.** Repeat the full 1.9 regression suites including 4:3 and 16:9 rendering, 500 opens, verse shortcuts, display reassignment, Hold, covers, local fallback, laptop scaling, audio, guest loss and PowerPoint. Include a 1.9 Presenter compatibility matrix. Reconfirm on real extended and mirrored monitors.
- **Upgrade paths.** Test a clean install, ordinary portable copy, legacy Desktop copy, AppData fallback, two conflicting settings roots, Unicode paths, multiple profiles, read-only directories, many songs, removed drives, files inside the legacy folder, no internet and 1.9 XML backup import. Compare settings semantics, actual song-use rows and user-file hashes before and after upgrade and rollback.
- **Policy.** Simulate a check, notification, download, confirmation, competing launch and restore at every protected state. Inject an incoming guest and a late Start output action at the last possible moment. Assert zero unexpected restarts, audio, output changes, blocked startup or visible audience notifications.
- **Security.** Test valid and invalid signatures, changed checksums, wrong product or platform, stable/prerelease separation, key rotation, replay, expiry, clock skew, redirects, malformed manifests, oversized downloads and unsafe archive paths using controlled fixtures. Check that no update check occurs after opt-out.
- **Recovery.** Interrupt every journal stage, simulate low disk, blocked files, interrupted USB writes, corrupt data, a broken executable, an unresponsive UI and a failed updater upgrade. Start recovery with Phos unable to open and the network unplugged. Restore only the trusted last good copy.
- **Release rehearsal.** Use a private test source with independent test keys, two successive builds and a broken candidate. Exercise a dry run, rejected approval, interrupted publication, anonymous-equivalent download, staged promotion, withdrawal and rollback. Verify installed and portable packages on a clean Windows account. Production keys must never trust test assets.
- **Sign-off.** Include an operator walkthrough on the church computer outside a service and an offline rehearsal with a full service list. Compare cold-start and slide-change performance against 1.9. Any lost data, unapproved restart or audience leak blocks release.

## 10. Costs, ownership and public materials

| Item | Planning allowance |
|---|---|
| Public release distribution | No Phos server or domain. [GitHub Releases](https://docs.github.com/en/repositories/releasing-projects-on-github/about-releases) currently lists no total release bandwidth limit and a limit under 2 GiB per asset. Reconfirm terms at release. |
| GitHub Actions | Use the existing plan's included allowance first. [Published Windows x64 standard runner rate](https://docs.github.com/en/billing/reference/actions-runner-pricing) is USD 0.010 per billable minute beyond allowances. A 20-minute billable build would be about USD 0.20 before storage and other services. Confirm plan, spending limits and retention. |
| Windows signing | [Microsoft Artifact Signing Basic](https://learn.microsoft.com/azure/trusted-signing/how-to-change-sku) lists USD 9.99/month and 5,000 signatures. Check [identity eligibility](https://learn.microsoft.com/en-us/azure/artifact-signing/quickstart) first. Individual public-trust applicants currently need to be in the US or Canada. Otherwise obtain a suitable CA or signing-service quote. |
| Additional costs | Secure metadata-key storage, backups, security review, legal review and hardware testing depend on choices. [Inno Setup](https://jrsoftware.org/isinfo.php) requests a license purchase for commercial use. No paid update-hosting subscription is proposed. |

**Recommended public identity.** A clean downloads repository with a short description, real screenshots made from sanitized examples, supported Windows versions, three obvious downloads, publisher verification, first-run setup, offline behavior, channels, rollback, privacy, support and known limitations. Include a redacted bug template with version, channel, relevant display mode, expected behavior and reproduction steps. Keep security reports private. Never require a congregation's deck, usage log or uncensored screen capture to file a bug.

**Rights.** Keep code private until a separate decision. Choose explicit terms for binary use and sharing, including whether churches may give Presenter to guests. Decide legal owner, contact, attribution, pricing and redistribution rights. Retire the placeholder MIT text before distribution. If source is later opened, review history, dependencies and content rights separately. [GitHub's repository licensing guidance](https://docs.github.com/en/repositories/managing-your-repositorys-settings-and-features/customizing-your-repository/licensing-a-repository) explains why visibility and a license are different decisions.

## 11. Approval and phased roadmap

| Phase | Deliverable | Exit condition |
|---|---|---|
| 0 · Review | This document and decisions below | Owner approves the direction. No public changes. |
| 1 · Feasibility | Private side-by-side launcher and recovery spike, compare Velopack, choose signed metadata library and installer | Demonstrate no forced exits, offline restore with broken app, safe locked-file behavior and a maintainable verification path. |
| 2 · Data and builds | One version source, explicit roots, legacy import, repeatable builds and exact asset inventory | 1.9 data round-trips without loss. Both executables report compatible versions. |
| 3 · Phos Update | WPF panel, signed local test feed, channels, idle checks, service gate, opt-in staging | No update UI or work interrupts service. Network failure cannot block startup. |
| 4 · Installer and recovery | Installer, portable package, USB Presenter copy, transactional switch, independent restore and updater upgrade | Two successful private upgrades and rollback of an intentionally bad build on both layouts. |
| 5 · Release rehearsal | Private workflows, owner approval, signing, tests, clean distribution repo draft and issue templates | Owner reviews exact artifacts, license, cost and audit. No automatic publication. |
| 6 · 1.10.0 | Controlled pilot, owner acceptance, then separate authorization for public release | Practice on the church computer. Publish only on explicit approval. Prove a normal update with the next signed release. |

### Decisions for the owner

1. Approve or revise the proposed launcher, private source and separate public distribution model. Choose the GitHub owner or organization, repository names and who may approve releases. No credentials are needed for the design review.
2. Confirm the publisher's legal identity, contact, binary distribution terms and sample-song policy. Decide independently whether to release source in the future.
3. Choose a Windows signing provider and budget. Complete its identity verification, billing and account security personally. Identify a safe metadata signing and recovery-key custodian. Never send tokens or private keys through chat.
4. Confirm whether your own laptop should use Beta or private Development. Keep the church on Stable. Decide whether public Beta downloads are acceptable and whether churches need multi-Windows-account installs.
5. Authorize repository creation, publishing credentials and the first public release separately when the corresponding phase is ready. Approving research or a private prototype does not authorize publication.
