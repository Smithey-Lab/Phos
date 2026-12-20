# Phos testing desk

All new cases start **Not run**. Work locally with samples, disposable profiles and a disconnected broadcast. Never rehearse on a live feed. Use a second observer or a recording of a synthetic audience feed. Stop for unexpected private content, loss of Black or unintended audio. Use the room's hardware mute or blank if necessary. Stop output can reveal Windows.

## Choosing a run

From the repository root in Windows PowerShell 5.1, use `powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File .\tools\run-qa.ps1 -Suite Plan`. Substitute one suite below only when ready. Omitting the suite prints this guide.

| Suite | Scope |
| --- | --- |
| Checklist | Create a fresh manual.csv only. No builds or tests. |
| Core | Build Phos, hidden desktop notes, screens, help, lyrics, operator stress and both render ratios. |
| Connect | Build Phos and Presenter, synthetic Presenter checks and local loopback integration. |
| Local | Core then Connect. No real Office or native capture suite. |
| Capture | Native test window and silent process audio fixture. Expect a visible topmost window. |
| Office | Real PowerPoint slideshow with a temporary deck and receiver. Save work and close Office presentations first. |

Use an interactive 64-bit Windows session with .NET Framework 4.8, WPF, Windows capture metadata and enough room for a copy of the sample decks per run. Keep only fixtures in Sample Songs. Run one suite at a time. See [Connect](../CONNECT.txt) and [Presenter](../Presenter/README.md) for pilot requirements.

Each execution writes under ignored shots/qa in its own dated folder. The runner copies current source and decks, records input hashes, builds there and logs stage exit codes and durations. It stops on the first error. A missing stage is incomplete. Review the logs for skips and assertion totals before calling a run passed. Keep evidence private, especially guest logs, pictures, pairing details and church files. The copy isolates build artifacts, not Windows, audio devices or network access.

## Earlier evidence

