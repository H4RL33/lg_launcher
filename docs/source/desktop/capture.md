# Loosey Overlay

[Desktop source index](README.md) · [App Behaviour](settings.md#avalonialglauncherdesktoplauncherbehaviourcs)

**Capture screenshots** is off by default. After enabling it in **Settings → App Behaviour → Loosey Overlay**, launch a game through the launcher and press **F12** while its window is in the foreground. The overlay announces when the shortcut becomes available and when a screenshot is saved. It uses a separate desktop window that leaves the game focused. Exclusive fullscreen games may prevent the notice from appearing or the capture from succeeding. Capture follows the launched executable that stays running during play.

Originals appear in **Pictures/Loosey Captures**. They retain the full pixel dimensions supplied by Windows Graphics Capture. Standard SDR displays use lossless PNG. HDR and other extended-colour displays use lossless half-float JPEG XR, as does capture when the display colour space cannot be determined. Protected content remains subject to Windows capture restrictions. File creation is local and independent of Social Tools sign-in.

## `avalonia/LGLauncher.Desktop/Launcher.Capture.cs`

Hosts the shortcut while the preference is enabled and at least one game session is active. Matches the foreground window's process ID against the live game session and starts one capture at a time on a worker. The worker checks the target while waiting for a frame. Disabling the preference, ending the last game session or quitting the launcher cancels pending capture. The notice reuses the standard section and subdued label styles. It closes after three seconds, when gameplay loses focus, or when capture is disabled.

[Source](../../../avalonia/LGLauncher.Desktop/Launcher.Capture.cs) · [Game session tracking](../core.md#srcgamesessionscs)

## `avalonia/LGLauncher.Desktop/WindowsCaptureShortcut.cs`

Owns the Windows low-level keyboard callback. It forwards the keyboard event to the next hook and queues capture validation for a physical F12 key-down edge. It reads only the current event and retains whether F12 is held to ignore repeats. The launcher removes the hook when capture tracking ends. Windows reserves F12 for debugger registration.

[Source](../../../avalonia/LGLauncher.Desktop/WindowsCaptureShortcut.cs) · [Keyboard callback](https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelkeyboardproc) · [F12 registration restriction](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-registerhotkey)

## `avalonia/LGLauncher.Desktop/WindowsGameCapture.cs`

Targets the tracked game HWND through `IGraphicsCaptureItemInterop`. Starts a free-threaded Windows Graphics Capture session for one frame, then closes the session and frame pool. WGC retains the system capture indicator. The D3D11 readback copies the valid frame rectangle with its original pixel values. DXGI reports whether to use BGRA8 SDR or linear scRGB FP16. This file also owns the scoped COM references shared with the image encoder.

[Source](../../../avalonia/LGLauncher.Desktop/WindowsGameCapture.cs) · [Windows Graphics Capture](https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/screen-capture) · [HWND interop](https://learn.microsoft.com/en-us/windows/win32/api/windows.graphics.capture.interop/nf-windows-graphics-capture-interop-igraphicscaptureiteminterop-createforwindow)

## `avalonia/LGLauncher.Desktop/WindowsCaptureEncoder.cs`

Uses Windows Imaging Component to write a PNG or a JPEG XR file without converting the original's pixels. The half-float JPEG XR path retains HDR values and requests lossless encoding for originals. Sharing can use the same WIC bridge to decode JPEG XR, encode a quality-controlled JPEG XR derivative, or create a smaller SDR preview by downsampling and tone-mapping the linear values to sRGB in memory.

[Source](../../../avalonia/LGLauncher.Desktop/WindowsCaptureEncoder.cs) · [WIC native pixel formats](https://learn.microsoft.com/en-us/windows/win32/wic/-wic-codec-native-pixel-formats) · [WIC encoding options](https://learn.microsoft.com/en-us/windows/win32/wic/-wic-creating-encoder)

## `avalonia/LGLauncher.Desktop/LooseyCaptureFiles.cs`

Resolves the current Windows Pictures folder, including a redirected location. Derives each subfolder from the lowercase SHA-256 of the launcher game ID so existing IDs never become path components. Files use a UTC timestamp and a random suffix. The encoder stages each original beside its destination and publishes it with a file move. Failed or cancelled captures never appear under a final screenshot extension.

[Source](../../../avalonia/LGLauncher.Desktop/LooseyCaptureFiles.cs)

## Verify with a disposable library

The [desktop migration fixture](verification.md#avalonialglauncherdesktoplauncherverificationcs) verifies the setting and notice at supported launcher widths. For an interactive capture, start the launcher with a disposable Windows account or a fixture Pictures folder and launch a windowed test executable registered in the fixture library. Check the notice and F12 with the test executable focused, switch to a separate window and verify no file is saved, then disable the setting and check that the shortcut stops. Verify PNG dimensions with SDR and use an HDR-capable display and viewer to confirm that JPEG XR retains highlight detail in HDR.
