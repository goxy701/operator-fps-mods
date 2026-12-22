# Performance for OPERATOR

Unofficial BepInEx mod, version 0.3.12. Tested with Steam build 27546200. The game’s offline attachment sweep still performs its original reference checks. The plugin skips deadline scans during missions, when the stock sweep cannot release assets. In the operation room or menu it leaves banks of eight or fewer entries to the game. The game controls the timing of the next sweep. Large release batches can temporarily keep up to 24 expired attachments resident until the next sweep.

The local character's gear normally follows the animation solver and gets an additional placement pass in LateUpdate. The plugin skips that pass when the same solver has already updated the equipment this frame. It keeps the original solver and arm clearance updates. After an attachment changes or the solver misses a frame, the normal placement runs. Set **SkipDuplicateGearPlacement = false** under **Equipment** in the performance config and restart if gear appears to lag behind the character.

In all sessions the menu optimization skips the large Controls clipping pass while the PlayMenu canvas is hidden and no related canvas can display the masked widgets. The stock path resumes as soon as the canvas is enabled. Whether this hook saves time depends on the game build and active UI.

The main game camera can schedule a full-frame copy when a registered reticle or device has nothing to draw. The plugin checks the current frame's reticle schedule, camera UI layers and scope visibility. It keeps stock rendering for secondary cameras and already prepared layers. Set **SkipEmptyComposites = false** under **Rendering** and restart to disable these checks.

The local PiP camera uses preallocated square render targets of 512, 672 or 800 pixels for conventional lenses. The selected size must supply at least 1.35 source pixels per projected lens pixel. Larger images keep the original 1024 target. The plugin reuses the previous fit when you aim again with the same scope and resolution. It skips sizing while the camera or lens is disabled. Night vision, clip-ons and thermal scopes retain the original path.

The smaller targets reduce pixel work and preserve the original HDR format, reticle source, anti-aliasing settings and camera cadence. The extra targets reserve GPU memory and a smaller image can soften fine detail. To restore stock PiP resolution, set FitScopeRenderTarget to false in the performance config and restart the game. Unity can log color/depth size warnings with stock and resized targets.

Build against the installed build’s BepInEx 6 IL2CPP interop DLLs. Copy the compiled OperatorPerformance.dll into BepInEx/plugins only while OPERATOR is closed. Disable SkipHiddenMenuClipping in BepInEx/config/local.operator.attachmentcleanup.cfg to restore stock menu clipping. Move the performance DLL out of plugins to disable its changes completely.
