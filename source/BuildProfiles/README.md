# Game build profiles

`current.json` is the authored definition for the Korean CE executable with
runtime patches and Native features enabled.
It binds the exact EXE SHA-256 to a layout ID, Native ABI contract, shared addresses
and storage offsets, exact original function signatures, and the hashes of the
embedded runtime patch and trait-list relocation resources.

Only product-embedded profiles enter `GameBuildProfiles`. User preferences,
`allowed_builds.txt`, and discovered pointers cannot register a verified profile.
The data profile in `GameBuildProfiles` binds another exact EXE hash to its
world pointer, session checks, and independently reviewed field write guards.
It also records the original ability table and rule table code guards. Rule
table writes require a stable paused session, original executable code, and
writable data pages. Rule preferences are stored by EXE hash for this profile,
separately from the legacy profile file.
An unregistered EXE can first connect as a reader only after a unique session
match and the live world checks. Automatic review currently has per-field and
per-table evidence only for the November layout. It samples the paused game
twice, requires the corresponding code and dependencies, and limits edits to
a subset of scalar fields and stable rule tables. Abilities require the original
growth table and paired experience. The common codec is required by every rule
group. Only the data and rule paths receive the resulting process, session and
storage scope. This review alone cannot enable runtime patches, commands or Native
modules. Review logs have no authority. Imported rule overrides
require a matching catalog and dataset binding and keep automatic application off.

Both layouts also support a passive inspection of 11 commands, the AI trees
and extension, three runtime features, and the season and environment bundles.
The reference edition supplies comparison data only. The original adapter uses
function prefixes and its world clock check. The November adapter checks the
mapped function hashes. A redirected frame or AI selector requires separate
ownership checks. Neither exceptional state proves that the game was updated.
Two samples must agree within the same paused session and storage. A different
signature, an incomplete read and changing samples have distinct results.
The editor saves the latest evidence under
`compatibility/reviews/<EXE SHA-256>.advanced.json`. A match grants no
permissions. Execution, recovery and visible effects require separate evidence.
Refresh or reconnect to inspect again.

For a matching calendar, AI tree, AI extension or runtime check, the editor
compares two copies of the relevant memory and closes the read handle before
replaying changes. The sparse copy rejects unmapped reads and writes, conflicts
between overlapping ranges, and aliases with scratch storage. Calendar replay
preserves the hour. AI replay uses the guide limits, record identities, linked
slots and byte-exact undo. The extension checks a copied selector table and
settings with an inert token. It never runs the AI. Runtime replay requires
the complete original configuration. It exercises eight non-default settings
combinations through the production transaction and recovery code. A mode can
contribute to more than one feature count.

Each check records its original evidence and a separate `Verification` object.
`Isolation.State = Restored` describes only a verified change and reversal on
a copy. `LiveExecution` and `LiveRecovery` start at `NotRun`. The editor never
imports these reports as permissions. The developer menu remains local-only.

On the November reader path, a user can explicitly start the AI editor,
selector, or runtime round trip after the data review and isolated checks.
A fresh preflight and postflight must agree on the exact rows, digest and
read counts. The issuer checks the active process, storage, world and clock,
then issues a separate in-memory permit for that operation. The trial identity
expires even on failure. No edition, native command, or bridge is registered.
The original per-operation checks remain mandatory. Selector changes cover
only the supply toggle with the default return and delegation settings. The
runtime matrix requires all eight combinations and a verified ability table.
Its manual application excludes officer data, conversions and save recovery.
Refresh, disconnect and world replacement revoke the permits. Revert manually
applied settings before leaving the verified session.

The registered developer command suite checks a fresh snapshot against each
specific target. Camera arrival and a title-to-play transition recorded in a
separate boundary journal do not imply rollback. The render trial records
each controller generation and restoration separately. A frame acknowledgement
does not establish the visible result. No command or native test starts during
automatic inspection.

The local developer menu also offers five independent round trips for the
November build and matching November reader sessions. The user selects one
operation in a paused game. The calendar requires successful isolated replay
and both code guards. The transaction changes one day in the same month and
compares the five clock bytes and eight bytes on each side before resuming.
The camera requires the original frame slot, an idle pose at a unique tile
center, a stable scene and unchanged user input. The outbound and return
flights use the existing camera path. Loss of control prevents another move.
The camera result checks the original coordinates and frame dispatch. Published
frame allocations retain their existing lifetime.

