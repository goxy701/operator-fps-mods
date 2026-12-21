# Performance for OPERATOR

Unofficial BepInEx mod, version 0.3.8. Tested with Steam build 27546200. The game’s offline attachment sweep still performs its original reference checks. The plugin skips the extra deadline scan when the bank has eight or fewer entries. Large release batches can temporarily keep up to 24 expired attachments resident until the next sweep.

In all sessions the menu optimization skips the large Controls clipping pass while the PlayMenu canvas is hidden and no related canvas can display the masked widgets. The stock path resumes as soon as the canvas is enabled. Whether this hook saves time depends on the game build and active UI.

The local PiP camera uses preallocated square render targets of 512, 672 or 800 pixels for conventional lenses. The selected size must supply at least 1.35 source pixels per projected lens pixel. Larger images keep the original 1024 target. The plugin reuses the previous fit when you aim again with the same scope and resolution. It skips sizing while the camera or lens is disabled. Night vision, clip-ons and thermal scopes retain the original path.

The smaller targets reduce pixel work and preserve the original HDR format, reticle source, anti-aliasing settings and camera cadence. The extra targets reserve GPU memory and a smaller image can soften fine detail. To restore stock PiP resolution, set FitScopeRenderTarget to false in the performance config and restart the game. Unity can log color/depth size warnings with stock and resized targets.

Build against the installed build’s BepInEx 6 IL2CPP interop DLLs. Copy the compiled OperatorPerformance.dll into BepInEx/plugins only while OPERATOR is closed. Disable SkipHiddenMenuClipping in BepInEx/config/local.operator.attachmentcleanup.cfg to restore stock menu clipping. Move the performance DLL out of plugins to disable its changes completely.
