# Solution Browser v0.1.18 (Visual Studio 2026 VSIX)

A dockable Visual Studio tool window that indexes one or more configured source roots and lists discovered `.sln` and `.slnx` files.

## v0.1.18 changes

- Replaced the text-glyph folder and solution symbols with Visual Studio's native Image Service / KnownMonikers through `CrispImage`.
- Folders use the built-in yellow `FolderClosed` and `FolderOpened` images; icons update when a folder expands or collapses.
- Solutions containing only C# projects use `CSProjectNode`; C/C++ use `CPPProjectNode`; Visual Basic uses `VBProjectNode`; F# uses `FSProjectNode`.
- Solutions containing mixed languages, unsupported project types, no detectable project references, or unreadable solution files use the generic `Solution` image.
- Replaced the default WPF triangle expanders with Visual Studio image-catalog `ExpandRight` / `ExpandDown` chevrons.
- Added direct Visual Studio 18.13.1091 references to the ImageCatalog, Imaging, and Utilities packages; their runtime assemblies are supplied by Visual Studio and are not bundled into the VSIX.
- Removed the unverified custom-editor-factory shortcut binding. The default `Ctrl+Alt+Shift+P` remains registered in Visual Studio's documented standard/global editor scope (`guidVSStd97`). If an editor-specific shortcut takes precedence, assign the Solution Browser command explicitly in the Text Editor scope via **Tools > Options > Environment > Keyboard**.

## Interaction

- `Ctrl+Alt+Shift+P` is registered in Visual Studio's standard/global editor binding scope.
- Some editor-specific bindings can take precedence. If the shortcut works in tool windows but not while a document editor has focus, open **Tools > Options > Environment > Keyboard**, search for the Solution Browser command, set **Use new shortcut in** to **Text Editor**, and assign an unused shortcut. Check **Shortcut currently used by** for conflicts.
- Single left-click selects a solution; it does not open it.
- Double left-click opens the solution in the current instance and hides Solution Browser.
- Middle-click opens the solution in a new Visual Studio instance and leaves Solution Browser open.
- The **Open** and **Open in New Window** buttons behave the same way as their names indicate.
- Search clears whenever Solution Browser is shown again.

## Features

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
