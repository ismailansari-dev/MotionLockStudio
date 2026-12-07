# MotionLock Studio — User Guide

## 1. Selecting a Video

1. Open **MotionLock Studio**.
2. Go to **Dashboard** or **Video Library** and click **Choose Video…** (or **Browse Video…**).
3. Select an `.mp4`, `.m4v`, `.mov`, or `.wmv` file (H.264/HEVC MP4 recommended for 4K hardware acceleration).
4. Your selection and recent history are automatically saved under `%LOCALAPPDATA%\MotionLockStudio\settings.json`.

## 2. Live Desktop Wallpaper

1. Open the **Desktop Wallpaper** tab (or use **Quick Actions** on the Dashboard).
2. Keep **Mute audio** and **Loop video** enabled (defaults).
3. Click **Start Wallpaper**.
4. Use **Pause**, **Resume**, **Restart**, or **Stop Wallpaper / Restore Normal Desktop** at any time.
   - *Note:* Explorer `WorkerW` hosting is experimental across Windows 11 builds. If unavailable, MotionLock Studio safely uses a non-activating bottom-most backdrop mode (configurable in **Settings**).

## 3. Video Screensaver Setup

1. Click **Preview Screensaver** to test full-screen playback. Press `Esc`, click, or move the mouse to exit.
2. To register with Windows:
   - Use the **Export MotionLockStudio.scr…** button in the **Screensaver** tab (or copy `MotionLockStudio.scr` from `artifacts\publish\`).
   - Click **Open Windows Screen Saver Settings** (or search **"Change screen saver"** in Windows Settings).
   - Select **MotionLockStudio** (or browse to `MotionLockStudio.scr`).
   - Set your desired idle **Wait** minutes.
   - Check **"On resume, display logon screen"** if you want Windows to require your PIN/password when waking from the screensaver.

## 4. Lock Screen Compatibility

Windows 11 does not allow third-party apps to render video directly on the secure PIN/sign-in screen.
- Use **Open Windows Lock Screen Settings** in the **Lock Screen** tab to set an official static lock-screen image.
- Use the **Video Screensaver + "On resume, display logon screen"** workflow above for animated idle playback that transitions cleanly to your native Windows sign-in screen.
