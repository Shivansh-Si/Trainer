# BCTrainer

A small Windows systems-programming side project exploring process inspection and runtime code patching in a Unity IL2CPP application.

BCTrainer is a standalone C# console application. It locates the target game process, identifies its loaded `GameAssembly.dll`, checks known code locations against expected byte signatures, and applies selected runtime patches when requested. It also includes configurable keyboard shortcuts, attachment modes and diagnostic logging.

## What it explores

- Windows process discovery and process handles
- Module enumeration and runtime address resolution
- Remote process memory reads and writes
- Byte-signature checks before patching
- Runtime code redirection and restoration
- Keyboard-state polling and foreground-window checks
- Configuration parsing and diagnostic logging

## How it works

1. **Find the process.** Automatic mode waits for a matching process; manual mode attaches to a process that is already running.
2. **Locate the module.** The application enumerates the target process modules and locates `GameAssembly.dll`.
3. **Check compatibility.** Known code locations are compared with expected byte sequences. A mismatch causes the corresponding patch to be rejected.
4. **Apply a runtime patch.** When a feature is enabled, the application allocates executable memory in the target process, writes its patch code there, and redirects execution at the selected code location.
5. **Restore the original bytes.** When a feature is disabled or the trainer exits, it attempts to restore the original instructions.

All described memory changes are made to the running process. This does not mean every failure is automatically recoverable: a failed patch or restoration can leave the game in an unexpected state. Save your game before testing and close the game if the trainer reports a restoration failure.

## Current features

The current implementation contains these toggles/actions:

- Infinite Health
- Invincibility
- Infinite Mana
- Infinite Potions
- Infinite Jumps
- Max Damage
- Complete Works of Mercy (one-shot action)

Availability depends on the exact game build. Max Damage has known limitations. The project should not be assumed to support game versions that have not been explicitly tested.

## Running

The application supports these command-line modes:

```text
BCTrainer.exe                 Automatic mode
BCTrainer.exe --attach        Attach to a running game
BCTrainer.exe --launch        Launch the game, then attach
BCTrainer.exe --diag          Write an attachment and compatibility report
BCTrainer.exe --keytest       Check detected keyboard input
BCTrainer.exe --shortcuts     Create desktop shortcuts
BCTrainer.exe --help          Show available options
```

On first run, the application creates `trainer.ini` next to the executable. Hotkeys and focus behaviour can be changed there. Runtime diagnostics are written to `trainer.log`.

## Build

The current source targets the classic Windows C# compiler (`csc.exe`) and a 64-bit Windows environment. Run `build.bat` from the project directory.

The build script expects `BCTrainer.cs` to be in the same directory. It searches common .NET Framework compiler locations and stops if no compiler is found.

## Scope and limitations

- Intended for local, offline, single-player experimentation only.
- Not intended for online play, multiplayer, competitive play or bypassing anti-cheat systems.
- Does not include the game, game assets, executable, `GameAssembly.dll`, save files or third-party cheat-table files.
- Compatibility is build-specific and may break after game updates.
- This project is an educational experiment, not a supported product or a general-purpose process patching library.

## Third-party material and publication status

The game-specific patch data and parts of the cheat logic were developed with reference to a third-party Cheat Engine table. Before publishing the source or distributing binaries, the project maintainer must verify the original author's applicable licence or obtain permission for redistribution and adaptation, and complete the notice in `THIRD_PARTY_NOTICES.md`.

Do not treat attribution by itself as permission. Do not publish this repository until the provenance and redistribution question has been resolved.

## Development note

AI assistance was used during development. The maintainer is responsible for reviewing, testing and understanding the published implementation.
