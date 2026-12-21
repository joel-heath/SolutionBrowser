## v0.2.11 changes
- Fixed Recent Solutions ordering by reading Visual Studio's own `ProjectMruList.Items` collection, which is the ordered collection used by its Recent Projects experience. The shell MRU service and active-instance registry history are compatibility fallbacks.

## v0.2.10 changes
- Hardened shortcut removal and assignment: writes are read back and verified, with retries for stale EnvDTE keyboard-binding SAFEARRAY updates.
- Shortcut removal now identifies and removes exactly the selected scope/binding pair, then verifies that Visual Studio no longer reports it.
- The remove button resolves its immutable binding from the row data context and refreshes the list if Visual Studio rejects a change.

# Solution Browser

## v0.2.8 changes

- Added two-stroke Visual Studio keyboard chord capture, for example `Ctrl+K, Ctrl+C`.
- The capture field shows the first stroke while waiting for a second. Clicking **Add shortcut** after the first stroke registers it as a normal single-stroke shortcut; entering a second stroke before leaving the field registers a chord.
- Chord strings use EnvDTE's documented `scope::modifiers+key, modifiers+key` format, and collision matching normalises each stroke independently.

## v0.2.7 changes

- Removed the redundant “path still available to copy” wording from missing recent entries; the indicator now simply says “File not found”. Existing solutions have no extra availability label.
- Applied Visual Studio's `ComboBoxStyleKey` and `ComboBoxItemStyleKey` to the shortcut scope selector so it follows the active IDE theme.
- Replaced the WPF collision `MessageBox` with `VsShellUtilities.PromptYesNo` through `IVsUIShell`, allowing Visual Studio to provide the correctly themed confirmation dialog.

## v0.2.6 changes

- Added **Remove from Recent** to the Recent Solutions right-click menu. Removal updates Visual Studio's MRU service and cleans matching entries from the active Visual Studio instance's Projects and Solution Files history categories.
- Missing recent solution files remain visible so their paths can still be copied. They use subdued italic styling and a clear "File not found" note.

## v0.2.5 changes

- Fixed Windows error 126 when starting keyboard shortcut capture. A real native module handle is now acquired with `LoadLibrary("user32.dll")`; the previous `Marshal.GetHINSTANCE` call on the managed extension assembly could return an invalid sentinel handle.
- The native module reference remains loaded for the Visual Studio process lifetime while the low-level hook may be used.

## v0.2.4 changes

- Replaced the tool-window message hook with a temporary low-level Windows keyboard hook (`WH_KEYBOARD_LL`). This intercepts physical key events before Visual Studio's command accelerator and pre-translation pipeline can consume an existing binding.
- While the capture field has keyboard focus and Visual Studio is the foreground application, all key-down and key-up events are suppressed from Visual Studio and used only to capture the chord. The hook is immediately removed on focus loss, tool-window hide/unload, or capture end.
- Added an explicit Windows hook installation error message rather than silently leaving capture active when Windows refuses the hook.

## v0.2.3 changes

- First attempt at preventing Visual Studio accelerator handling during shortcut capture using a temporary tool-window native message hook.

## v0.2.2 changes

- Fixed Recent Solutions history lookup. It now reads the current Visual Studio instance's registry-backed MRU categories through `UserRegistryRoot`, checking both Recent Projects and solution-file history, then showing existing `.sln` and `.slnx` entries in recent-first order.
- Reads the active keyboard bindings for the Solution Browser command from `EnvDTE.Command.Bindings`, using the command set GUID and ID rather than displaying a hardcoded shortcut.
- Removed the placeholder text about a future shortcut editor. Settings now shows the current binding(s) and the existing Visual Studio Keyboard options location for changing them.

**v0.2.8 (Visual Studio 2026 VSIX)**

A dockable Visual Studio tool window that indexes one or more configured source roots and lists discovered `.sln` and `.slnx` files.

## v0.2.0 changes

- Added a three-page interface: **Recent Solutions**, **Solution Browser**, and **Settings**.
- The first Recent Solutions implementation queried `IVsMRUItemsStore`; v0.2.2 replaces this with a direct read of the active instance's `MRUItems` registry store after the service returned no entries in some environments.
- Recent entries can be opened in the current or a new Visual Studio instance, or copied via the context menu. Missing files are omitted.
- Moved startup behaviour, configured source roots, and folder-display preference into Settings. These settings continue to save automatically.
- Added the initial keyboard-shortcut information section; v0.2.2 replaces its static text with the command's actual Visual Studio bindings.
- Recent Solutions is the initial page when the tool window opens.

## v0.1.18 changes

- Replaced the text-glyph folder and solution symbols with Visual Studio's native Image Service / KnownMonikers through `CrispImage`.
- Folders use the built-in yellow `FolderClosed` and `FolderOpened` images; icons update when a folder expands or collapses.
- Solutions containing only C# projects use `CSProjectNode`; C/C++ use `CPPProjectNode`; Visual Basic uses `VBProjectNode`; F# uses `FSProjectNode`.
- Solutions containing mixed languages, unsupported project types, no detectable project references, or unreadable solution files use the generic `Solution` image.
- Replaced the default WPF triangle expanders with Visual Studio image-catalog `ExpandRight` / `ExpandDown` chevrons.
- Added direct Visual Studio 18.13.1091 references to the ImageCatalog, Imaging, and Utilities packages; their runtime assemblies are supplied by Visual Studio and are not bundled into the VSIX.
- Removed the unverified custom-editor-factory shortcut binding. The default `Ctrl+Alt+Shift+F5` remains registered in Visual Studio's standard editor scope (`guidVSStd97`). If an editor-specific shortcut takes precedence, assign the Solution Browser command explicitly in the Text Editor scope via **Tools > Options > Environment > Keyboard**.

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


## Version 0.2.2

- Added in-window keyboard shortcut management.
- Click the capture field, then enter one shortcut stroke or a two-stroke chord (for example, `Ctrl+K, Ctrl+C`). After the first stroke, click Add to register a single-stroke shortcut or enter a second stroke to complete a chord. Visual Studio shortcuts are intercepted only while this field has focus; click elsewhere to resume them.
- Select a Visual Studio keyboard scope (Global by default).
- Detect conflicting bindings before assignment; Global checks every scope.
- Confirming a conflict removes the conflicting binding(s) before assigning the shortcut.
- Existing Solution Browser bindings can be removed individually.