The local developer menu has a separate reload check for the nine remaining
commands. On the November edition or a compatible November reader, select one
target in a paused test game and confirm one operation. The editor neither
captures frames nor sends input to the game. It checks window responsiveness,
the original update entry, code and page guards, and the existing frame call's
completion. It checks the command-specific result independently. A hidden item
must enter the held-item list. A new one-month alliance must change both sides.
Other routes are an unowned city grant with retained values, capture, same-force
transfer of a stationary corps leader, free revival with death year set to the
following year, automatic-slot independence, one non-player surrender, and
leaving spectator mode.

After execution, the user returns to the title without saving, then manually
loads the same game. The editor pauses automatic settings and observes the
state stack in the same process. Each of the three checkpoints needs two
stable samples. The restored record digest must match the original, including
the clock, player, map, named records and catalog. An address alone cannot
establish recovery. Changes to raw record bytes can withhold a result even if
the displayed values look identical. The check covers the sampled state only.

The post-load data and command checks must pass again. Cancellation or an
error can leave the game changed. Reload without saving before continuing.
No check edits save files, starts another command or initiates a load.

### Accumulating verified commands

The local developer build saves one receipt per successful command and game
executable SHA-256. The path under the editor data directory is
`seasons/compatibility/command-receipts/<exe-sha256>/<command>.dpapi`.
Windows DPAPI protects the payload for the current user. The file checksum
also detects truncated or extended envelopes. The editor verifies a temporary
file before renaming it. The Windows account is the trust boundary. This
mechanism does not defend against a program acting as that user.

The receipt holds the trial time, both successful outcomes, read count and
command contract. The contract covers the reference layout, session, relative
class and frame bindings, function hashes, globals, applicable field guards
and rule revision. Update the relevant revision in `ReloadRecord.cs` when
changing execution or recovery semantics. Keep the file format and shared
rules versioned separately. No target, world pointer, process identity or
permit is imported. Diagnostic reports and previous logs cannot supply trials.

Process changes discard all in-memory evidence and permits. On connection
the editor first checks that executable's receipts. In a paused game it runs
the normal double inspection, checks the command's full pinned code and
live pointer relationships, and builds new evidence using current addresses.
The original absolute comparison still applies within that process. Commands
with a mismatched contract, missing checks or invalid records remain blocked.
Fresh data scope, two stable world samples, frame and target checks are
required before granting access. This path performs no live command.

A refresh, title transition or world replacement revokes the old permits.
The editor checks the new world independently. A retry or use withdraws its
old file after read-only preparation, just before the first write to game
state or publication of the prepared frame. Cancellation or a refused route
during preparation preserves the receipt and Undo history. Invalid proof
still revokes access. Successful use can put back the
same receipt with its original time. Only a successful trial and recovery
can create a new one. A reset affects only the selected command and version.

The command overview distinguishes execution and restoration history from
current availability. A missing target or an incompatible player mode can
hold a verified operation. A failed dependency holds the affected commands.
Only successful checks can issue permits for an unregistered reader in the
new world. The user still chooses one target and confirms each use. Execution
revalidates its own plan, scope and code. The normal editor does not receive
a new command profile. The two registered editions retain their normal routes.

### Reusing direct evidence across builds

The local developer build can consult another build's protected, direct
trial when an unregistered reader matches the November layout. The two
registered editions never import trials. A version 1 receipt without a
fingerprint requires the original executable, unchanged rules and a fresh
live measurement. This measurement is pinned in memory for the permit and
never upgrades the stored record. Invalid local receipts prevent fallback.

Every new version 2 receipt requires a stable fingerprint from the trial.
An unavailable measurement and a mismatch between successive reads have
distinct failure states. Neither can authorize a trial or produce a receipt.
The editor verifies the file hash, layout constants, class bindings, relevant
field offsets and widths, and feature rules. It reads the declared code
ranges twice from the loaded module. The executable's x64 exception table
extends short guards to the containing function or bounded leaf region.
Runtime constants and reserved slots retain their specific page checks.
The existing contracts cover the reference code hashes, relative bindings,
runtime tables, native bundles and rule revisions. Each visual operation
still requires its own screen metrics and current resource digest.

Discovery selects the most recent matching direct record for each operation.
It cannot grant access. The ordinary paused-world review reruns all required
code, data, isolation and target checks against the new process. The scope
continues to include the new executable hash. Missing evidence, changed
dependencies or incomplete restoration block reuse. These checks cover
declared dependencies and observed state. They cannot establish the behavior
of unobserved game code or the visible effect on a new scene.

