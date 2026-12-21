# Solution Browser (Visual Studio 2026 VSIX)

A dockable Visual Studio tool window that indexes one or more configured source roots and lists discovered `.sln` and `.slnx` files.

## Interaction

- Switch between Recent Solutions, Solution Browser, and Settings using the navigation tabs at the top of the tool window.
- A new installation starts with `Ctrl+Alt+Shift+F5` as the default shortcut in Visual Studio's standard editor scope. The Settings page displays the command's current Visual Studio binding(s).
- Users can add and remove Solution Browser shortcuts directly in Settings, with configurable scope and collision handling. Visual Studio may give a more specific editor binding priority over a global binding.
- Single left-click selects a solution; it does not open it.
- Double left-click opens the solution in the current instance and hides Solution Browser.
- Middle-click opens the solution in a new Visual Studio instance and leaves Solution Browser open.
- The **Open** and **Open in New Window** buttons behave the same way as their names indicate.
- Search clears whenever Solution Browser is shown again.

## Features

- Recent Solutions displays `.sln` and `.slnx` entries from Visual Studio's recent-project and solution-file MRU categories, including missing files; right-click an entry to open it, copy its path, or remove it from recent history.
- Add several source roots; roots are remembered between Visual Studio sessions.
- Recursively discover `.sln` and `.slnx` files under each root.
- Flat mode groups results by source root and relative folder.
- Folder mode mirrors the directory hierarchy of each configured root, showing only folders that contain solutions.
- Search across solution names and full paths; folder results filter and automatically expand to matching branches.
- Compact single-child folder chains, similar to VS Code's Compact Folders feature.
- Right-click a result for open/copy-path actions.
- Rescan on demand.

The scanner skips `.git`, `.vs`, `.idea`, `bin`, `obj`, and `node_modules` directories. It does not follow directory junctions/symbolic links, to avoid loops or searches escaping the configured root.

## Startup behaviour

- Show on startup is opt-in for new installations.
- When enabled, the package waits for the Visual Studio shell to finish initializing before showing the tool window.
- For a clean startup selector experience, set **Tools > Options > Environment > General > On startup, open** to **Empty environment**. The extension does not silently change this Visual Studio setting.
- The built-in Start Window is not replaced.

## Build and test

1. Open `SolutionBrowser.sln` in Visual Studio 2026 version 18.13 or later.
2. Let Visual Studio restore packages automatically.
3. Select the **Debug** solution configuration.
4. Build the solution.
5. Press **F5** to deploy the extension to the Visual Studio Experimental Instance and test it there.
6. For normal use, locate the generated `SolutionBrowser.vsix` in the build output and install it.

Configured roots and preferences are stored in `%LOCALAPPDATA%\SolutionBrowser\settings.xml`.