The [Phos chat](codex://threads/01a28ed2-0393-7081-9239-5196c767d6ab) reported 475 checks for 1.9.0. Earlier versions overlap. Do not add their totals or count the later monitor rehearsal twice.

| Prior group | Reported | Repeat via |
| --- | ---: | --- |
| Screen routing, keyboard/help, lyrics, operator | 143 + 83 + 58 + 99 | Core |
| Presenter preview, approval, transport, guarded source | 45 | Connect |
| Native capture and audio fixtures | 13 | Capture |
| Receiver and guest together | 29 | Connect |
| Native PowerPoint | 5 | Office |

Also reported separately were notes parsing, 500 opens, 50 simulated disconnect cycles, 372 private verse jumps and 2,830 rendered frames from 153 decks. Compare like inputs. Rendering alone cannot establish PowerPoint fidelity. The [Features review](codex://threads/01a28f49-be8c-7d12-9af5-bf7e8bae4f53) reported 100 numeric searches across 5,000 synthetic songs in 164 ms, a reference on that machine only. The [Presenter chat](codex://threads/01a2903f-fe4b-7b11-a5f0-9b26d376e3e5) covers the synthetic side. See [status](../Presenter/STATUS.md) and [wire format](CONNECT-WIRE.md).

Prior virtual rehearsals covered three screens, routing, Hold, restored verses, theme and preview pixel comparisons. The Samsung Odyssey G5 rehearsal covered duplication, scaling, fullscreen, private prep, shortcuts, Black, Hold, real Office, song handoff, guest loss and display reconnect. Black was sampled at 1,820 points. Recheck these on changed builds. Two real laptops over Wi-Fi, sustained motion and sound, church equipment and a full service remain separate evidence.

## Rehearsal order

1. Run Local after code changes. Schedule Capture and Office separately when the computer is free. Review logs before hardware work.
2. At home use two laptops, a private network, an external screen and a sample deck with a unique notes marker, editor marker, numbered slides and a timed flash/beep clip. Keep a cable and a local song ready.
3. At church use [first-time setup](../FIRST-TIME-AT-CHURCH.txt), the real clicker, projector, Sony display, sound desk and local OBS recording. Rehearse the actual service length. Use the [quick card](../SUNDAY-QUICK-CARD.txt) for the volunteer trial.
4. Record build, OS, Office version, screen layout, scaling, network, sound route and observer. Mark each row Pass, Fail, Blocked or Not applicable with evidence and a reason. For failures record the first bad step, recovery, repeat rate and retest build. Keep unobserved rows Not run.

P0 protects the audience or essential operation. A failed or unobserved applicable P0 blocks recommending that setup. P1 covers normal workflows. P2 explores limits. For a song-only service evaluate guest coverage separately. These are proposed rehearsal criteria.

## Audience and operator

| ID | Priority | Action | Expected observation |
| --- | --- | --- | --- |
| D01 | P0 | Start with a fresh profile and three displays | Output off, no automatic room assignments |
| D02 | P0 | Start in Duplicate with dummy content, then Extend and recheck | Mirror warning clears only when safe, operator confirms actual screens |
| D03 | P0 | Identify and route projector and Sony independently, then together | Only selected destinations show the pattern, circle and corners intact |
| D04 | P0 | Place audience left of primary at different DPI, start output | Full coverage without taskbar, gap or operator overlap |
| D05 | P0 | Black during a bright slide, advance and change destination | Covered outputs stay black through transitions until intentionally revealed |
| D06 | P0 | Hold, change songs privately, release deliberately | Frozen frame stays constant, correct prepared content follows |
| D07 | P0 | Enable live lock, attempt a protected change, then Black | Protection works and Black remains available |
| D08 | P0 | Remove an active display, reconnect through a different port | No output silently redirected to the operator or a new device |
| D09 | P0 | Sleep and wake while covered, then inspect all outputs | No unintended reveal or silent reassignment |
| D10 | P0 | Record OBS locally during Help, search, F2 and a guest switch | Recording contains audience content only, no private panes |
| D11 | P1 | Compare same live frame across themes, Simple mode and preview | Identical audience pixels at the same resolution |
| D12 | P1 | Resize through 1280x720 at 125%, 1366x768 and high contrast | Previous, Next, Black, focus and next line remain legible and reachable |
| O01 | P0 | Call a number, open privately, then send live | Correct song appears only on the explicit live action |
| O02 | P0 | Use 2 Enter and 2 Tab on a deck where targets differ | Slide 2 and verse 2 land on their distinct targets |
| O03 | P0 | Use USB Page keys in F2, then in private preview | F2 advances live, preview browses privately, Black still works |
| O04 | P1 | Skip verse 2, restore immediately, then repeat with queued restore | Immediate jump and next-advance behavior differ as labeled |
| O05 | P1 | Repeat a chorus, undo a change and return from another song | Sequence and return point match the operator's choices |
| O06 | P1 | Rapidly alternate clicker, keyboard, search and Escape | No double advance, stuck focus or accidental live change |
| O07 | P1 | Reorder Today, include a repeated song and reopen the plan | Both occurrences keep their intended order and verse choices |
| O08 | P1 | Change operator profile, export and import on a spare PC | Preferences restored, physical assignments stay local |
| O09 | P1 | Restore known version 1 and 2 backups, then try a truncated copy | Supported data returns, invalid copy leaves good state intact |
| O10 | P1 | Rehearse in practice mode and compare history before and after | Practice marks and usage do not leak into normal history |
| O11 | P0 | Interrupt a disposable session and relaunch for recovery | Recovery is offered safely without automatically going live |
| O12 | P1 | Train a new volunteer for five minutes and call three songs | Volunteer can find, present, skip a verse and blank without coaching |

## Songs and endurance

| ID | Priority | Action | Expected observation |
| --- | --- | --- | --- |
| L01 | P0 | Compare actual hymns and notation with Office at both ratios | No missing music, clipped text, changed line breaks or lost verse labels |
| L02 | P1 | Try missing fonts, image-only lyrics and transparent backgrounds | Record substitutions and visual differences, no unreadable live slide |
| L03 | P1 | Search duplicate numbers, leading zeros, punctuation and accented names | Correct candidates remain distinguishable by folder or title |
| L04 | P1 | Edit lyrics in a copy, rename it and rebuild the index | New text found, deleted matches disappear |
| L05 | P1 | Use missing, repeated and out-of-range verse markers | Health report identifies affected files and navigation stays usable |
| L06 | P0 | Schedule a missing or corrupt deck beside a valid one | Readiness flags it, current output survives and fallback song opens |
| L07 | P1 | Disconnect removable storage after opening a song | Clear failure on unavailable file, local fallback still works |
| L08 | P1 | Open a read-only library and compare source files afterward | Originals unchanged and save errors understandable |
| L09 | P2 | Time 100 numeric queries in 5,000 dummy entries cold and warm | Record median, slowest and wrong results, compare same hardware |
| L10 | P1 | Run a full service plus 30 minutes, logging memory every 15 minutes | No progressive lag, crash, missed key or unexpected output |
| L11 | P1 | Alternate logo and titles beginning with L, with and without a logo | Shortcut behavior is predictable and title remains accessible |
| L12 | P1 | Open sample PPSX and a permitted real deck with unsupported effects | Document differences and rehearse native Office fallback |

## Guest and sound

| ID | Priority | Action | Expected observation |
| --- | --- | --- | --- |
| G01 | P0 | Pair two laptops on private Wi-Fi without internet, try discovery and manual address | Matching fingerprint and intended room, local pairing works |
| G02 | P0 | Decline one request, try an old code, then a fresh leading-zero code | No rejected session goes live, leading zero retained |
| G03 | P0 | Approve preview while a song is live, advance guest slides | Song unchanged and guest silent until explicitly sent and enabled |
| G04 | P0 | Use guarded slideshow in single-screen and Presenter View modes | No notes, editor, cursor-sensitive private UI or desktop in output |
| G05 | P0 | End show into reused editor window, minimize and close in separate trials | Guard stops sharing before any editor frame reaches audience |
| G06 | P0 | Enable guest sound, toggle Hold and Black separately and together | Both silence guest, clearing one cover respects the other |
| G07 | P0 | Switch guest to song and back with sound enabled | No guest audio over song, no unintended reveal through a cover |
| G08 | P0 | Drop Wi-Fi during live video, restore and wait | Output goes black and silent, guest cannot resume without fresh approval |
| G09 | P0 | Close guest app while live, return to prepared song under Black | Song available before intentional reveal, no stale guest frame |
| G10 | P0 | Pair a second guest while first is live | No takeover or mixed audio without operator action |
| G11 | P0 | Play unrelated app sound while guest audio is enabled | Only intended process reaches the room, no echo or duplicate OBS feed |
| G12 | P1 | Play 10 minutes of timed flash/beep video over Wi-Fi and cable | Log initial and final offset, stalls, measured frame rate and resolution |
| G13 | P1 | Seek, pause, resume and replay embedded video | No stale sound, record delay to resync after each action |
| G14 | P1 | Change output audio device or remove headphones mid-preview | Verify route before going live, video usable with sound disabled |
| G15 | P1 | Use a network with client isolation, then switch to cable backup | Failure understandable, local songs remain usable throughout |
| G16 | P1 | Repeat handoff and disconnection ten times | No stranded session, accumulated delay or automatic reactivation |

## Packaging and future scope

| ID | Priority | Action | Expected observation |
| --- | --- | --- | --- |
| R01 | P0 | Inspect local archive against intended manifest and checksums | Correct pair, no personal settings, cache, history, logs or test binaries |
| R02 | P1 | Extract to a path with spaces on a spare offline PC | Portable launch and sample workflow succeed without development tools |
| R03 | P1 | Upgrade a disposable prior profile, then restore its backup | Plans and preferences recover, screen routing requires local verification |

Deferred until an updater exists, per Features chat. Use local fixtures for offline startup, unavailable release metadata, stable versus beta separation, interrupted downloads, rejected altered packages, rollback, preserved settings and no installation during a service. Verify ordinary development commits never publish. No publishing is part of this plan.