A previous receipt is never copied into the target's direct store.
Clearing or retrying a trial blocks imports for that target build and
operation under `seasons/compatibility/transfer-blocks`. Command and display
use also set the block before dispatch. A successful use releases it only
while the original protected receipt remains unchanged. Neither reuse nor
a diagnostic report can renew an original verification.
An unreadable, damaged or mismatched transfer block holds just that
operation. Failure to enumerate the entire store prevents discovery.

Permits retain the original fingerprint and remeasure its scope before
mutation. A transferred command proof keeps the source even after a rebind.
If the original receipt is removed, replaced or unreadable, restoration
discards the borrowed proof and keeps the transfer block. A failed save of
a direct trial can retain the current process's evidence.

Player-dependent trials require a playable force and an active ruler in a
numbered district whose leader serves in that district. A city with an
unreadable district is ineligible for a grant. Transfers to gates require
the county centre owner to match the destination district through dispatch.
Captivity checks ownership of the receiving base and release of prior posts
visible in the snapshot. A captured or relocated district leader requires a
valid successor or a confirmed empty former district. A surrender pins the
player and both rulers through dispatch. It requires complete gate and
district coverage, transfer of all source cities and gates to the recipient,
and no remaining source ruler, active districts or serving officers.
Prisoners can retain a former district number. Previous grant, captivity,
transfer and surrender contracts require new trials.

The local developer menu offers separate manual recovery for an owned
selector or runtime patch on an unregistered build. Windows user protection
binds each record to the process, start time, module and executable. The
editor rechecks the paused world, actual bytes and allocation before undoing
the change. Recovery cannot enable a feature or change officers or saves.
Disabling the selector restores its original table and flags. Published
allocations remain alive because the game can retain references to them.
The protected selector record distinguishes installation, active use and
verified detachment. Unconfirmed recovery preserves the evidence. With the
original selector restored, a later enable reuses the same allocation after
checking process ownership, page protections, code, table, tree and flags
under the process freeze. A mismatch stops the operation before writing.
Feature review checks the same retained allocation in both samples. A
different selector or unverifiable retained allocation after detachment
requires a game restart. The editor preserves the ownership record and
withholds only the extension permit.
Only exact verified bytes of an owned runtime mode are normalized for code
comparison. Recovery is independent of transferable trial history.

### Rechecking advanced features after restart

The local developer build also protects one receipt per AI settings, AI
extension, runtime, date, camera, season, rain or snow trial under
`seasons/compatibility/feature-receipts/<exe-sha256>/<trial>.dpapi`.
These use the same Windows user scope and leave all nine command files
intact. Old logs cannot seed a new receipt. Verification time, completed
checks, execution and recovery outcomes, and hashes identify the feature's
rules and expected checks. Visual receipts also retain numeric screen
metrics and a digest of the renderer materials and scene resources. They
contain no screenshots, absolute pointers, saved games or reusable permits.

When a game is paused, the editor compares two current inspections, checks
the current data scope, and reruns the applicable isolation checks. Runtime
requires the original tables, code and memory protections for all eight
modes. Date requires matching clock values and a writable date range.
Camera requires a stable idle pose and a valid route from a tile center.
Visual checks validate the current scene, frame updates, resources and
any resident native bundles. They do not repeat the original screen trial.

Only matching features can receive new permits for the current process and
world on a compatible unregistered build. An unavailable target can be
checked again by refreshing when paused. Neither the automatic review nor
deleting a receipt applies any game changes. A confirmed new trial withdraws
the old receipt first. Each display use also withdraws its own receipt until
clean recovery. The two registered builds keep their usual access checks.

Season, rain and snow are separate visual operations. Weather requires the
renderer and environment bundles together. The native session must acknowledge
the exact mode and restore its own generation. A game-client-only comparison
samples three frames in each of the original, enabled and restored states.
It rejects missing frames, low contrast, motion in the baseline, insufficient
coverage and residual changes. Raw captures stay in memory. A weather trial
also requires an eligible region reporting the selected precipitation and an
advancing frame count. These checks describe the observed scene and date only.
The local menu can enable one verified effect for the current connection.
It cannot use that permission for movement, morale, disaster tests or other
weather settings. A failed teardown retains the controllers for a recovery
retry. Permit issuance, client capture and the trial UI are excluded from
public packages. No verification writes saves or advances the game.

The offline command replay in `VerifyCompatibility.ps1` additionally runs
the calendar and transfer helpers in both directions on the two pinned images.
It compares the full record after each call and the image digest at the end.
These helper checks do not establish gameplay effects for a full command.

