# Solution Browser v0.1.17 (Visual Studio 2026 VSIX)

A dockable Visual Studio tool window that indexes one or more configured source roots and lists discovered `.sln` and `.slnx` files.

## v0.1.17 changes

- Added an explicit `Ctrl+Alt+Shift+P` binding for the built-in Text Editor context as well as the IDE-wide binding, so the shortcut is available while editing a file.
- Search is cleared whenever Solution Browser is shown again.
- Added watermark hints: **Path to a source folder…** and **Search solutions…**.
- Added a persisted **Organise into folders** toggle (enabled by default).
- Folder mode presents only discovered Visual Studio solutions in an interactive tree, with folders that contain no matching solutions omitted.
- Folder mode filters out non-matching folders and automatically expands matching paths while searching.
- Compact folder chains where a directory contains only one child directory, similar to VS Code's Compact Folders feature.
- A directory containing only its matching solution file is collapsed into a single solution item rather than showing a redundant folder/file pair.
- The existing flat grouped list remains available by turning **Organise into folders** off.

## Interaction

- Single left-click selects a solution; it does not open it.
- The **Open** button opens the selected solution in the current Visual Studio instance and then hides Solution Browser.
- Double left-click opens the solution in the current instance and hides Solution Browser.
- Middle-click opens the solution in a new Visual Studio instance and leaves Solution Browser open.
- The **Open in New Window** button and context-menu equivalent also leave Solution Browser open.
- `Enter` opens in the current instance; `Ctrl+Enter` opens in a new instance.
- The Open buttons are disabled until a solution is selected.
- Hiding after a current-instance open preserves the tool window and its docking position; `Ctrl+Alt+Shift+P` can reopen it.

## Startup behaviour

- Show on startup is opt-in for new installations.
- When enabled, the package waits for the Visual Studio shell to finish initializing before showing the tool window.
- For a clean startup selector experience, set **Tools > Options > Environment > General > On startup, open** to **Empty environment**. The extension does not silently change this Visual Studio setting.
- The built-in Start Window is not replaced.

## Features

- Add several source roots; roots are remembered between Visual Studio sessions.
- Recursively discover `.sln` and `.slnx` files under each root.
- Flat mode groups results by source root and relative folder.
- Folder mode mirrors the directory hierarchy of each configured root, showing only folders that contain solutions.
- Search across solution names and full paths.
- Middle-click or use Ctrl+Enter to launch a solution in a new Visual Studio instance.
- Right-click a result for open/copy-path actions.
- Rescan on demand.

The scanner skips `.git`, `.vs`, `.idea`, `bin`, `obj`, and `node_modules` directories. It does not follow directory junctions/symbolic links, to avoid loops or searches escaping the configured root.

## Build and test

1. Open `SolutionBrowser.sln` in Visual Studio 2026 version 18.13 or later.
2. Let Visual Studio restore packages automatically.
3. Select the **Debug** solution configuration.
4. Build the solution.
5. Press **F5** to deploy the extension to the Visual Studio Experimental Instance and test it there.
6. For normal use, locate the generated `SolutionBrowser.vsix` in the build output and install it.

Open the tool window from **View > Other Windows > Solution Browser**, or press **Ctrl+Alt+Shift+P** (including while the built-in Text Editor has focus).

Configured roots and preferences are stored in `%LOCALAPPDATA%\SolutionBrowser\settings.xml`.
