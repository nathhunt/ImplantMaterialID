# Implant Material Identifier (standalone ESAPI executable)

A stand-alone ESAPI WPF application (MVVM) that:

1. Opens a patient by ID.
2. Lets you pick a structure set, then a structure (the contoured metal implant).
3. Computes the **P80 and P90 HU** of that structure from every CT voxel it contains, plus
   the CT's **pixel size**.
4. Takes a user-entered **implant diameter (mm)**.
5. Compares avg(P80, P90) with a **cutoff that moves with diameter and pixel size**, and
   reports stainless steel or titanium, flagging anything that needs a closer look. See
   ["Classification method"](#classification-method) below.

## What it looks like

The answer is shown as a colour-coded card: **green** for a clear result, **amber** when a
material is reported but something was flagged (the reasons are shown on the card), and
**red** when the HU is outside the range of both metals and no material is reported.

| Clear result | Result flagged | Outside both ranges |
|---|---|---|
| ![Titanium, clear result](docs/images/ui_result_titanium.png) | ![Stainless steel result flagged for a small contour](docs/images/ui_result_flagged.png) | ![Unable to determine, HU outside the range of either metal](docs/images/ui_result_outside.png) |

The numbers behind the result are in the collapsible **Detailed breakdown**:

<img src="docs/images/ui_detailed_breakdown.png" alt="Detailed breakdown expanded" width="520">

These are renderings of the window layout, not screenshots taken on Windows, so fonts and
control styling differ slightly from the real app. The green and amber examples use rows from
the phantom data (10 mm Ti at 1.073 mm pixels; 4 mm SS at 1.367 mm pixels, a 64-voxel
contour). The red example uses made-up percentiles, since no phantom rod falls outside the
range. The images are rendered by `docs/render_ui_images.py` (needs Chromium and Pillow); re-run it after
changing the window.

## Project layout

```
ImplantMaterialID.sln
ImplantMaterialID/
  ImplantMaterialID.csproj
  App.xaml / App.xaml.cs / App.config
  Views/MainWindow.xaml(.cs)              <- View
  ViewModels/MainViewModel.cs             <- ViewModel (+ RelayCommand, ViewModelBase)
  Models/                                 <- reference tables, interpolation, classification (pure C#, no ESAPI)
  Models/PercentileReferenceData.cs       <- GENERATED from calibration/ - do not edit by hand
  Services/EsapiPatientService.cs         <- EsapiPatientServiceCore: all the real ESAPI calls live here
  Services/EsapiStaThread.cs              <- the dedicated single STA thread ESAPI runs on
  Services/StaEsapiPatientService.cs      <- marshals every call onto that thread; this is what the UI talks to
  Services/FakeEsapiPatientService.cs     <- canned data for UI development without Eclipse
  Services/LaunchArguments.cs             <- parses --patient/--structureset (see "Launching from Eclipse" below)
calibration/
  Combined_HU_percentiles.csv             <- phantom HU percentiles (source of truth for the reference tables)
  generate_reference_data.py              <- regenerates Models/PercentileReferenceData.cs from the CSV
docs/images/                              <- UI images used in this README
docs/render_ui_images.py                  <- regenerates docs/images/ (HTML mock of the window -> PNG)
ImplantMaterialID.EclipseLauncher/
  ImplantMaterialID.EclipseLauncher.csproj  <- builds ImplantMaterialID.EclipseLauncher.esapi.dll - see below
  Script.cs                                 <- Eclipse binary plugin that launches the exe above
```

## Threading model

ESAPI 18.x's guidance is explicit: stand-alone executables must create `Application` on a
single STA thread, and must never touch ESAPI objects from a worker thread, `Task`, background
thread, async continuation, or PLINQ. An earlier version of this app violated that by calling
into ESAPI via `Task.Run(...)` from the ViewModel, and it crashed exactly as that rule
predicts: Varian's native `vmod` layer detects the cross-thread access and hard-aborts with
`Reason = Failed assertion` / `Atomic access violation` rather than risking silent corruption.

The fix, reflected in the current code:

- **`EsapiPatientServiceCore`** (in `EsapiPatientService.cs`) holds all the real ESAPI calls,
  as plain synchronous methods. It does no thread-marshaling itself - it trusts its caller to
  only ever invoke it from one consistent thread. Nothing else in the app should reference
  this class directly.
- **`EsapiStaThread`** is a small dedicated background thread, created with
  `ApartmentState.STA`, that pulls delegates off a queue and runs them one at a time, forever.
  This is the *one* thread `Application.CreateApplication()` and every subsequent ESAPI call
  runs on, for the lifetime of the app.
- **`StaEsapiPatientService`** is what the UI actually talks to. It implements the async
  `IEsapiPatientService` contract, and every method body is just "marshal this call onto the
  ESAPI thread and await the result." The ViewModel can `await` these calls normally - it
  doesn't need to know ESAPI's threading rules exist.

This keeps the UI responsive during the slow voxel loop (it runs on its own thread,
not the UI thread) while still giving ESAPI the single consistent thread it requires - it just
isn't the WPF UI thread. `EsapiPatientServiceCore` and `StaEsapiPatientService` only ever pass
plain data (DTOs, exceptions) across the thread boundary, never live ESAPI objects, so there's
nothing left for the two threads to disagree about.

**This was validated, not just reasoned about.** Before wiring it back into the app, this
threading model was tested against a stub ESAPI surface that simulates the same assertion
Varian's `vmod` layer performs - it throws if any stub `Application`/`Patient`/`Structure`/
`Image` object is touched from a thread other than the one that "created" it. Coverage
included: the normal load → select → calculate flow; confirming `await` continuations
correctly return to the UI thread (using a WPF-Dispatcher-like `SynchronizationContext`, so the
test is representative of the real app rather than an artifact of running in a console); a
missing-patient error surfacing as a normal .NET exception rather than a crash; twenty
overlapping calls from different caller threads all completing without tripping the simulated
assertion; and `Dispose()` completing cleanly. All passed with zero simulated assertion
failures - the real, non-stub code path is unchanged from what was tested.

The `Models` folder has **no dependency on ESAPI or WPF**, so it can be tested standalone.
The percentile classifier's logic was checked with a line-for-line Python port against the
phantom CSV (see "Validation" under "Classification method"), and the C# is covered by the
unit tests below.

### Unit tests

`ImplantMaterialID.Tests` (xUnit) covers everything that doesn't touch ESAPI or WPF:

- `Percentile` - matches Hyndman & Fan definition 7 (numpy / Excel `PERCENTILE.INC`) values.
- `BilinearInterpolator` - exact at grid points, reproduces a bilinear function between
  them, clamps and flags out-of-range queries.
- `PercentileReferenceData` - the generated tables match a recomputation from
  `calibration/Combined_HU_percentiles.csv` cell for cell, so a CSV change without re-running
  the generator fails the tests.
- `ImplantMaterialClassifier` - **every one of the 168 phantom rods is classified correctly**,
  at least 20% from its cutoff, plus the cutoff interpolation, grey zone, outside-range rule and
  each warning.
- `MaterialClassificationResult` and `LaunchArguments` (command-line parsing).

The test project compiles the `Models/` source files and `Services/LaunchArguments.cs`
directly rather than referencing the app project, so it builds without the ESAPI DLLs. Run:

```
dotnet test ImplantMaterialID.Tests -p:Platform=x64
```

On Windows this runs the tests on both .NET Framework 4.8 (what the app ships on) and .NET 8;
elsewhere (e.g. CI on Linux) on .NET 8 only. Any new class in `Models/` is picked up
automatically; add a `Compile` link in the test `.csproj` for anything else that should be tested.

## Before you can build

ESAPI's DLLs aren't on NuGet - they ship with your Eclipse/ARIA installation. The project
references them directly from the installed location via the `EsapiInstallDir` MSBuild
property at the top of `ImplantMaterialID.csproj`:

```xml
<EsapiInstallDir>C:\Program Files (x86)\Varian\RTM\18.1\esapi\API\</EsapiInstallDir>
```

This is set for ESAPI 18.1 (.NET Framework 4.8, matching the `TargetFramework` already set
below it). If you build on a different workstation, or move to a different ESAPI version
later, this is the only line you should need to change - update the path (and
`TargetFramework` too, if the new version needs a different one) and both references will
pick it up automatically.

The project is set to build for **x64 only** (`Platforms`/`PlatformTarget` in the `.csproj`)
- ESAPI's assemblies are 64-bit only, so `Any CPU` or `x86` builds will fail at runtime with
a `BadImageFormatException`.

If Visual Studio prompts about missing binding redirects the first time you build against
the real DLLs, let it auto-generate them into `App.config`.

### Building and debugging in VS Code

The repo includes a `.vscode/` folder for VS Code with the
[C# Dev Kit](https://marketplace.visualstudio.com/items?itemName=ms-dotnettools.csdevkit)
extension (VS Code will offer to install it when you open the folder):

- **Prerequisites** (Windows only, since WPF and ESAPI are Windows-only): the
  [.NET SDK](https://dotnet.microsoft.com/download) (any current version - it's only used as the
  build tool; the app still targets .NET Framework 4.8) and the ESAPI install described above.
  The .NET Framework 4.8 reference assemblies come from the
  `Microsoft.NETFramework.ReferenceAssemblies` NuGet package, so the Developer Pack isn't needed.
- **Build:** `Ctrl+Shift+B` runs `dotnet build ImplantMaterialID.sln -c Debug -p:Platform=x64`.
  From a terminal, always pass `-p:Platform=x64` - the projects only define an x64 platform.
- **Test:** run the *test* task, or use the Testing panel (beaker icon) to run or debug
  individual tests.
- **Debug:** `F5` builds and launches `ImplantMaterialID.exe` under the .NET Framework (`clr`)
  debugger. *ImplantMaterialID (with patient)* prompts for a patient and structure set ID and
  passes them as `--patient`/`--structureset`, the way the Eclipse plugin does. To debug the
  plugin itself, run it from Eclipse and use *Attach to process* on the Eclipse process.

## Versioning

The app version is set in one place, `VersionPrefix` in `Directory.Build.props` at the repo
root, and is compiled into both `ImplantMaterialID.exe` and the Eclipse plugin DLL (Windows
file properties > Details > File version / Product version). The app shows it in the window
title and header, and in its error dialog. For example, `1.0.0 (44a299c)` means version 1.0.0
built from git commit `44a299c`. The build adds the commit automatically (.NET 8 SDK or later),
so the version shown always matches the code the running exe was built from.

To release a new version, bump `VersionPrefix` (MAJOR.MINOR.PATCH), commit, and build from
that commit. A pre-release build can add a suffix without editing the file:
`dotnet build -p:Platform=x64 -p:VersionSuffix=rc1` gives `1.0.0-rc1`. Any rebuild changes the
exe's checksum, so a new version needs re-approving in Script Approval (see below). Record the
version shown in the app alongside that approval.

## Deployment / clinical approval checklist

This is a standalone executable, not an Eclipse plug-in script, so it needs its own
sign-off path:

- **Script/executable approval.** Most ARIA/Eclipse configurations require a stand-alone
  ESAPI executable (or its checksum) to be approved before it's allowed to open patient
  data - typically under *Eclipse > Tools > Script Approval* or an equivalent admin tool.
  Check this with whoever administers script approval at your site; the exact workflow
  varies by ARIA version.
- **Login.** `Application.CreateApplication()` (used in `EsapiPatientService`) is the
  standard entry point for a stand-alone app and will prompt interactively for Varian
  credentials if your Windows identity isn't already trusted. If your site instead requires
  explicit service credentials, switch to the
  `Application.CreateApplication(string userId, SecureString password)` overload.
- **Where it runs.** It needs to run on a machine that can reach your Varian database/App
  services the same way an Eclipse workstation does.

## Launching from Eclipse (optional binary plugin)

The exe can be run entirely on its own (patient ID typed in by hand, as described above), but it
can also be launched *from inside Eclipse*, pre-populated with whichever patient/structure set is
already open there, via a small companion Eclipse binary plugin:
`ImplantMaterialID.EclipseLauncher/Script.cs`.

**How it works.** The plugin implements ESAPI's standard compiled-script contract
(`VMS.TPS.Script.Execute(ScriptContext context)`) and does only one thing: it reads
`context.Patient?.Id` and `context.StructureSet?.Id` - whatever is currently open in Eclipse,
either of which may be null - and starts `ImplantMaterialID.exe` as a new process with those as
command-line arguments:

```
ImplantMaterialID.exe --patient MRN12345 --structureset CT_1
```

`App.xaml.cs` parses these (`Services/LaunchArguments.cs`) and hands them to
`MainViewModel.InitializeFromLaunchAsync`, which loads that patient automatically and, if the
structure set ID matches one this patient actually has, selects it too - exactly the same
`LoadPatientCommand`/`SelectedStructureSet` flow a manual user would drive, just triggered
programmatically. If nothing was open in Eclipse (or the structure set ID doesn't match), that
field is simply left for the user to fill in by hand - there is no special-case UI, it behaves
exactly like a normal manual launch from that point on.

The plugin does **not** and cannot share Eclipse's live ESAPI `Application`/`Patient` objects with
the launched process - live objects can't cross a process boundary. That's not a limitation in
practice: the launched exe re-authenticates and re-opens the patient itself via its own
`Application.CreateApplication()`, which is normally silent (see "Login" above) since it inherits
the same Windows identity Eclipse already trusted.

**Deployment.** Build both projects and copy `ImplantMaterialID.exe` (with its dependencies) and
`ImplantMaterialID.EclipseLauncher.esapi.dll` to the same folder - the plugin looks for the exe
next to itself by default. If your site deploys the exe somewhere else (e.g. a shared network path
used by every workstation), point the plugin at it with the `IMPLANTMATERIALID_EXE_PATH`
environment variable instead of keeping them side by side.

For local development, `EclipseLauncher.csproj`'s `CopyStandaloneExeNextToPlugin` target does
this automatically - building the whole solution (which builds `ImplantMaterialID` first, then
copies its output next to the plugin's) is enough to keep them side by side in
`ImplantMaterialID.EclipseLauncher\bin\x64\<Configuration>\net48\` without a manual copy step.
This is a dev convenience only; it has no effect on how you deploy to a clinical workstation.

**Naming - this part is not optional.** Eclipse's script browser (*Tools > Scripts*) only
recognises a compiled binary plugin whose filename ends in `.esapi.dll` - a plain `.dll` is
silently omitted from the list, even when you browse to the correct folder, with no error
telling you why. The `EclipseLauncher` project's `AssemblyName` is already set to build
`ImplantMaterialID.EclipseLauncher.esapi.dll` for this reason; if the plugin doesn't show up in
Eclipse, confirm the actual file on disk still ends in `.esapi.dll` (not just `.dll`) before
looking anywhere else.

**Approval.** This plugin is a separate compiled binary from the standalone exe, so it needs its
own sign-off under *Eclipse > Tools > Script Approval* (or your site's equivalent) in addition to
- not instead of - the exe's own approval described above. Once approved, add it to Eclipse's
script list like any other binary plugin and run it from the Scripts menu.

## Validating version-specific ESAPI behaviour

These are the two places this kind of ESAPI code most commonly breaks across versions or
sites (separate from the threading fix above, which is already validated) - flagged in code
comments too:

1. **`Patient.StructureSets`** (in `EsapiPatientService.GetAllStructureSets`) is a direct
   convenience property added in later ESAPI versions. If it's not available in yours,
   replace that method with a traversal through
   `patient.Courses -> course.PlanSetups -> planSetup.StructureSet`, de-duplicated by
   `StructureSet.UID`.
2. **`Image.GetVoxels(int z, int[,] buffer)` index order** (in
   `EsapiPatientService.CollectHuValues`) - whether the buffer is indexed `[x, y]` or `[y, x]`
   has differed across ESAPI versions. Test the HU calculation against a structure of
   known, uniform composition first (e.g. contour a small sphere in a water-equivalent
   region and confirm you get P80-P90 of ~0 HU, or contour a phantom insert of known HU). If the
   number comes back wildly wrong (e.g. air/background values for a structure you know is
   metal), swap the two indices used when reading `buffer[i, j]` and when allocating it.

The voxel routine restricts the voxel search to each slice's contour bounding box (with a
1-pixel margin) rather than scanning the whole image, for performance, then tests true
containment with an in-process point-in-polygon test against the structure's own contour
points.

## Classification method

### Why upper percentiles, not the mean

In a thin rod, or at coarse pixel size, most voxels straddle the metal edge and average metal
with surrounding material (partial-volume averaging), so the mean and lower percentiles are
pulled down a lot and overlap between the two metals. The upper percentiles are dominated by
voxels fully inside the metal, so they separate stainless steel (SS) from titanium (Ti) much
better. In the phantom data:

| Metric | One global cutoff: lowest SS vs highest Ti |
|---|---|
| avg(P80, P90) | 12,907 vs 9,508 HU - separable |
| P70 | 7,250 vs 9,088 HU - overlaps |
| Mean | overlaps |

Averaging P80 and P90 rather than relying on one (e.g. P90 alone) reduces how much the answer
depends on a handful of tail voxels in small structures: P90 of a 39-voxel structure is set by
~4 voxels. Clinical testing at this site also found avg(P80, P90) the most reliable.

### Why the cutoff moves (`Models/ImplantMaterialClassifier.cs`)

Partial-volume averaging still pulls *both* metals' upper percentiles down for thin rods and
coarse pixels - at 4 mm and 1.367 mm pixels the boundary between the metals sits near
9,000 HU, at 6 mm and 0.624 mm near 13,900 HU. A single fixed cutoff (11,000 HU) does separate
every phantom rod, but with only ~14% to spare in the worst case. Moving the cutoff with the
implant diameter and CT pixel size roughly doubles that (worst case ~24%).

For each phantom cell (diameter × pixel size), the cutoff is the geometric mean
√(lowest SS × highest Ti) of avg(P80, P90) across the three contouring thresholds - the
midpoint on a ratio scale, since SS sits at roughly twice Ti, so an absolute-HU midpoint would
give Ti a much narrower band. Pooling the thresholds means the user doesn't have to enter one:
for most rods the threshold moves avg(P80, P90) by under 1%, though for the thinnest (4 mm) it
can move it by up to 25%, and taking the lowest SS and highest Ti across thresholds already
covers that spread. Between grid points the cutoff is interpolated
bilinearly on a log scale (`Models/BilinearInterpolator.cs`); outside the calibrated range
(4-16 mm, 0.624-1.367 mm) the nearest edge value is used and the result is flagged.

### The decision

avg(P80, P90) above the cutoff → **stainless steel**, at or below → **titanium**. The card is:

- **Red, "Unable to determine"** if avg(P80, P90) is more than **15%** below the lowest
  titanium value, or more than 15% above the highest stainless steel value, seen in the phantom
  at that diameter and pixel size (`OutsideRangeTolerance`). This catches contours that include
  non-metal, and denser metals such as cobalt-chrome. The 15% tolerance is a judgement call,
  not derived from data - tighten or loosen it once clinical cases are available.
- **Amber, material reported but flagged**, if any of:
  - avg(P80, P90) is within **±10%** of the cutoff (`GreyZoneFraction`) - the nearer material
    is still reported;
  - the structure has fewer than **100 voxels** (`LowVoxelCountWarning`);
  - the diameter or pixel size is outside the calibrated range.
- **Green** otherwise.

The detailed breakdown shows the measured percentiles, the cutoff, the signed margin, the grey
zone and the reportable range for the case.

### Percentile definition

Percentiles use linear interpolation between neighbouring sorted values at position
(n − 1)·p (`Models/Percentile.cs`) - definition 7 in Hyndman & Fan, "Sample Quantiles in
Statistical Packages", *The American Statistician* 50(4):361-365 (1996); the same as Excel
`PERCENTILE.INC` and numpy's default. This must match how the reference CSV was produced,
otherwise every measured value is shifted relative to the tables. All 1,512 percentile values
in `calibration/Combined_HU_percentiles.csv` are consistent with this definition (and integer
voxel HU); none of the other common definitions reproduce all of them.

### Reference data (`calibration/`)

`Models/PercentileReferenceData.cs` is generated from `calibration/Combined_HU_percentiles.csv`
(phantom: SS and Ti rods, 4-16 mm diameter, pixel sizes 0.624/0.779/1.073/1.367 mm - i.e.
320/400/550/700 mm FOV at 512 matrix - structures thresholded at 1000/1500/2000 HU, 2 mm
slices). To re-characterise, replace the CSV (same columns; structure names
`<dd>mm_<threshold>`, structure set names starting `SS` or `Ti`) and run:

```
python calibration/generate_reference_data.py
```

The script refuses an incomplete grid (the bilinear lookup needs every diameter × pixel size
cell, for both metals) and any cell where the two metals overlap.

### Validation and limits

Checked against the phantom CSV (worst-case margin is the distance of the closest rod from
its cutoff, as a percentage of the cutoff):

| Test | Errors | Worst margin |
|---|---|---|
| All 168 rods, moving cutoff | 0 | 24.4% |
| All 168 rods, fixed 11,000 HU cutoff (for comparison) | 0 | 13.6% |
| Leave one **pixel size** out, classify the held-out rods | 0 | 22-28% |
| Leave one **diameter** out, 6-16 mm | 0 | 20-30% |
| Leave 4 mm out (lookup clamps to 6 mm) | 0 | 0.6% |

Interpolating between calibrated diameters and pixel sizes holds up well. Going past the
edge of the table does not - with 4 mm held out, the 4 mm rods only just landed on the right
side - which is why out-of-range diameters and pixel sizes are flagged.

Before clinical use, bear in mind:

- **Scanner and protocol specific.** kVp, reconstruction kernel, metal artefact reduction and
  scanner model all shift metal HU. Re-derive the CSV for each protocol.
- **Extended HU scale required.** These values only exist on an extended CT-number scale;
  a standard 12-bit range clips both metals to the same value (~3,071 HU).
- **Phantom vs patient.** The phantom structures are short (~4 slices; at most ~2,000
  voxels), with axial rods. Clinical implants are longer (tens of thousands of voxels) and
  may be oblique, with more streak and beam-hardening variation along their length. The first
  clinical cases with known material should be used to confirm the upper percentiles behave
  as they do in the phantom.
- **Two materials only.** Cobalt-chrome, tantalum, etc. are not characterised. The red
  "outside both ranges" rule catches a metal well above stainless steel, but one that lands
  within the range could be confidently misclassified as one of these two.

## Running without Eclipse

`Views/MainWindow.xaml.cs` constructs `new StaEsapiPatientService()` in its constructor. Swap
that for `new FakeEsapiPatientService()` to click through the whole flow (patient → structure
set → structure → calculate) with canned data (enter diameter 10 - the canned percentiles
are a 10 mm Ti rod at 1.073 mm pixels) while setting up ESAPI access or demoing the
tool. `FakeEsapiPatientService` has no real ESAPI objects, so it doesn't need (and doesn't
use) the dedicated STA thread.