The data profile is independent of the full runtime patch registry.
Linked officer transfers, officer likes/dislikes, and bilateral force friendships
use separately reviewed serializer fields. Force array edits check both the
parent record serializer and the nested array serializer. The service value at
officer `+0x1BE` is two bytes; the merit at `+0x1C0` must remain separate.
`Reverse/editor_linked_fields_audit.py` replays both pinned captures offline at
archive IO boundaries and checks widths/counts against the regression vector.
`Reverse/editor_complete_fields_audit.py` extends this to every ordinary editor
field, nested officer/unit arrays, the native military-cap jump table, and the
play-record singleton/unlock/ancient-officer mapping. Archive IO and the unlock
eligibility query are explicit boundaries; fixture success is not live gameplay
or save/load validation. `CompleteEditorCoverageTests` derives fields from their
definitions and requires admission, matching native widths and exact code pins.
City/gate morale, officer compatibility, and personality effect kinds are bytes;
neighboring bytes must survive edits and Undo. Military balances retain their
force/leader/current-cap guard, and personality retargeting authenticates the
current holders before clearing their activation bits.

Both registered builds have reviewed settings-migration routes. Rule imports
still require matching schemas, catalogs and record IDs, retain target defaults,
and disable automatic application. Runtime imports copy only user settings.
Startup preparation hashes the installed executable, selects that build's
settings file, and rechecks the launched identity and original runtime bytes.
The approved live basic-field trial remains limited to its original 34 fields.
`november2026.json` binds the same newer executable to its own season and
environment Native contract, with separately pinned bridges and original code.
Runtime rules use an independently pinned patch and trait-list profile for that
executable. Its camera command has a separate native guard. AI uses an
independent stock tree digest and versioned decision map for that executable.
An unregistered executable may use a read-only session when the required
RTTI exists and exactly one registered pair of session code guards matches.
The live state stack, world root, table storage and required record checks
must still pass. This path supplies no write, patch, command, Native or
automatic settings permissions. Both registered profiles share a checked
table layout. Each retains its own session and world pointer.

For the November data profile, a field needs its full chain of guards.
Each rule table checks its own original code and the common codec. Policy
and policy effects are checked together. A missing table keeps its saved
edits on hold. The explicit partial schema allows a first baseline without
formation and gains the formation catalog only after a stable paused read.
Imports keep unavailable entries out of the merge and disable auto-apply.

Adding an EXE hash is not sufficient to support another game version: review its
layout/ABI and dependencies, add the appropriate generated adapter and Native
bundle, and validate that version independently. Matching RTTI names or a unique
function-search candidate does not certify a record layout or calling convention.

## Generate and verify

Run with a Python 3 interpreter; the generator needs only the standard library:

```text
python source/BuildProfiles/generate.py
python source/BuildProfiles/generate.py --check
python source/BuildProfiles/test_generate.py
```

The generator validates signature/guard agreement and resource hashes before
writing `GameBuildFacts.g.cs`, the identical bridge headers, and exact signature
headers. `generated.lock.json` records the output hashes. `Validate.ps1` requires
the exact definition, output inventory, output bytes, and resource bytes. Core
MSBuild and both Native build scripts run this check; neither silently regenerates
or accepts stale output. Byte-preserving Git attributes cover these inputs.
The November definition has a separate lock and emits its bridge headers under
`November2026`. The module inventory in `modules.json` binds each exact profile
ID and digest to its adapter, permitted commands, runtime features, generated
headers and independent DLL and receipt digests. Review the inventory and its
compiled digest in `GameModules.cs` together. Unsupported IDs and mismatched
adapters fail before a command or module can run. Native builds keep the
original compiler scripts and translate the selected profile to their switches.

Verify every registered bridge, or select one by its stable profile ID.

```powershell
.\source\BuildProfiles\BuildNative.ps1 -VerifyOnly
.\source\BuildProfiles\BuildNative.ps1 -VerifyOnly -ProfileId san14ce-ko-782cf229a56c -Kind Environment
```

To compile a candidate, replace `-VerifyOnly` with `-OutputDirectory` and
a new directory. Compilation checks the receipt and generated headers and
leaves release pins unchanged. Both packing scripts accept `-ProfileId` and
`-VerifyOnly` to validate the build inputs without writing an archive. The
legacy `-November2026` switch must agree with the supplied profile and receipt.
Core MSBuild verifies the registered DLL and receipt hashes before compiling.
The release checks additionally compare the embedded source snapshots and
PE identities for each registered module.

