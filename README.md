# FPS Mods for OPERATOR

Two unofficial, independent BepInEx plugins for OPERATOR on Windows. Use either plugin on its own or install both.

| Plugin | What it changes |
| --- | --- |
| [Clear Sights 0.6.29](OperatorFlatScopes/) | Choose full-screen magnification or picture-in-picture (PiP). Adjust sight housings, detachable rear irons, mounts and held opacity in **Settings → Player → Clear Sights**. |
| [Performance for OPERATOR 0.3.10](OperatorPerformance/) | Skips empty main-camera passes and duplicate local equipment updates, spreads offline attachment cleanup, avoids hidden menu clipping and sizes eligible PiP render targets to the lens. |

## Install

1. Close the game and back up any existing plugin DLLs and matching config files.
2. Use a working [BepInEx 6 IL2CPP x64](https://builds.bepinex.dev/projects/bepinex_be) installation that supports your game build. Run it once and confirm that `BepInEx/interop/Assembly-CSharp.dll` exists. Quit OPERATOR.
3. Download the plugin ZIP from [Releases](https://github.com/goxy701/operator-fps-mods/releases/latest). Copy the DLLs you want into `OPERATOR/BepInEx/plugins`. Replace older copies of those plugins.
4. Launch the game. Check `BepInEx/LogOutput.log` for the plugin names and versions. Config files appear in `BepInEx/config`.

The tested environment used Steam build **27546200**, BepInEx build 794 and the [Cpp2IL metadata 112 compatibility change](https://github.com/SamboyCoding/Cpp2IL/pull/636) at commit `984832ed48308c678f86d022646b9baadc35df57`. The loader and interop assemblies are external dependencies. A game update can require new interop files and a rebuild.

## Sessions and tradeoffs

Use **Settings → Player → Clear Sights → Multiplayer optics** to choose **Off**, **Private co-op** (automatic plugin check) or **All lobbies** (public and private, manual confirmation). In multiplayer, [Vector Interactive’s mod policy](https://vectorinteractive.com/operator/mod-policy/) calls for everyone to use the same mods. Check with the group before playing and when the roster changes. The game controls admission and modded-client status.

The performance plugin can optimize the local hidden menu and eligible local PiP lenses online. Attachment cleanup runs only offline. The Multiplayer optics selector applies only to Clear Sights.

Full-screen zoom magnifies the entire scene, so you lose the separate unmagnified periphery. The reticle follows the live sight and uses the game’s artwork. The apparent spacing of reticle marks can change with zoom. Special displays and NVG imagery use the native view. Performance varies by scene and hardware.

## Build from source

Install a .NET SDK with the .NET 6 targeting pack. After generating the interop files, run these commands in PowerShell from the repository root. Adjust the path for a different Steam library.

```powershell
$loader = 'C:\Program Files (x86)\Steam\steamapps\common\OPERATOR\BepInEx'
dotnet build ./OperatorFlatScopes -c Release "-p:BepInExRoot=$loader"
dotnet build ./OperatorPerformance -c Release "-p:BepInExRoot=$loader"
```

Each project writes its plugin to `bin/Release/net6.0/`. Use the same compiled files on each co-op PC. A separate build can have a different hash.

## Remove or roll back

With OPERATOR closed, remove the plugin DLLs or restore your backed-up versions. The game continues to use its own saved settings. The optional plugin preferences live in `local.operator.flatscopes.cfg` and `local.operator.attachmentcleanup.cfg`.

## License

[MIT](LICENSE) covers the code in this repository. OPERATOR, its assets, BepInEx and other dependencies remain under their respective licenses. This is an unofficial community project.
