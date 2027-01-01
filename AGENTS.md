# Repository instructions

## Worktree-only changes

- All changes to this repository must be made in a dedicated Git worktree, never in the main checkout. This includes code, documentation, configuration, dependency updates, and generated files.
- Before changing files, run `git rev-parse --show-toplevel`, `git status --short`, and `git worktree list` to confirm that the current directory is the intended worktree and identify existing changes.
- If working in the main checkout, stop and create or request a dedicated worktree before making changes. Do not switch branches or modify files in the main checkout to perform the task.
- Keep edits, builds, tests, and commits within the assigned worktree. Do not read or modify another task's worktree, and do not overwrite or revert changes you did not make.
- Use the assigned feature branch. Do not commit directly to `master`.

## Project layout

- `rip.ps1` is the PowerShell command-line entry point.
- `src\modules\` contains the PowerShell orchestration, metadata classes, MakeMKV and HandBrake integrations, and utility functions.
- `src\Andacious.Ripstation.psd1` defines the PowerShell module exports.
- `tests\` contains Pester tests for the PowerShell implementation.
- `Ripstation.slnx` contains the .NET solution under `src\Ripstation\`: the Terminal.Gui app, abstractions, core services, models, and their test projects.
- `presets\Plex.json` is the shared HandBrake preset, also copied into the app output.
- `README.md` documents the terminal app (launch, controls, and encode concurrency) and the separate PowerShell workflow; `docs\makemkvcon.md` provides MakeMKV CLI reference material.

## Implementation guidelines

- Make focused changes that address the requested behavior. Follow existing naming, formatting, error handling, and architectural boundaries.
- Keep PowerShell and .NET changes scoped to the implementation being changed; do not assume that changing one updates the other.
- Preserve module exports and command-line behavior unless the task explicitly changes them. Update directly affected documentation.
- Keep external process execution, filesystem operations, and drive access behind the existing abstractions in the .NET implementation. Reuse existing test doubles and mocking patterns.
- Preserve media naming, title selection, progress reporting, and cleanup behavior. Do not delete intermediate media after a failed encode.
- Never run actual disc ripping, transcoding, ejection, or destructive media cleanup as routine validation. Use isolated test paths and mocked external tools; require explicit authorization for hardware or real-media operations.
- Do not commit secrets, machine-specific paths, media files, or build output.

## Validation

- Run commands from the worktree root on Windows. The PowerShell workflow requires PowerShell 7.1+; the terminal app uses .NET 10 and runs in an interactive 64-bit Windows terminal.
- For PowerShell changes, run the relevant Pester test files. The full PowerShell suite is `Invoke-Pester .\tests\`.
- For .NET changes, run the affected test project with `dotnet test`, for example `dotnet test .\src\Ripstation\Ripstation.Core.Tests\Ripstation.Core.Tests.csproj`.
- For app or cross-project changes, build the solution with `dotnet build .\Ripstation.slnx` and validate with `dotnet test .\Ripstation.slnx`. Use fake drive and tool services to exercise terminal workflows and concurrency without invoking MakeMKV or HandBrake.
- Add focused regression tests for changed behavior using the existing Pester or xUnit test suites. Documentation-only changes do not require application builds or tests.
- Report validation failures or missing prerequisites accurately; do not claim that unrun checks passed.
