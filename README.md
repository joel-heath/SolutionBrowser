# Solution Browser v0.1.13 (Visual Studio 2026 VSIX)

A dockable Visual Studio tool window that indexes one or more configured source roots and lists discovered `.sln` and `.slnx` files.

## v0.1.13 startup and responsiveness changes

- `Show on startup` is now **off by default**. A fresh installation will not take over the user's Visual Studio startup experience.
- Package initialization now only registers the command. Automatic opening is moved to `OnAfterPackageLoadedAsync`.
- Automatic opening waits for the Visual Studio shell to leave its startup/zombie state (`VSSPROPID_Zombie == false`), with a 45-second safety timeout. If the shell does not become ready, the extension skips auto-opening rather than risking a startup hang.
- Tool-window creation uses `AsyncPackage`'s asynchronous tool-window factory.
- Initial directory scanning is scheduled at `DispatcherPriority.ApplicationIdle`, allowing the tool window to render first; the recursive scan itself runs on a worker thread.
- Added the global `Ctrl+Alt+P` shortcut to open Solution Browser. The shortcut can be changed under Tools > Options > Environment > Keyboard.
- Enabling `Show on startup` displays a reminder that **Tools > Options > Environment > General > On startup, open** should be set to **Empty environment** for the intended startup-selector experience. The extension does not silently change Visual Studio's global preference.

## Startup behaviour

For a clean startup selector experience:

1. In Visual Studio, open **Tools > Options > Environment > General**.
2. Set **On startup, open** to **Empty environment**.
3. Open Solution Browser and enable **Show on startup**.
4. Restart Visual Studio.

The extension waits until the Visual Studio shell reports that its main window and services are initialized before showing the tool window. If startup initialization does not complete within 45 seconds, automatic opening is skipped for that session.

The built-in Start Window is not replaced.

## Features

- Add several source roots; roots are remembered between Visual Studio sessions.
- Recursively discover `.sln` and `.slnx` files under each root.
- Group results by source root and relative folder.
- Search across solution names and full paths.
- Single-click a result to open it in the current Visual Studio instance.
- Ctrl-click or middle-click a result to launch it in a new Visual Studio instance.
- Select a result and press `Enter` to open in the current instance, or `Ctrl+Enter` for a new instance.
- Right-click a result for open/copy-path actions.
- Rescan on demand.
- Optional automatic opening after Visual Studio has completed startup.

The scanner skips `.git`, `.vs`, `.idea`, `bin`, `obj`, and `node_modules` directories. It does not follow directory junctions/symbolic links, to avoid loops and searches escaping the configured root.

## Build and test

1. Open `SolutionBrowser.sln` in Visual Studio 2026 version 18.13 or later.
2. Let Visual Studio restore packages automatically.
3. Select the **Debug** solution configuration.
4. Build the solution.
5. Press **F5** to deploy the extension to the Visual Studio Experimental Instance and test it there.
6. For normal use, locate the generated `SolutionBrowser.vsix` in the build output and install it.

Open the tool window from **View > Other Windows > Solution Browser**, or press **Ctrl+Alt+P**.

Configured roots and the startup preference are stored in `%LOCALAPPDATA%\SolutionBrowser\settings.xml`.