Both DLLs export read-only `San14BuildProfileIdentity` data. Managed code inspects
the on-disk PE export without loading or calling the DLL and checks it against
the profile ID/digest/ABI contract. Each Native build receipt also carries those
identifiers. Existing exact DLL, manifest, source snapshot, engine code, page
protection, resident ownership, and recovery checks remain in force. The Season
and Environment wire protocol versions and struct layouts are unchanged.

After Native fixture validation, `PackSeasonBridge.ps1` and
`PackEnvironmentBridge.ps1` use explicitly reviewed DLL/manifest pins and
`PackNative.ps1` to update the **source-embedded** bundles. This is not editor
deployment or a portable release ZIP. Update the corresponding Core pins together.
Never use another checkout's app binaries to deploy this workspace.

## Offline regression evidence

`Tests/Vectors/GameBuildProfileBaseline.json` was captured from the pre-refactor
definitions. It is an independent regression reference, not a generator output.
The tests compare 131 storage facts, eight Native ABI declarations, nine exact
engine guards, and pinned patch/relocation resources. The save/load fix intentionally
updates the patch resource baseline for the cap decoder at `0x22591C`; the storage,
ABI, engine guards and relocation resource remain unchanged. They reject unknown EXE
hashes, unverified identities, changed resources, mismatched Native metadata,
changed compiled identity exports, and missing exports without loading a library.

Run the existing runtime transaction/relocation/recovery fixtures as well as the
profile tests. Explicitly exclude
`SeasonControllerTests.ProductionDateSourceReadsTheCurrentVerifiedGameWithoutWriting`
from offline runs: it reads the actual game. `--runtime-rules-offline`,
`--runtime-rule-persistence`, `--public-loader-offline`, and the Native WARP checks
use owned fixtures. Do not invoke live-game switches or the editor's normal
startup as an offline test. Keep Native fixture success distinct from live-game
loading, visible rendering, gameplay effects, and deployment.

`--automatic-settings-offline` checks legacy and November intent storage, startup
preparation, failure deduplication/retry, and pending-edit retention. Both automatic
process discovery and installed-EXE discovery use injected fixtures. The automatic
preparation path selects preferences and receipts from the observed process build,
checks the same supported runtime profile as explicit preparation, and rechecks
the selected intent immediately before its guarded transaction. Both developer
and public flavors run this check in the compatibility verifier.

The local developer menu also provides a separate complete-editor trial tab.
It previews targets before running product planners and guarded writes. Each trial
uses one process freeze for apply, ordinary Undo, and exact journal recovery.
Personality holder marks and play-record dirty state are logged separately from
ordinary Undo semantics. The byte journal permits only declared field-sized writes
and restores attempted writes in reverse after validating record identity and
exact current bytes; it never overwrites whole baseline records. Stop requests
are honored after recovery. Missing targets remain unverified.

Developer-menu checks exercise these paths with owned memory, partial writes,
log failures, changed guards/neighbors, failed recovery, and cancellation. The
generated `RenderChecks/artifacts/complete-editor-trials.jsonl` is independently
checked by `Reverse/editor_roundtrip_log.py` against both Native serializer-width
vectors. The same parser accepts live JSONL, verifies original/changed/Undo/final
bytes and hashes, and distinguishes valid partial evidence from full completion.
All trial methods, types, and UI entries are absent from public builds.

`DeveloperChecks/Run.ps1` invokes the same Core preview and round-trip methods
without a window. Build its project with `LocalDeveloperPackage=true` and
`DeveloperPackageBuild=true`, then supply `-Mode preview -GameProcessId <pid>
-Output <new-directory>`. Review `targets.json` and `availability.json` before
using `-Mode run -ExpectedManifest <preview>/targets.json` with another new
directory. `-Keys` selects existing available cases. Ctrl+C or an output-directory
`stop.request` stops after the current case has been restored. The verifier checks
both runner flavors without game access; a public runner cannot execute trials.

An explicitly approved seeded-duration case is selected with
`-SeedProvokeCommander <officer-id>` (CLI `--seed-provoke-commander=<id>`) or a
named player unit in the developer tab. Its own preview/run sequence contains
only the selected case, marks `seededProvocation=true`, and injects precisely
one duration byte 0→1 before using the product decrement plan 1→0. Ordinary
Undo and journal recovery finish before the same process freeze is released.
The remembered target fields remain unchanged. This verifies editing with an
injected input; it does not verify Native provocation activation or gameplay AI.
The independent parser enforces this exact shape and rejects changed units,
target fields, duration values, or missing intermediate readbacks.

