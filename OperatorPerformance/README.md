# Performance for OPERATOR

Unofficial BepInEx mod, version 0.3.7. Tested with Steam build 27546200. The game’s offline attachment sweep still performs its original reference checks. Large release batches can temporarily keep up to 24 expired attachments resident until the next sweep.

In all sessions the menu optimization skips the large Controls clipping pass while the PlayMenu canvas is hidden and no related canvas can display the masked widgets. The stock path resumes as soon as the canvas is enabled. The live test verified both states on a mask with 575 widgets.

In solo and multiplayer sessions, the PiP path for the local active weapon can render an eligible conventional lens into a 640 × 640 texture with the stock HDR format, reticle, anti-aliasing, and camera cadence. It requires at least 1.35 source pixels per projected lens pixel and uses the original texture for larger projections. This keeps the 455 px G33 projection in Clean House on the smaller target. Set FitScopeRenderTarget to false in the performance config to disable it.

Build against the installed build’s BepInEx 6 IL2CPP interop DLLs. Copy the compiled OperatorPerformance.dll into BepInEx/plugins only while OPERATOR is closed. Disable SkipHiddenMenuClipping in BepInEx/config/local.operator.attachmentcleanup.cfg to restore stock menu clipping. Move the performance DLL out of plugins to disable its changes completely.
