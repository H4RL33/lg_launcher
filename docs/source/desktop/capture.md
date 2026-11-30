# Loosey Overlay

[Desktop source index](README.md) · [App Behaviour](settings.md#avalonialglauncherdesktoplauncherbehaviourcs)

**Capture screenshots** is off by default. After enabling it in **Settings → App Behaviour → Loosey Overlay**, launch a game through the launcher and press **F12** while its window is in the foreground. The overlay announces when the shortcut becomes available. A successful save shows **Screenshot saved** and plays a short shutter cue. Turn off **Shutter sound** in the same section for silent capture. Exclusive fullscreen games may prevent the notice from appearing or the capture from succeeding. Capture follows the launched executable that stays running during play.

Originals appear in **Pictures/Loosey Captures**. They retain the full pixel dimensions supplied by Windows Graphics Capture. Standard SDR displays use lossless PNG. HDR and other extended-colour displays use lossless half-float JPEG XR, as does capture when the display colour space cannot be determined. Protected content remains subject to Windows capture restrictions. File creation is local and independent of Social Tools sign-in.

## `avalonia/LGLauncher.Desktop/Launcher.Capture.cs`

Hosts the shortcut while the preference is enabled and at least one game session is active. Matches the foreground window's process ID against the live game session and starts one capture at a time on a worker. The worker checks the target while waiting for a frame. Disabling the preference, ending the last game session or quitting the launcher cancels pending capture. The notice reuses the standard section, subdued label and result icons in a separate window that keeps the game focused. Each notice takes the current appearance settings, including palette, accent, font, scale, corners, shadow and translucent tint. Both the launcher and Windows motion preferences govern its entrance fade. The notice closes after three seconds, when gameplay loses focus, or when capture is disabled. A completed result takes priority over the ready notice for the same foreground window.

[Source](../../../avalonia/LGLauncher.Desktop/Launcher.Capture.cs) · [Game session tracking](../core.md#srcgamesessionscs)

## `avalonia/LGLauncher.Desktop/WindowsCaptureSound.cs`

Synthesises a short two-click mechanical shutter cue as mono PCM and caches the waveform in memory. Plays it on a worker after the original is successfully saved when **Shutter sound** is enabled. Windows plays it through the System Sounds audio session.

[Source](../../../avalonia/LGLauncher.Desktop/WindowsCaptureSound.cs) · [Windows notification audio](https://learn.microsoft.com/en-us/windows/win32/coreaudio/notification-sounds-for-legacy-audio-applications)

## `avalonia/LGLauncher.Desktop/WindowsCaptureShortcut.cs`

Owns the Windows low-level keyboard callback. It forwards the keyboard event to the next hook and queues capture validation for a physical F12 key-down edge. It reads only the current event and retains whether F12 is held to ignore repeats. The launcher removes the hook when capture tracking ends. Windows reserves F12 for debugger registration.

[Source](../../../avalonia/LGLauncher.Desktop/WindowsCaptureShortcut.cs) · [Keyboard callback](https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelkeyboardproc) · [F12 registration restriction](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-registerhotkey)

## `avalonia/LGLauncher.Desktop/WindowsGameCapture.cs`

Targets the tracked game HWND through `IGraphicsCaptureItemInterop`. Starts a free-threaded Windows Graphics Capture session for one frame, then closes the session and frame pool. WGC retains the system capture indicator. The D3D11 readback copies the valid frame rectangle with its original pixel values. DXGI reports whether to use BGRA8 SDR or linear scRGB FP16. This file also owns the scoped COM references shared with the image encoder.

[Source](../../../avalonia/LGLauncher.Desktop/WindowsGameCapture.cs) · [Windows Graphics Capture](https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/screen-capture) · [HWND interop](https://learn.microsoft.com/en-us/windows/win32/api/windows.graphics.capture.interop/nf-windows-graphics-capture-interop-igraphicscaptureiteminterop-createforwindow)

## `avalonia/LGLauncher.Desktop/WindowsCaptureEncoder.cs`

Uses Windows Imaging Component to write a PNG or a JPEG XR file without converting the original's pixels. The half-float JPEG XR path retains HDR values and requests lossless encoding for originals. Sharing can use the same WIC bridge to decode JPEG XR, encode a quality-controlled JPEG XR derivative, or create a smaller SDR preview by downsampling and tone-mapping the linear values to sRGB in memory.

Native path calls use extended Win32 syntax for long paths, including redirected Pictures folders on network shares.

[Source](../../../avalonia/LGLauncher.Desktop/WindowsCaptureEncoder.cs) · [WIC native pixel formats](https://learn.microsoft.com/en-us/windows/win32/wic/-wic-codec-native-pixel-formats) · [WIC encoding options](https://learn.microsoft.com/en-us/windows/win32/wic/-wic-creating-encoder)

## `avalonia/LGLauncher.Desktop/LooseyCaptureFiles.cs`

Resolves the current Windows Pictures folder, including a redirected location. Derives each subfolder from the lowercase SHA-256 of the launcher game ID so existing IDs never become path components. Files use a UTC timestamp and a random suffix. The encoder stages each original beside its destination and publishes it with a file move. Failed or cancelled captures never appear under a final screenshot extension.

[Source](../../../avalonia/LGLauncher.Desktop/LooseyCaptureFiles.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Capture.Verification.cs`

Launches the windowed Orbit Range fixture through Game Details, then waits for real process tracking and foreground focus. The test dispatches capture at the F12 callback boundary because the production hook accepts physical keys only. It verifies the native frame, full-size local original, ready and saved notices, shutter submission, muted capture, untracked and background rejection, and cancellation. It opens My captures against the actual fixture files and exercises a byte-exact synthetic HDR JPEG XR round trip. The child game has no library or account access and closes when its parent exits.

The numbered PNGs record each visible stage. Game PNGs come from Windows Graphics Capture. Overlay PNGs render the actual non-activating notice window separately. Captures stay under the run's disposable Pictures folder.

[Source](../../../avalonia/LGLauncher.Desktop/Launcher.Capture.Verification.cs) · [Capture smoke command](../build-and-tests.md#testsverify-avaloniacaptureps1)

## Verify with a disposable library

The [capture smoke command](../build-and-tests.md#testsverify-avaloniacaptureps1) automates the tracked game, foreground checks, capture and file verification. The [desktop migration fixture](verification.md#avalonialglauncherdesktoplauncherverificationcs) checks settings and the notice at supported launcher widths. To check the physical key and audio output, run an interactive capture from a disposable Windows profile and press F12 with the test game focused. Use an HDR-capable display and viewer to check highlight detail from a real HDR window.