The separate held-provocation action uses `Reverse/provocation_plan.py` to replay
the unmodified November setter and target-consumption code against read-only
copies of the current save. It runs actual immunity/resistance/target helpers,
suppresses presentation only, authenticates executed instructions against the
reviewed capture, and exports code/input guards plus the complete Native result.
Its current local reference captures are required under `.cache`.

The developer tab can load that `plan.json`, apply the three field-sized writes,
wait for the user's in-game confirmation, then decrease using the product planner,
Undo and restore the original fields. The same Core is available through CLI
`provocation-apply --pid=<pid> --plan=<plan> --output=<new-directory>` and
`provocation-finish --pid=<pid> --receipt=<apply>/receipt.json --confirmed=true
--output=<new-directory>`. `provocation-restore` skips the decrease and restores.
Never issue finish before the user actually confirms. Recovery intent is flushed
before writes; no date advance, save, movement or attack is performed. The held
state survives the CLI process, so retain its receipt. `verify_provocation_hold.py`
independently checks the bytes, user confirmation and final record/array hashes.
This applies a verified Native replay result; it does not remotely call the setter
inside the live process (`nativeReplay=true`, `liveNativeCall=false`).

The offline verifier checks the runtime-mode transitions and injected rollback
failures for both versions. To also check the actual captured PE bytes, pass
`-LegacyRuntimeImage`, `-LegacyRuntimeBase`, `-NovemberRuntimeImage` and
`-NovemberRuntimeBase` to `VerifyCompatibility.ps1` with Python, Capstone and
Unicorn available. The runtime profile audit reproduces patch bytes, callback
addresses, table relocation coverage and the growth helper's results. The
command audit records unique candidates, ambiguity, and missing matches by
operation. Its camera replay checks the actual flight request at the virtual
camera receiver. The output directory contains the per-stage logs and JSON
report. A candidate report requires further verification before registering a
new build or executing a command in a game.

`Reverse/editor_consumer_audit.py` is an additional offline consumer check. Supply
the same two pinned images/bases, the real complete-editor JSONL as `--log`, its
Native layout proof as `--layout-evidence`, and a new `--output` JSON file. It
first independently verifies the real round-trip log, then replays original
policy membership, officer tactic filtering and personality effect selection on
the recorded before/changed/restored record images. Original virtual validity
checks execute against controlled lookup records. Per-query input hashes,
record read offsets/widths, results, executed instructions and code pins are
recorded. The additional conditions cover all 35 policy slots, preparation days,
ordinary/special officer tactic filtering, and signed personality value clamps.

This is an offline experiment with declared dependencies, not a replay of the
complete old live world. The force log ends at 0x120; the unrecorded tail is a
zero-valued fixture. Policy collection observes its visitor boundary and does
not execute policy level/effect aggregation or merit bonuses. Tactics use plain
flags without positive reference matches. Personality checks concern effect
kinds/values, not condition/filter evaluation or holder activation. Missing live
snapshot pages are never filled from a newer game session. No live test action,
process connection, game write or screen access is added by this script.

`Reverse/editor_effects_cases.py` removes the earlier policy visitor boundary.
It runs the original force collector, officer policy visitor, merit bonus,
integer accumulation, level-10 cap and final policy-effect decoder, including
plain/encoded vectors. It also runs the original personality dispatcher and
condition handlers in both phases, records returned target lists, and checks
all 256 range-condition bytes across legacy/custom trait indices and signed
number boundaries. The earlier and November range helpers have different code
shapes; both are executed and checked independently against this matrix.

Supply `--legacy-image`, `--legacy-base`, `--november-image`, `--november-base`
and a new `--output` JSON path. Optional `--log` and `--layout-evidence` first
verify the recorded live round trip, then reuse its original/changed/restored
policy and personality fields in declared controlled contexts. This does not
reconstruct unrecorded historical dependencies. Native input/neighbor writes
and fixture attempts to change executable instructions are rejected. Every
query records Native reads, trace hashes and owned writes. Only CRT mutex
lock/unlock and exact memset semantics cross an emulator host boundary; no
gameplay predicate, visitor, bonus, decoder, or filter is stubbed. Event-based
conditions 30/39/40 have no dispatcher handler: rejection here is checked and
is not evidence that their separate attack/destruction event effects ran.
`VerifyCompatibility.ps1` runs these controlled cases when both images are
provided. This verification never opens a game or adds a live developer action.
